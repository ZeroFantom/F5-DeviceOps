using System.Text.Json;
using System.Text.RegularExpressions;
using F5.Shared;

// Incomplete graphs may be stored, but only the separate strict validator permits simulation.
internal sealed class GuestGraphDraftStore {
    const int Limit=100,MaxStore=2*1024*1024;
    readonly object gate=new();
    readonly string path;
    static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    static readonly Regex IdPattern=new(@"\A[a-z0-9][a-z0-9-]{2,47}\z",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
    internal sealed record Position(string NodeId,int X,int Y);
    internal sealed record Request(string Key,long Revision,string? Name,string? Description,string Dialog,string? Entry,GuestScenarioGraph.Node[] Nodes,Position[] Positions);
    internal sealed record Item(string Key,long Revision,string Name,string Description,bool AutoName,bool AutoDescription,string Dialog,string? Entry,GuestScenarioGraph.Node[] Nodes,Position[] Positions,DateTimeOffset CreatedAt,DateTimeOffset UpdatedAt);
    Item[] items;
    internal GuestGraphDraftStore(string root){
        path=Path.Combine(root,"guest-scenario-graph-drafts.json");
        if(!File.Exists(path)){items=[];return;}
        if(new FileInfo(path).Length is <1 or >MaxStore)throw new InvalidDataException("Invalid graph draft store size");
        items=JsonSerializer.Deserialize<Item[]>(File.ReadAllBytes(path),Json)??throw new InvalidDataException("Invalid graph drafts");
        if(items.Length>Limit||items.Any(i=>i==null||i.Revision<1||i.CreatedAt==default||i.UpdatedAt<i.CreatedAt||!Valid(ToRequest(i)))||items.Select(i=>i.Key).Distinct().Count()!=items.Length)throw new InvalidDataException("Invalid graph draft store");
    }
    static Request ToRequest(Item i)=>new(i.Key,i.Revision,i.AutoName?null:i.Name,i.AutoDescription?null:i.Description,i.Dialog,i.Entry,i.Nodes,i.Positions);
    static bool Id(string? s)=>s!=null&&IdPattern.IsMatch(s);
    static bool Text(string? s,int max)=>s==null||s.Length<=max&&s.Trim()==s&&!s.Any(c=>char.IsControl(c)||char.IsSurrogate(c)||char.GetUnicodeCategory(c)==System.Globalization.UnicodeCategory.Format);
    internal static bool Valid(Request? r){
        if(r==null||!Guid.TryParseExact(r.Key,"N",out _)||r.Key!=r.Key.ToLowerInvariant()||r.Revision<0||!Text(r.Name,80)||!Text(r.Description,500)||GuestScenarioCatalog.Find(r.Dialog)==null||r.Nodes is not {Length:<=GuestScenarioGraph.MaxNodes}||r.Positions==null||r.Positions.Length!=r.Nodes.Length)return false;
        var ids=new HashSet<string>(StringComparer.Ordinal);
        foreach(var n in r.Nodes){
            if(n==null||!Id(n.Id)||!ids.Add(n.Id))return false;
            bool element=n.Element!=null&&n.Element.Name!=null&&GuestScenarioCatalog.Canonical(r.Dialog,n.Element.Kind,n.Element.Name)==n.Element.Name;
            bool shape=n.Kind switch{
                "action"=>element&&n.TimeoutMs is >=1000 and <=15000&&n.WhenTrue==null&&n.WhenFalse==null&&n.Result==null,
                "condition"=>element&&n.TimeoutMs==null&&n.Next==null&&n.OnFailure==null&&n.OnTimeout==null&&n.Result==null,
                "end"=>n.Element==null&&n.TimeoutMs==null&&n.Next==null&&n.OnFailure==null&&n.OnTimeout==null&&n.WhenTrue==null&&n.WhenFalse==null&&n.Result is "success" or "failure",
                _=>false};
            if(!shape)return false;
        }
        if(r.Entry!=null&&(!ids.Contains(r.Entry)||r.Nodes.Any(n=>n.Id==r.Entry&&n.Kind=="end")))return false;
        foreach(var n in r.Nodes)foreach(var e in new[]{n.Next,n.OnFailure,n.OnTimeout,n.WhenTrue,n.WhenFalse})if(e!=null&&!ids.Contains(e))return false;
        return r.Positions.All(p=>p!=null&&p.NodeId!=null&&ids.Contains(p.NodeId)&&p.X is >=0 and <=1380&&p.Y is >=0 and <=930)&&r.Positions.Select(p=>p.NodeId).Distinct().Count()==ids.Count;
    }
    static (string Name,string Description) Meta(Request r){
        var scope=r.Dialog=="sound"?"Звук":"Мышь";var first=r.Nodes.FirstOrDefault(n=>n.Kind=="action")?.Element?.Name;
        return (scope+" · граф"+(first==null?"":" · "+first),
            "Граф системного окна: "+r.Nodes.Count(n=>n.Kind=="action")+" действий, "+r.Nodes.Count(n=>n.Kind=="condition")+" условий, "+r.Nodes.Count(n=>n.Kind=="end")+" завершений. Только проектирование и симуляция.");
    }
    static bool Same(Item i,Request r)=>i.AutoName==string.IsNullOrEmpty(r.Name)&&i.AutoDescription==string.IsNullOrEmpty(r.Description)&&(i.AutoName||i.Name==r.Name)&&(i.AutoDescription||i.Description==r.Description)&&i.Dialog==r.Dialog&&i.Entry==r.Entry&&i.Nodes.SequenceEqual(r.Nodes)&&i.Positions.SequenceEqual(r.Positions);
    void Persist(Item[] next){
        var bytes=JsonSerializer.SerializeToUtf8Bytes(next,Json);if(bytes.Length>MaxStore)throw new InvalidDataException("Graph draft store full");
        var tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{using(var s=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){s.Write(bytes);s.Flush(true);}File.Move(tmp,path,true);items=next;}
        finally{if(File.Exists(tmp))File.Delete(tmp);}
    }
    internal (Item? Value,int Status) Save(Request r,DateTimeOffset now){
        if(!Valid(r))return (null,400);
        lock(gate){
            var old=items.FirstOrDefault(i=>i.Key==r.Key);
            if(old!=null&&Same(old,r)&&(r.Revision==old.Revision||r.Revision==old.Revision-1))return (old,200);
            if(old==null&&r.Revision!=0||old!=null&&old.Revision!=r.Revision)return (null,409);
            if(old==null&&items.Length>=Limit)return (null,429);
            var (name,description)=Meta(r);
            var item=new Item(r.Key,(old?.Revision??0)+1,string.IsNullOrEmpty(r.Name)?name:r.Name,string.IsNullOrEmpty(r.Description)?description:r.Description,string.IsNullOrEmpty(r.Name),string.IsNullOrEmpty(r.Description),r.Dialog,r.Entry,r.Nodes.ToArray(),r.Positions.ToArray(),old?.CreatedAt??now,now);
            Persist(old==null?[..items,item]:items.Select(i=>i.Key==item.Key?item:i).ToArray());
            return (item,200);
        }
    }
    internal Item[] List(){lock(gate)return items.OrderByDescending(i=>i.UpdatedAt).ToArray();}
    internal void Map(RouteGroupBuilder admin){
        admin.MapGet("/guest-scenario-graph-drafts",()=>Results.Ok(List()));
        admin.MapPost("/guest-scenario-graph-drafts",async Task<IResult>(HttpContext ctx)=>{
            if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
            try{
                if(ctx.Request.ContentLength>GuestScenarioGraph.MaxBytes)return Results.StatusCode(413);
                using var buffer=new MemoryStream();var chunk=new byte[4096];int read;
                while((read=await ctx.Request.Body.ReadAsync(chunk.AsMemory(),ctx.RequestAborted))>0){if(buffer.Length+read>GuestScenarioGraph.MaxBytes)return Results.StatusCode(413);buffer.Write(chunk,0,read);}
                var request=GuestScenarioGraph.Read<Request>(buffer.ToArray());
                var (value,status)=Save(request,DateTimeOffset.UtcNow);
                return status==200?Results.Ok(value):Results.Json(new{error=status switch{409=>"Конфликт ревизии. Откройте свежий граф или сохраните копию.",429=>"Хранилище графов заполнено.",_=>"Некорректная структура черновика."}},statusCode:status);
            }catch(Exception e) when(e is InvalidDataException or JsonException){return Results.BadRequest(new{error="Некорректный JSON или лимит хранилища."});}
            catch(IOException){return Results.Json(new{error="Не удалось записать граф."},statusCode:503);}
        });
    }
    internal static void SelfTest(){
        var root=Path.Combine(Path.GetTempPath(),"f5-graph-drafts-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        try{
            var store=new GuestGraphDraftStore(root);var now=DateTimeOffset.UtcNow;
            var req=new Request(Guid.NewGuid().ToString("N"),0,null,null,"sound","one",[new("one","action",new("tab","Запись"),5000)],[new("one",40,50)]);
            void Assert(bool value){if(!value)throw new InvalidOperationException("Graph draft persistence failed");}
            var first=store.Save(req,now).Value!;Assert(first.Revision==1&&first.Name.Contains("Запись")&&first.AutoDescription);
            Assert(store.Save(req,now).Value?.Revision==1);
            Assert(store.Save(req with{Name="Stale"},now).Status==409);
            Assert(store.Save(req with{Revision=1,Positions=[new("one",1600,0)]},now).Status==400);
            var changed=store.Save(req with{Revision=1,Positions=[new("one",200,300)]},now).Value!;
            Assert(changed.Revision==2&&new GuestGraphDraftStore(root).List().Single().Positions.Single().X==200);
            Console.WriteLine("PASS: incomplete graph persistence, coordinates, metadata, revisions");
        }finally{Directory.Delete(root,true);}
    }
}
