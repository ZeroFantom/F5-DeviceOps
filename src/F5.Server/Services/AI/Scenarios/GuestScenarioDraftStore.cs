using System.Text.Json;
using System.Text.RegularExpressions;
using F5.Shared;

// Editable administrative documents, never published or delivered to agents.
internal sealed class GuestScenarioDraftStore {
    const int Limit=250,MaxStore=2*1024*1024,MaxRequest=16384;
    readonly object gate=new();
    readonly string path;
    static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    static readonly Regex ScenarioId=new(@"\A[a-z0-9][a-z0-9-]{2,47}\z",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
    internal sealed record Request(string Key,long Revision,string? ScenarioId,string? Name,string? Description,string Dialog,int Days,SignedGuestScenarios.Step[] Steps);
    internal sealed record Entry(string Key,long Revision,string ScenarioId,string Name,string Description,bool AutoName,bool AutoDescription,string Dialog,int Days,SignedGuestScenarios.Step[] Steps,DateTimeOffset CreatedAt,DateTimeOffset UpdatedAt);
    Entry[] entries;
    internal GuestScenarioDraftStore(string root){
        path=Path.Combine(root,"guest-scenario-drafts.json");
        if(File.Exists(path)){
            var info=new FileInfo(path);if(info.Length is <1 or >MaxStore)throw new InvalidDataException("Invalid scenario draft store size");
            entries=JsonSerializer.Deserialize<Entry[]>(File.ReadAllBytes(path),Json)??throw new InvalidDataException("Invalid scenario draft store");
            if(entries.Length>Limit||entries.Any(e=>e==null||e.Revision<1||e.CreatedAt==default||e.UpdatedAt<e.CreatedAt||!Valid(ToRequest(e)))||entries.Select(e=>e.Key).Distinct().Count()!=entries.Length)throw new InvalidDataException("Invalid scenario draft store");
        }else entries=[];
    }
    static Request ToRequest(Entry e)=>new(e.Key,e.Revision,e.ScenarioId,e.AutoName?null:e.Name,e.AutoDescription?null:e.Description,e.Dialog,e.Days,e.Steps);
    static bool TextValid(string? s,int max)=>s==null||s.Length<=max&&s.Trim()==s&&!s.Any(c=>char.IsControl(c)||char.IsSurrogate(c)||char.GetUnicodeCategory(c)==System.Globalization.UnicodeCategory.Format);
    internal static bool Valid(Request? r){
        if(r==null||!Guid.TryParseExact(r.Key,"N",out _)||r.Key!=r.Key.ToLowerInvariant()||r.Revision<0||r.Days is <1 or >90||GuestScenarioCatalog.Find(r.Dialog)==null||r.Steps is not {Length:<=4}||!TextValid(r.Name,80)||!TextValid(r.Description,500)||r.ScenarioId!=null&&!ScenarioId.IsMatch(r.ScenarioId))return false;
        if(r.Steps.Length==0)return true;
        var now=DateTimeOffset.UtcNow;
        return SignedGuestScenarios.Valid(new(1,r.ScenarioId??"draft-"+r.Key,string.IsNullOrEmpty(r.Name)?"Черновик":r.Name,r.Dialog,now,now.AddDays(r.Days),r.Steps));
    }
    internal static (string Name,string Description) Metadata(string dialog,SignedGuestScenarios.Step[] steps){
        string scope=dialog=="sound"?"Звук":"Мышь";
        string name=steps.Length==0?scope+" · новый сценарий":scope+" · "+steps[0].Name+(steps.Length>1?" и ещё "+(steps.Length-1):"");
        string description=steps.Length==0?"Черновик навигации по системному окну. Добавьте действия.":"Открывает "+(dialog=="sound"?"окно звука":"окно мыши")+". "+string.Join(" → ",steps.Select(s=>(s.Kind=="tab"?"Вкладка: ":"Кнопка: ")+s.Name))+". Каждый шаг требует подтверждения гостя.";
        return (name,description);
    }
    static bool Same(Entry e,Request r)=>e.ScenarioId==(r.ScenarioId??"draft-"+r.Key)&&e.AutoName==string.IsNullOrEmpty(r.Name)&&e.AutoDescription==string.IsNullOrEmpty(r.Description)&&(e.AutoName||e.Name==r.Name)&&(e.AutoDescription||e.Description==r.Description)&&e.Dialog==r.Dialog&&e.Days==r.Days&&e.Steps.SequenceEqual(r.Steps);
    void Persist(Entry[] next){
        var bytes=JsonSerializer.SerializeToUtf8Bytes(next,Json);
        if(bytes.Length>MaxStore)throw new InvalidDataException("Draft storage full");
        var tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{using(var s=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){s.Write(bytes);s.Flush(true);}File.Move(tmp,path,true);entries=next;}
        finally{if(File.Exists(tmp))File.Delete(tmp);}
    }
    internal (Entry? Entry,int Status) Save(Request request,DateTimeOffset now){
        if(!Valid(request))return (null,400);
        lock(gate){
            var old=entries.FirstOrDefault(e=>e.Key==request.Key);
            if(old!=null&&Same(old,request)&&(request.Revision==old.Revision||request.Revision==old.Revision-1))return (old,200); // retry of a successful save
            if(old==null&&request.Revision!=0||old!=null&&old.Revision!=request.Revision)return (null,409);
            if(old==null&&entries.Length>=Limit)return (null,429);
            var (name,description)=Metadata(request.Dialog,request.Steps);
            var e=new Entry(request.Key,(old?.Revision??0)+1,request.ScenarioId??"draft-"+request.Key,string.IsNullOrEmpty(request.Name)?name:request.Name,string.IsNullOrEmpty(request.Description)?description:request.Description,string.IsNullOrEmpty(request.Name),string.IsNullOrEmpty(request.Description),request.Dialog,request.Days,request.Steps.ToArray(),old?.CreatedAt??now,now);
            Persist(old==null?[..entries,e]:entries.Select(x=>x.Key==e.Key?e:x).ToArray());return (e,200);
        }
    }
    internal Entry[] List(){lock(gate)return entries.OrderByDescending(e=>e.UpdatedAt).ToArray();}
    internal void Map(RouteGroupBuilder admin){
        admin.MapGet("/guest-scenario-drafts",()=>Results.Ok(List()));
        admin.MapPost("/guest-scenario-drafts",async Task<IResult>(HttpContext ctx)=>{
            if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
            try{
                if(ctx.Request.ContentLength>MaxRequest)return Results.StatusCode(413);
                using var buffer=new MemoryStream();var chunk=new byte[4096];int read;
                while((read=await ctx.Request.Body.ReadAsync(chunk.AsMemory(),ctx.RequestAborted))>0){if(buffer.Length+read>MaxRequest)return Results.StatusCode(413);buffer.Write(chunk,0,read);}
                var req=GuestScenarioGraph.Read<Request>(buffer.ToArray());
                var (entry,status)=Save(req,DateTimeOffset.UtcNow);
                return status==200?Results.Ok(entry):Results.Json(new{error=status switch{409=>"Черновик изменён в другой сессии. Откройте свежую версию или сохраните копию.",429=>"Библиотека черновиков заполнена.",_=>"Проверьте параметры черновика."}},statusCode:status);
            }catch(Exception e) when(e is InvalidDataException or JsonException){return Results.BadRequest(new{error="Некорректный черновик или исчерпан лимит хранилища."});}
            catch(IOException){return Results.Json(new{error="Не удалось записать черновик на диск."},statusCode:503);}
        });
    }
    internal static void SelfTest(){
        var root=Path.Combine(Path.GetTempPath(),"f5-drafts-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        try{
            var store=new GuestScenarioDraftStore(root);var now=DateTimeOffset.UtcNow;
            var req=new Request(Guid.NewGuid().ToString("N"),0,null,null,null,"sound",7,[new("tab","Запись")]);
            void Assert(bool ok){if(!ok)throw new InvalidOperationException("Draft store contract failed");}
            var first=store.Save(req,now).Entry!;Assert(first.Revision==1&&first.AutoName&&first.AutoDescription&&first.Name.Contains("Запись")&&first.Description.Contains("Запись"));
            Assert(store.Save(req,now).Entry?.Revision==1);
            Assert(store.Save(req with{Name="Другой"},now).Status==409);
            var edited=store.Save(req with{Revision=1,Name="Мой сценарий",Description="Моё описание"},now.AddSeconds(1)).Entry!;
            Assert(edited.Revision==2&&!edited.AutoName&&!edited.AutoDescription);
            var reopened=new GuestScenarioDraftStore(root).List().Single();Assert(reopened.Name==edited.Name&&reopened.Description==edited.Description&&reopened.Revision==2&&reopened.Steps.SequenceEqual(req.Steps));
            Assert(store.Save(req with{Revision=2,Steps=[new("button","Применить")]},now).Status==400);
            Assert(store.Save(req with{Revision=2,Steps=[]},now.AddSeconds(2)).Entry is {Revision:3,Steps.Length:0,AutoName:true});
            Console.WriteLine("PASS: editable draft metadata, retry, revision conflict and persistence");
        }finally{Directory.Delete(root,true);}
    }
}
