using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using F5.Shared;

sealed class GuestGraphLibrary {
    const int Limit=100, MaxStore=512*1024;
    readonly object gate=new();
    readonly string path,keyPath;
    readonly JsonSerializerOptions json=new(JsonSerializerDefaults.Web);
    internal sealed record Entry(SignedGuestScenarioGraphs.Envelope Envelope,string[] Agents,bool Revoked);
    internal sealed record Assignment(string[] AgentIds,bool Confirmed,string[]? Expected=null);
    internal sealed record Revocation(bool Confirmed);
    Entry[] entries;
    internal GuestGraphLibrary(string root,string? trustedKeyPath=null){
        path=Path.Combine(root,"guest-graph-library.json");
        // Provision the public key locally, never through an HTTP endpoint or scenario file.
        keyPath=trustedKeyPath??Path.Combine(root,"guest-scenario-public.xml");
        entries=File.Exists(path)?JsonSerializer.Deserialize<Entry[]>(ReadBounded(path,MaxStore),json)??throw new InvalidDataException("Empty scenario library"):[];
        if(entries.Length>Limit||entries.Any(e=>e==null||e.Envelope==null||!GuestScenarioGraph.Validate(e.Envelope.Graph).Valid||e.Agents==null||e.Agents.Length>100||e.Agents.Any(a=>!Guid.TryParseExact(a,"N",out _))||e.Agents.Distinct().Count()!=e.Agents.Length)||entries.Select(e=>e.Envelope.Graph.Id).Distinct().Count()!=entries.Length)throw new InvalidDataException("Invalid guest scenario library");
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
        var e=SignedGuestScenarioGraphs.ReadEnvelope(bytes);
        lock(gate){
            var key=Key();if(key==null||!SignedGuestScenarioGraphs.Verify(e,key,now))throw new InvalidDataException("Подпись, срок или доверенный ключ недействительны.");
            if(entries.Length>=Limit||entries.Any(x=>x.Envelope.Graph.Id==e.Graph.Id))return false;
            Save([..entries,new Entry(e,[],false)]);return true;
        }
    }
    internal bool Assign(string id,string[] ids,DateTimeOffset now,string[]? expected=null){
        if(ids==null||ids.Length>100||ids.Any(a=>!Guid.TryParseExact(a,"N",out _))||ids.Distinct().Count()!=ids.Length)return false;
        lock(gate){var entry=entries.FirstOrDefault(e=>e.Envelope.Graph.Id==id);var key=Key();
            if(entry==null||entry.Revoked||key==null||!SignedGuestScenarioGraphs.Verify(entry.Envelope,key,now)||expected!=null&&(expected.Length>100||!entry.Agents.OrderBy(x=>x,StringComparer.Ordinal).SequenceEqual(expected.OrderBy(x=>x,StringComparer.Ordinal))))return false;
            Save(entries.Select(e=>e==entry?e with{Agents=ids.ToArray()}:e).ToArray());return true;
        }
    }
    internal bool Revoke(string id){
        lock(gate){var entry=entries.FirstOrDefault(e=>e.Envelope.Graph.Id==id);if(entry==null)return false;if(entry.Revoked)return true;
            Save(entries.Select(e=>e==entry?e with{Agents=[],Revoked=true}:e).ToArray());return true;}
    }
    internal object[] View(DateTimeOffset now){
        lock(gate){var key=Key();return entries.Select(e=>(object)new{graph=e.Envelope.Graph,e.Envelope.IssuedAt,e.Envelope.ExpiresAt,e.Envelope.KeyId,agentIds=e.Agents.ToArray(),e.Revoked,verified=!e.Revoked&&key!=null&&SignedGuestScenarioGraphs.Verify(e.Envelope,key,now)}).ToArray();}
    }
    internal SignedGuestScenarioGraphs.Envelope[] ForAgent(string id,DateTimeOffset now){
        lock(gate){var key=Key();if(key==null)return [];
            return entries.Where(e=>!e.Revoked&&e.Agents.Contains(id,StringComparer.Ordinal)&&SignedGuestScenarioGraphs.Verify(e.Envelope,key,now)).Select(e=>e.Envelope with{Graph=e.Envelope.Graph with{Nodes=e.Envelope.Graph.Nodes.ToArray()}}).ToArray();}
    }
    internal void Map(RouteGroupBuilder admin,RouteGroupBuilder agent,Store store,GuestSupport support,Func<HttpContext,string> bearer){
        admin.MapGet("/guest-graph-library",()=>Results.Ok(new{keyId=Fingerprint(),graphs=View(DateTimeOffset.UtcNow),limit=Limit}));
        admin.MapPost("/guest-graph-library",async Task<IResult>(HttpContext ctx)=>{
            if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
            if(ctx.Request.ContentLength>GuestScenarioGraph.MaxBytes)return Results.StatusCode(413);
            try{
                using var buffer=new MemoryStream();var chunk=new byte[4096];int n;
                while((n=await ctx.Request.Body.ReadAsync(chunk.AsMemory(),ctx.RequestAborted))>0){if(buffer.Length+n>GuestScenarioGraph.MaxBytes)return Results.StatusCode(413);buffer.Write(chunk,0,n);}
                return Publish(buffer.ToArray(),DateTimeOffset.UtcNow)?Results.NoContent():Results.Conflict(new{error="ID уже использован или каталог заполнен. Используйте новый ID."});
            }catch(Exception e) when(e is InvalidDataException or JsonException or CryptographicException or ArgumentException){return Results.BadRequest(new{error="Сценарий, подпись, срок действия или доверенный ключ недействительны."});}
        });
        admin.MapPost("/guest-graph-library/{id}/assign",(HttpContext ctx,string id,Assignment req)=>{
            if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
            if(!req.Confirmed||req.Expected==null||req.AgentIds==null||req.AgentIds.Length>100||req.AgentIds.Any(a=>!Guid.TryParseExact(a,"N",out _)||!store.Exists(a)))return Results.BadRequest(new{error="Подтвердите список зарегистрированных ПК (до 100)."});
            return Assign(id,req.AgentIds,DateTimeOffset.UtcNow,req.Expected)?Results.NoContent():Results.Conflict(new{error="Сценарий недоступен, назначение изменилось или список содержит дубликаты. Обновите библиотеку."});
        });
        admin.MapPost("/guest-graph-library/{id}/revoke",(HttpContext ctx,string id,Revocation req)=>{
            if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();if(!req.Confirmed)return Results.BadRequest();
            return Revoke(id)?Results.NoContent():Results.NotFound();
        });
        agent.MapGet("/guest-graph-library",(HttpContext ctx,string id)=>{
            if(!store.Auth(id,bearer(ctx)))return Results.Unauthorized();
            if(!support.State(id).WindowExploration)return Results.StatusCode(403);
            // Delivery only; no task or executable content is queued.
            return Results.Ok(ForAgent(id,DateTimeOffset.UtcNow));
        });
    }
    internal static void SelfTest(){
        var root=Path.Combine(Path.GetTempPath(),"f5-graph-library-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        try{
            var now=DateTimeOffset.UtcNow;using var rsa=RSA.Create(3072);using var wrong=RSA.Create(3072);
            var pub=rsa.ToXmlString(false);var path=Path.Combine(root,"guest-scenario-public.xml");
            var a=Guid.NewGuid().ToString("N");var b=Guid.NewGuid().ToString("N");
            var graph=new GuestScenarioGraph.Draft(2,"graph-test","Проверка","sound","action",[
                new("action","action",new("tab","Запись"),5000,Next:"done",OnFailure:"failed",OnTimeout:"failed"),
                new("done","end",Result:"success"),new("failed","end",Result:"failure")]);
            var signed=SignedGuestScenarioGraphs.Sign(graph,rsa,now,1);var bytes=SignedGuestScenarioGraphs.Write(signed);
            void Assert(bool ok){if(!ok)throw new InvalidOperationException("Guest graph library contract failed");}
            var lib=new GuestGraphLibrary(root);Assert(lib.Fingerprint()==null);
            File.WriteAllText(path,pub);Assert(lib.Publish(bytes,now)&&!lib.Publish(bytes,now));
            Assert(lib.ForAgent(a,now).Length==0&&lib.Assign(graph.Id,[a],now,[]));
            Assert(!lib.Assign(graph.Id,[b],now,[])&&lib.ForAgent(a,now).Length==1&&lib.ForAgent(b,now).Length==0);
            Assert(lib.ForAgent(a,now.AddDays(2)).Length==0);
            var reopened=new GuestGraphLibrary(root);Assert(reopened.ForAgent(a,now).Single().Graph.Id==graph.Id);
            File.WriteAllText(path,wrong.ToXmlString(false));Assert(reopened.ForAgent(a,now).Length==0);
            File.WriteAllText(path,pub);Assert(reopened.Revoke(graph.Id)&&reopened.ForAgent(a,now).Length==0&&!reopened.Assign(graph.Id,[a],now,[])&&!reopened.Publish(bytes,now));
            Assert(new GuestGraphLibrary(root).ForAgent(a,now).Length==0);
            Console.WriteLine("PASS: signed graph library assignment, independent key, expiry, revocation and persistence");
        }finally{Directory.Delete(root,true);}
    }
}
