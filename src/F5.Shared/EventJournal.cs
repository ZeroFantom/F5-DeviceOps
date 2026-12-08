using System.Text.Json;
using System.Net.Http;
namespace F5.Shared;
public record ClientEvent(string Id,DateTimeOffset At,string Code,string? JobId=null);
public record EventBatch(ClientEvent[] Events);
public static class EventCodes {
    public static bool Valid(string? code)=>code is "started" or "connected" or "disconnected" or "job-started" or "job-completed" or "job-failed" or "job-declined" or "inventory-failed" or "inventory-completed" or "hardware-failed" or "software-failed" or "software-completed" or "device-tests-opened" or "device-tests-error" or "process-close-request" or "events-dropped" or "device-tests-defect" or "device-tests-passed" or "local-source-opened" or "local-rgb-applied" or "local-rgb-failed";
}
// Small persistent FIFO; no exception strings, credentials, command lines or personal input.
public sealed class EventJournal(string folder) {
    readonly object gate=new(); readonly SemaphoreSlim sending=new(1); readonly Dictionary<string,DateTimeOffset> last=new();
    string? identity; string? path; List<ClientEvent> queue=[]; DateTimeOffset next;
    public void Bind(string id){lock(gate){if(identity==id)return;if(!Guid.TryParseExact(id,"N",out _))return;identity=id;path=Path.Combine(folder,"events-"+id+".json");queue=[];last.Clear();next=default;try{if(File.Exists(path))queue=(JsonSerializer.Deserialize<List<ClientEvent>>(File.ReadAllText(path))??[]).TakeLast(512).ToList();}catch{} AddLocked("started",null);}}
    void Save(){if(path==null)return;try{Directory.CreateDirectory(folder);File.WriteAllText(path+".tmp",JsonSerializer.Serialize(queue));File.Move(path+".tmp",path,true);}catch{}}
    void AddLocked(string code,string? job){if(path==null||!EventCodes.Valid(code))return;var now=DateTimeOffset.UtcNow;var k=code+":"+job;if(last.TryGetValue(k,out var at)&&now-at<(code=="inventory-completed"?TimeSpan.FromMinutes(30):TimeSpan.FromSeconds(30)))return;if(last.Count>=1024)last.Clear();last[k]=now;if(queue.Count>=512){queue.RemoveRange(0,2);queue.Add(new(Guid.NewGuid().ToString("N"),now,"events-dropped"));}queue.Add(new(Guid.NewGuid().ToString("N"),now,code,job));Save();}
    public void Add(string code,string? job=null){lock(gate)AddLocked(code,job);}
    public async Task Flush(Func<EventBatch,Task<HttpResponseMessage>> send){if(!await sending.WaitAsync(0))return;try{ClientEvent[] items;string? bound;lock(gate){if(queue.Count==0||DateTimeOffset.UtcNow<next)return;next=DateTimeOffset.UtcNow.AddSeconds(30+Random.Shared.Next(0,10));items=queue.Take(64).ToArray();bound=identity;}try{using var r=await send(new(items));if(!r.IsSuccessStatusCode)return;lock(gate){if(bound!=identity)return;var ids=items.Select(x=>x.Id).ToHashSet();queue.RemoveAll(x=>ids.Contains(x.Id));Save();}}catch{} }finally{sending.Release();}}
}
