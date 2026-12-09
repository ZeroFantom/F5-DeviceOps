using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using F5.Shared;

sealed class GuestScenarioLibrary {
    const int Limit=100, MaxStore=2*1024*1024;
    readonly object gate=new();
    readonly string path,keyPath;
    readonly JsonSerializerOptions json=new(JsonSerializerDefaults.Web);
    internal sealed record Entry(SignedGuestScenarios.Envelope Envelope,string[] Agents,bool Revoked);
    internal sealed record Assignment(string[] AgentIds,bool Confirmed,string[]? Expected=null);
    internal sealed record Revocation(bool Confirmed);
    internal sealed record DraftRequest(string Id,string Name,string Dialog,int Days,SignedGuestScenarios.Step[] Steps);
    internal static SignedGuestScenarios.Draft? BuildDraft(DraftRequest req,DateTimeOffset now){
        if(req.Days is <1 or >90)return null;
        var draft=new SignedGuestScenarios.Draft(SignedGuestScenarios.Schema,req.Id,req.Name,req.Dialog,now,now.AddDays(req.Days),req.Steps);
        return SignedGuestScenarios.Valid(draft)?draft:null;
    }
    Entry[] entries;
    internal GuestScenarioLibrary(string root,string? trustedKeyPath=null){
        path=Path.Combine(root,"guest-scenario-library.json");
        // Provision the public key locally, never through an HTTP endpoint or scenario file.
        keyPath=trustedKeyPath??Path.Combine(root,"guest-scenario-public.xml");
        entries=File.Exists(path)?JsonSerializer.Deserialize<Entry[]>(ReadBounded(path,MaxStore),json)??throw new InvalidDataException("Empty scenario library"):[];
        if(entries.Length>Limit||entries.Any(e=>e==null||e.Envelope==null||!SignedGuestScenarios.Valid(e.Envelope.Scenario)||e.Agents==null||e.Agents.Length>100||e.Agents.Any(a=>!Guid.TryParseExact(a,"N",out _))||e.Agents.Distinct().Count()!=e.Agents.Length)||entries.Select(e=>e.Envelope.Scenario.Id).Distinct().Count()!=entries.Length)throw new InvalidDataException("Invalid guest scenario library");
    }
    static byte[] ReadBounded(string path,int max){
        using var s=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(s.Length<1||s.Length>max)throw new InvalidDataException("Invalid file length");
        var b=new byte[(int)s.Length];s.ReadExactly(b);if(s.ReadByte()!=-1)throw new InvalidDataException("File changed");return b;
    }
    string? Key(){
        try{return ReleaseTrust.PublicKey(new UTF8Encoding(false,true).GetString(ReadBounded(keyPath,4096)));}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidDataException or CryptographicException or FormatException or ArgumentException or System.Xml.XmlException){return null;}
    }
    void Save(Entry[] next){
        var bytes=JsonSerializer.SerializeToUtf8Bytes(next,json);
        if(bytes.Length>MaxStore)throw new InvalidDataException("Scenario library capacity reached");
        var tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{using(var s=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){s.Write(bytes);s.Flush(true);}File.Move(tmp,path,true);entries=next;}
        finally{if(File.Exists(tmp))File.Delete(tmp);}
    }
    internal string? Fingerprint(){var key=Key();return key==null?null:ReleaseTrust.Fingerprint(key);}
    internal bool Publish(byte[] bytes,DateTimeOffset now){
        var e=SignedGuestScenarios.ReadEnvelope(bytes);
        lock(gate){
            var key=Key();if(key==null||!SignedGuestScenarios.Verify(e,key,now))throw new InvalidDataException("Подпись, срок или доверенный ключ недействительны.");
            if(entries.Length>=Limit||entries.Any(x=>x.Envelope.Scenario.Id==e.Scenario.Id))return false;
            Save([..entries,new Entry(e,[],false)]);return true;
        }
    }
    internal bool Assign(string id,string[] ids,DateTimeOffset now,string[]? expected=null){
        if(ids==null||ids.Length>100||ids.Any(a=>!Guid.TryParseExact(a,"N",out _))||ids.Distinct().Count()!=ids.Length)return false;
        lock(gate){var entry=entries.FirstOrDefault(e=>e.Envelope.Scenario.Id==id);var key=Key();
            if(entry==null||entry.Revoked||key==null||!SignedGuestScenarios.Verify(entry.Envelope,key,now)||expected!=null&&(expected.Length>100||!entry.Agents.OrderBy(x=>x,StringComparer.Ordinal).SequenceEqual(expected.OrderBy(x=>x,StringComparer.Ordinal))))return false;
            Save(entries.Select(e=>e==entry?e with{Agents=ids.ToArray()}:e).ToArray());return true;
        }
    }
    internal bool Revoke(string id){
        lock(gate){var entry=entries.FirstOrDefault(e=>e.Envelope.Scenario.Id==id);if(entry==null)return false;if(entry.Revoked)return true;
            Save(entries.Select(e=>e==entry?e with{Agents=[],Revoked=true}:e).ToArray());return true;}
    }
    internal object[] View(DateTimeOffset now){
        lock(gate){var key=Key();return entries.Select(e=>(object)new{scenario=e.Envelope.Scenario,e.Envelope.KeyId,agentIds=e.Agents.ToArray(),e.Revoked,verified=!e.Revoked&&key!=null&&SignedGuestScenarios.Verify(e.Envelope,key,now)}).ToArray();}
    }
    internal SignedGuestScenarios.Envelope[] ForAgent(string id,DateTimeOffset now){
        lock(gate){var key=Key();if(key==null)return [];
            return entries.Where(e=>!e.Revoked&&e.Agents.Contains(id,StringComparer.Ordinal)&&SignedGuestScenarios.Verify(e.Envelope,key,now)).Select(e=>e.Envelope with{Scenario=e.Envelope.Scenario with{Steps=e.Envelope.Scenario.Steps.ToArray()}}).ToArray();}
    }
    static async Task<byte[]> GraphBody(HttpContext ctx){
        if(ctx.Request.ContentLength>GuestScenarioGraph.MaxBytes)throw new InvalidDataException("Graph body too large");
        using var buffer=new MemoryStream();var chunk=new byte[4096];int read;
        while((read=await ctx.Request.Body.ReadAsync(chunk.AsMemory(),ctx.RequestAborted))>0){if(buffer.Length+read>GuestScenarioGraph.MaxBytes)throw new InvalidDataException("Graph body too large");buffer.Write(chunk,0,read);}
        return buffer.ToArray();
    }
    internal void Map(RouteGroupBuilder admin,RouteGroupBuilder agent,Store store,GuestSupport support,Func<HttpContext,string> bearer){
        admin.MapGet("/guest-scenario-catalog",()=>Results.Ok(new{revision=GuestScenarioCatalog.Revision,maxSteps=GuestScenarioCatalog.MaxSteps,dialogs=GuestScenarioCatalog.List(),aiEnabled=GuestScenarioDraftAi.Enabled}));
        // Raw bounded input with strict unknown/duplicate property rejection. No persistence or execution.
        admin.MapPost("/guest-scenario-graph/validate",async Task<IResult>(HttpContext ctx)=>{
            if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
            try{var graph=GuestScenarioGraph.Read<GuestScenarioGraph.Draft>(await GraphBody(ctx));var result=GuestScenarioGraph.Validate(graph);return result.Valid?Results.Ok(result):Results.BadRequest(result);}
            catch(Exception e) when(e is InvalidDataException or JsonException){return Results.BadRequest(new{error="Некорректный JSON графа."});}
        });
        admin.MapPost("/guest-scenario-graph/simulate",async Task<IResult>(HttpContext ctx)=>{
            if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
            try{var req=GuestScenarioGraph.Read<GuestScenarioGraph.SimulationRequest>(await GraphBody(ctx));return Results.Ok(GuestScenarioGraph.Simulate(req.Graph,req.Observations));}
            catch(Exception e) when(e is InvalidDataException or JsonException){return Results.BadRequest(new{error="Граф или наблюдения не прошли проверку."});}
        });
        admin.MapPost("/guest-scenario-suggest",async Task<IResult>(HttpContext ctx,GuestScenarioDraftAi.Request req)=>!AdminSessions.SameOrigin(ctx)?Results.Unauthorized():await GuestScenarioDraftAi.Suggest(req,ctx.RequestAborted));
        admin.MapPost("/guest-scenario-draft",(HttpContext ctx,DraftRequest req)=>{
            if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
            var draft=BuildDraft(req,DateTimeOffset.UtcNow);
            if(draft==null)return Results.BadRequest(new{error="Проверьте ID, название, окно, срок и порядок разрешённых шагов."});
            lock(gate){if(entries.Any(e=>e.Envelope.Scenario.Id==draft.Id))return Results.Conflict(new{error="ID уже использован. Выберите новый."});}
            return Results.Ok(draft);
        });
        admin.MapGet("/guest-scenario-library",()=>Results.Ok(new{keyId=Fingerprint(),scenarios=View(DateTimeOffset.UtcNow),limit=Limit}));
        admin.MapPost("/guest-scenario-library",async Task<IResult>(HttpContext ctx)=>{
            if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
            if(ctx.Request.ContentLength>SignedGuestScenarios.MaxBytes)return Results.StatusCode(413);
            try{
                using var buffer=new MemoryStream();var chunk=new byte[4096];int n;
                while((n=await ctx.Request.Body.ReadAsync(chunk.AsMemory(),ctx.RequestAborted))>0){if(buffer.Length+n>SignedGuestScenarios.MaxBytes)return Results.StatusCode(413);buffer.Write(chunk,0,n);}
                return Publish(buffer.ToArray(),DateTimeOffset.UtcNow)?Results.NoContent():Results.Conflict(new{error="ID уже использован или каталог заполнен. Используйте новый ID."});
            }catch(Exception e) when(e is InvalidDataException or JsonException or CryptographicException or ArgumentException){return Results.BadRequest(new{error="Сценарий, подпись, срок действия или доверенный ключ недействительны."});}
        });
        admin.MapPost("/guest-scenario-library/{id}/assign",(HttpContext ctx,string id,Assignment req)=>{
            if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
            if(!req.Confirmed||req.AgentIds==null||req.AgentIds.Length>100||req.AgentIds.Any(a=>!Guid.TryParseExact(a,"N",out _)||!store.Exists(a)))return Results.BadRequest(new{error="Подтвердите список зарегистрированных ПК (до 100)."});
            return Assign(id,req.AgentIds,DateTimeOffset.UtcNow,req.Expected)?Results.NoContent():Results.Conflict(new{error="Сценарий недоступен, назначение изменилось или список содержит дубликаты. Обновите библиотеку."});
        });
        admin.MapPost("/guest-scenario-library/{id}/revoke",(HttpContext ctx,string id,Revocation req)=>{
            if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();if(!req.Confirmed)return Results.BadRequest();
            return Revoke(id)?Results.NoContent():Results.NotFound();
        });
        agent.MapGet("/guest-scenario-library",(HttpContext ctx,string id)=>{
            if(!store.Auth(id,bearer(ctx)))return Results.Unauthorized();
            if(!support.State(id).WindowExploration)return Results.StatusCode(403);
            // Delivery only; no task or executable content is queued.
            return Results.Ok(ForAgent(id,DateTimeOffset.UtcNow));
        });
    }
    internal static void SelfTest(){
        GuestScenarioDraftAi.SelfTest();
        var root=Path.Combine(Path.GetTempPath(),"f5-signed-library-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        try{
            var now=DateTimeOffset.UtcNow;using var rsa=RSA.Create(3072);using var wrong=RSA.Create(3072);
            var key=Path.Combine(root,"guest-scenario-public.xml");var pub=rsa.ToXmlString(false);
            var a=Guid.NewGuid().ToString("N");var b=Guid.NewGuid().ToString("N");
            var draft=new SignedGuestScenarios.Draft(1,"sound-test","Проверка","sound",now.AddMinutes(-1),now.AddDays(1),[new("tab","Запись")]);
            var signed=SignedGuestScenarios.Sign(draft,rsa,now);var bytes=SignedGuestScenarios.Write(signed);
            void Assert(bool ok){if(!ok)throw new InvalidOperationException("Guest scenario library contract failed");}
            var request=new DraftRequest("sound-draft","Черновик","sound",7,[new("tab","Запись"),new("button","Свойства")]);
            Assert(BuildDraft(request,now) is {} generated&&generated.ExpiresAt==now.AddDays(7)&&generated.Steps.Length==2);
            Assert(BuildDraft(request with{Days=91},now)==null&&BuildDraft(request with{Dialog="browser"},now)==null&&BuildDraft(request with{Steps=[new("button","Свойства"),new("tab","Запись")]},now)==null&&BuildDraft(request with{Steps=[new("tab","Запись"),new("tab","Запись")]},now)==null);
            var lib=new GuestScenarioLibrary(root);Assert(lib.Fingerprint()==null&&lib.ForAgent(a,now).Length==0);
            File.WriteAllText(key,pub);Assert(lib.Publish(bytes,now)&&!lib.Publish(bytes,now));Assert(lib.ForAgent(a,now).Length==0);
            Assert(lib.Assign(draft.Id,[a],now,[]));Assert(!lib.Assign(draft.Id,[b],now,[]));Assert(lib.ForAgent(a,now).Length==1&&lib.ForAgent(b,now).Length==0);
            var restored=new GuestScenarioLibrary(root);Assert(restored.ForAgent(a,now).Length==1&&restored.ForAgent(a,now.AddDays(2)).Length==0);
            File.WriteAllText(key,wrong.ToXmlString(false));Assert(restored.ForAgent(a,now).Length==0&&!restored.Assign(draft.Id,[b],now));
            File.WriteAllText(key,pub);Assert(restored.Revoke(draft.Id)&&restored.ForAgent(a,now).Length==0&&!restored.Publish(bytes,now)&&!restored.Assign(draft.Id,[a],now));
            Assert(new GuestScenarioLibrary(root).ForAgent(a,now).Length==0);
            Console.WriteLine("PASS: signed guest scenario library, explicit station assignment, key rotation, expiry, persistent revocation and no ID replay");
        }finally{Directory.Delete(root,true);}
    }
}
