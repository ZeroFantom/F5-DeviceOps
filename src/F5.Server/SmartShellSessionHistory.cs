using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using F5.Shared;

/// <summary>Хранит положительные наблюдения биллинга; никогда не используется для блокировки команды.</summary>
internal sealed class SmartShellSessionHistory {
    internal record Window(string ExternalStationId,string SessionId,DateTimeOffset FirstSeen,DateTimeOffset LastSeen);
    internal record History(DateTimeOffset PollAt,string? CurrentSession,Window[] Windows);
    internal record StationStatus(string StationId,string ExternalStationId,string? ExternalSessionId,string State);
    internal record Status(string MappingState,string State,DateTimeOffset? At,StationStatus[] Stations);
    sealed record Snapshot(DateTimeOffset At,Dictionary<string,ClubSessionObservation> Rows);
    readonly Database database;readonly Store store;readonly SmartShellIntegration integration;readonly ILogger log;
    readonly Dictionary<string,string> mapping;readonly string mappingState;
    Snapshot? current;
    internal SmartShellSessionHistory(Database database,Store store,SmartShellIntegration integration,ILogger log){
        this.database=database;this.store=store;this.integration=integration;this.log=log;
        (mapping,mappingState)=ParseMap(Environment.GetEnvironmentVariable("F5_SMARTSHELL_STATION_MAP"));
    }
    internal static string Key(string id)=>"smartshell-sessions:"+id;
    static (Dictionary<string,string>,string) ParseMap(string? json){
        var map=new Dictionary<string,string>(StringComparer.Ordinal);
        if(string.IsNullOrWhiteSpace(json))return (map,"not-configured");
        try{
            if(json.Length>128*1024)throw new InvalidDataException("Map too large");
            using var doc=JsonDocument.Parse(json);if(doc.RootElement.ValueKind!=JsonValueKind.Object)throw new InvalidDataException("Map must be object");
            var external=new HashSet<string>(StringComparer.Ordinal);
            foreach(var p in doc.RootElement.EnumerateObject()){
                if(!Guid.TryParseExact(p.Name,"N",out var id)||p.Name!=id.ToString("N")||p.Value.ValueKind!=JsonValueKind.String||
                    !long.TryParse(p.Value.GetString(),NumberStyles.None,CultureInfo.InvariantCulture,out var number)||number<=0||
                    p.Value.GetString()!=number.ToString(CultureInfo.InvariantCulture)||!external.Add(p.Value.GetString()!)||!map.TryAdd(p.Name,p.Value.GetString()!)||map.Count>2000)
                    throw new InvalidDataException("Invalid or duplicate mapping");
            }
            return (map,map.Count==0?"not-configured":"configured");
        }catch(Exception e) when(e is JsonException or InvalidDataException){return (new(StringComparer.Ordinal),"invalid");}
    }
    static string Id(JsonElement item){
        if(item.ValueKind!=JsonValueKind.Object||!item.TryGetProperty("id",out var id)||id.ValueKind!=JsonValueKind.Number||!id.TryGetInt64(out var number)||number<=0)throw new InvalidDataException("Invalid host/session ID");
        return number.ToString(CultureInfo.InvariantCulture);
    }
    static JsonElement Array(JsonElement item,string name,int cap){
        if(item.ValueKind!=JsonValueKind.Object||!item.TryGetProperty(name,out var rows)||rows.ValueKind!=JsonValueKind.Array||rows.GetArrayLength()>cap)throw new InvalidDataException("Missing/oversized session collection");
        return rows;
    }
    internal static ClubIntegrationPage<ClubSessionObservation> Parse(string json,DateTimeOffset at){
        using var doc=JsonDocument.Parse(json);var root=doc.RootElement;
        if(root.ValueKind!=JsonValueKind.Object||root.TryGetProperty("errors",out var errors)&&(errors.ValueKind!=JsonValueKind.Array||errors.GetArrayLength()!=0)||
            !root.TryGetProperty("data",out var data)||data.ValueKind!=JsonValueKind.Object)throw new InvalidDataException("SmartShell GraphQL error");
        var rows=Array(data,"hostsOverview",2000);var result=new List<ClubSessionObservation>();var ids=new HashSet<string>(StringComparer.Ordinal);
        foreach(var host in rows.EnumerateArray()){
            var hostId=Id(host);if(!ids.Add(hostId))throw new InvalidDataException("Duplicate host");
            string? positive=null;
            foreach(var session in Array(host,"client_sessions",500).EnumerateArray()){
                var sid=Id(session);
                if(!session.TryGetProperty("status",out var status)||status.ValueKind!=JsonValueKind.String)throw new InvalidDataException("Missing session status");
                if(status.GetString()!="ACTIVE")continue;
                foreach(var assignment in Array(session,"hosts",500).EnumerateArray()){
                    if(assignment.ValueKind!=JsonValueKind.Object||!assignment.TryGetProperty("host",out var assigned)||!assignment.TryGetProperty("finished_at",out var end)||(end.ValueKind!=JsonValueKind.Null&&end.ValueKind!=JsonValueKind.String))throw new InvalidDataException("Invalid assignment");
                    if(Id(assigned)!=hostId||end.ValueKind!=JsonValueKind.Null)continue;
                    if(positive!=null&&positive!=sid)throw new InvalidDataException("Ambiguous active sessions");
                    positive=sid;
                }
            }
            result.Add(new(hostId,positive,positive==null?ClubSessionState.Unknown:ClubSessionState.Occupied,at));
        }
        return new(result,null,at);
    }
    internal static History? Read(SqliteConnection c,SqliteTransaction? t,string id)=>EquipmentHistory.Read<History>(c,t,Key(id));
    internal static History Observe(History? old,string external,string? sid,DateTimeOffset at,bool contiguous){
        var windows=(old?.Windows??[]).Where(x=>x.LastSeen>=at.AddDays(-7)).ToList();
        if(sid!=null){
            if(contiguous&&old?.CurrentSession==sid&&windows.LastOrDefault() is {} last&&last.SessionId==sid&&last.ExternalStationId==external&&at>=last.LastSeen&&at-last.LastSeen<=TimeSpan.FromSeconds(90))
                windows[^1]=last with{LastSeen=at};
            else windows.Add(new(external,sid,at,at));
        }
        return new(at,sid,windows.TakeLast(500).ToArray());
    }
    internal static IncidentSessionObservation? Match(History? history,DateTimeOffset at){
        var w=history?.Windows.Where(x=>x.FirstSeen<=at&&x.LastSeen>=at.AddSeconds(-60)).OrderByDescending(x=>x.FirstSeen).FirstOrDefault();
        return w==null?null:new("smartshell",w.ExternalStationId,w.SessionId,w.FirstSeen,w.LastSeen,w.LastSeen>=at?"window":"prior");
    }
    internal Status View(){
        var snap=Volatile.Read(ref current);var now=DateTimeOffset.UtcNow;
        bool fresh=snap!=null&&snap.At<=now.AddSeconds(5)&&now-snap.At<=TimeSpan.FromSeconds(100);
        var known=store.Views().Select(x=>x.Id).ToHashSet(StringComparer.Ordinal);
        var rows=mapping.Where(x=>known.Contains(x.Key)).Select(p=>{
            ClubSessionObservation? obs=null;if(fresh)snap!.Rows.TryGetValue(p.Value,out obs);
            return new StationStatus(p.Key,p.Value,obs?.ExternalSessionId,obs?.State==ClubSessionState.Occupied?"occupied":"unknown");
        }).ToArray();
        return new(mappingState,mappingState!="configured"?"not-configured":fresh?"read-ok":"unavailable",snap?.At,rows);
    }
    internal async Task Run(CancellationToken ct){
        bool contiguous=false;
        while(!ct.IsCancellationRequested){
            if(mappingState=="configured"){
                try{
                    var page=await integration.ReadSessionsAsync(null,ct);
                    var rows=page.Items.ToDictionary(x=>x.ExternalStationId,StringComparer.Ordinal);
                    var known=store.Views().Select(x=>x.Id).ToHashSet(StringComparer.Ordinal);
                    using(var c=database.Open())using(var t=c.BeginTransaction()){
                        foreach(var p in mapping.Where(p=>known.Contains(p.Key))){
                            using(var check=Database.Command(c,t,"SELECT 1 FROM agents WHERE id=$id",("$id",p.Key)))if(check.ExecuteScalar()==null)continue;
                            rows.TryGetValue(p.Value,out var obs);
                            var history=Observe(Read(c,t,p.Key),p.Value,obs?.State==ClubSessionState.Occupied?obs.ExternalSessionId:null,page.ObservedAt,contiguous);
                            Database.Put(c,t,"settings",Key(p.Key),Database.Json(history));
                        }
                        t.Commit();
                    }
                    Volatile.Write(ref current,new Snapshot(page.ObservedAt,rows));contiguous=true;
                }catch(OperationCanceledException) when(ct.IsCancellationRequested){return;}
                catch(Exception e){Volatile.Write(ref current,null);contiguous=false;log.LogWarning("SmartShell session observations unavailable: {Type}",e.GetType().Name);}
            }
            try{await Task.Delay(TimeSpan.FromSeconds(45),ct);}catch(OperationCanceledException){return;}
        }
    }
    internal static void SelfTest(){
        var now=DateTimeOffset.UtcNow;var id=new string('a',32);
        var (map,state)=ParseMap(JsonSerializer.Serialize(new Dictionary<string,string>{{id,"42"}}));
        if(state!="configured"||map[id]!="42"||ParseMap(JsonSerializer.Serialize(new Dictionary<string,string>{{id,"42"},{new string('b',32),"42"}})).Item2!="invalid")throw new Exception("Session mapping");
        var page=Parse("""{"data":{"hostsOverview":[{"id":42,"client_sessions":[{"id":12,"status":"ACTIVE","hosts":[{"host":{"id":42},"finished_at":null}]}]},{"id":43,"client_sessions":[]},{"id":44,"client_sessions":[{"id":13,"status":"ACTIVE","hosts":[{"host":{"id":45},"finished_at":null}]}]}]}}""",now);
        if(page.Items[0].ExternalSessionId!="12"||page.Items[0].State!=ClubSessionState.Occupied||page.Items.Skip(1).Any(x=>x.State!=ClubSessionState.Unknown))throw new Exception("Session parser");
        var history=Observe(null,"42","12",now,false);
        history=Observe(history,"42","12",now.AddSeconds(45),true);
        if(history.Windows.Length!=1||Match(history,now.AddSeconds(20))?.Relation!="window"||Match(history,now.AddSeconds(90))?.Relation!="prior"||Match(history,now.AddSeconds(106))!=null||Match(history,now.AddSeconds(-1))!=null)throw new Exception("Session evidence interval");
        history=Observe(history,"42",null,now.AddSeconds(60),true);
        history=Observe(history,"42","12",now.AddSeconds(75),true);
        if(history.Windows.Length!=2)throw new Exception("Session gap incorrectly merged");
    }
}
