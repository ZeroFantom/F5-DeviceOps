using System.Text.Json;
using System.Net.Http;
namespace F5.Shared;
public record ClientEvent(string Id,DateTimeOffset At,string Code,string? JobId=null);
public record EventBatch(ClientEvent[] Events);
public static class EventCodes {
    public static bool Valid(string? code)=>code is "started" or "connected" or "disconnected" or "job-started" or "job-completed" or "job-failed" or "job-declined" or "inventory-failed" or "inventory-completed" or "hardware-failed" or "software-failed" or "software-completed" or "device-tests-opened" or "device-tests-error" or "process-close-request" or "events-dropped" or "device-tests-defect" or "device-tests-passed" or "local-source-opened" or "local-rgb-applied" or "local-rgb-failed" or "ipc-timeout" or "ipc-invalid-frame" or "ipc-truncated-frame" or "ipc-upstream-failed" or "ipc-io-failed" or "ipc-unexpected-failure";
}
/// <summary>Ограниченная персистентная очередь событий; хранит только разрешённые коды и идентификаторы.</summary>
/// <remarks>Не повторяет задания. Повторяется только доставка событий с неизменными ID.</remarks>
public sealed class EventJournal(string folder,Action<string>? diagnostic=null) {
    readonly object gate=new(); readonly SemaphoreSlim sending=new(1); readonly Dictionary<string,DateTimeOffset> last=new();
    readonly Dictionary<string,DateTimeOffset> lastDiagnostic=new();
    string? identity; string? path; List<ClientEvent> queue=[]; DateTimeOffset next;

    // Fixed codes only; callback errors cannot interrupt the application.
    void Report(string code){if(diagnostic==null)return;lock(gate){var now=DateTimeOffset.UtcNow;if(lastDiagnostic.TryGetValue(code,out var at)&&now-at<TimeSpan.FromMinutes(1))return;lastDiagnostic[code]=now;}try{diagnostic(code);}catch{}}
    static bool Valid(ClientEvent? e,DateTimeOffset now)=>e!=null&&Guid.TryParseExact(e.Id,"N",out _)&&EventCodes.Valid(e.Code)&&(e.JobId==null||Guid.TryParseExact(e.JobId,"N",out _))&&e.At<=now.AddMinutes(10);

    /// <summary>Привязывает журнал к станции, проверяя сохранённые события до отправки.</summary>
    public void Bind(string id){
        lock(gate){
            if(identity==id||!Guid.TryParseExact(id,"N",out _))return;
            identity=id;path=Path.Combine(folder,"events-"+id+".json");queue=[];last.Clear();next=default;
            try{
                if(File.Exists(path)){
                    // Bound input even if a local file has been damaged or replaced.
                    if(new FileInfo(path).Length>2*1024*1024)throw new InvalidDataException("Event journal exceeds limit");
                    var restored=JsonSerializer.Deserialize<List<ClientEvent?>>(File.ReadAllText(path))??[];
                    var now=DateTimeOffset.UtcNow;
                    queue=restored.Where(e=>Valid(e,now)).Select(e=>e!).DistinctBy(e=>e.Id).TakeLast(512).ToList();
                    if(queue.Count!=restored.Count)Report("JOURNAL_INVALID_RECORDS");
                }
            }catch{Report("JOURNAL_READ_FAILED");}
            AddLocked("started",null);
        }
    }

    void Save(){if(path==null)return;try{Directory.CreateDirectory(folder);File.WriteAllText(path+".tmp",JsonSerializer.Serialize(queue));File.Move(path+".tmp",path,true);}catch{Report("JOURNAL_WRITE_FAILED");}}
    void AddLocked(string code,string? job){if(path==null||!EventCodes.Valid(code)||(job!=null&&!Guid.TryParseExact(job,"N",out _)))return;var now=DateTimeOffset.UtcNow;var k=code+":"+job;if(last.TryGetValue(k,out var at)&&now-at<(code=="inventory-completed"?TimeSpan.FromMinutes(30):TimeSpan.FromSeconds(30)))return;if(last.Count>=1024)last.Clear();last[k]=now;if(queue.Count>=512){queue.RemoveRange(0,2);queue.Add(new(Guid.NewGuid().ToString("N"),now,"events-dropped"));}queue.Add(new(Guid.NewGuid().ToString("N"),now,code,job));Save();}

    /// <summary>Добавляет разрешённое событие, ограничивая очередь и частоту одинаковых записей.</summary>
    public void Add(string code,string? job=null){lock(gate)AddLocked(code,job);}

    /// <summary>Отправляет до 64 событий и удаляет их только после подтверждения сервера.</summary>
    public async Task Flush(Func<EventBatch,Task<HttpResponseMessage>> send){
        if(!await sending.WaitAsync(0))return;
        try{
            ClientEvent[] items;string? bound;
            lock(gate){if(queue.Count==0||DateTimeOffset.UtcNow<next)return;next=DateTimeOffset.UtcNow.AddSeconds(30+Random.Shared.Next(0,10));items=queue.Take(64).ToArray();bound=identity;}
            try{
                using var r=await send(new(items));
                if(!r.IsSuccessStatusCode){Report("JOURNAL_DELIVERY_REJECTED");return;}
                lock(gate){if(bound!=identity)return;var ids=items.Select(x=>x.Id).ToHashSet();queue.RemoveAll(x=>ids.Contains(x.Id));Save();}
            }catch{Report("JOURNAL_DELIVERY_FAILED");}
        }finally{sending.Release();}
    }

    /// <summary>Проверяет фильтрацию повреждённых событий и сохранение ID при повторной доставке.</summary>
    public static async Task SelfTestAsync(){
        var root=Path.Combine(Path.GetTempPath(),"f5-journal-test-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try{
            var id=Guid.NewGuid().ToString("N");var e=new ClientEvent(Guid.NewGuid().ToString("N"),DateTimeOffset.UtcNow,"connected");
            File.WriteAllText(Path.Combine(root,"events-"+id+".json"),JsonSerializer.Serialize<ClientEvent?[]>([e,null,e,new("invalid",DateTimeOffset.UtcNow,"connected"),new(Guid.NewGuid().ToString("N"),DateTimeOffset.UtcNow,"unknown")]));
            var diagnostics=new List<string>();var journal=new EventJournal(root,diagnostics.Add);journal.Bind(id);journal.Add("job-failed","invalid");
            ClientEvent[]? first=null;
            await journal.Flush(batch=>{first=batch.Events;return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable));});
            if(first==null||first.Length!=2||first.Count(x=>x.Id==e.Id)!=1||!diagnostics.Contains("JOURNAL_INVALID_RECORDS")||!diagnostics.Contains("JOURNAL_DELIVERY_REJECTED"))throw new InvalidOperationException("Journal recovery failed");
            journal.next=default;await journal.Flush(batch=>{if(!batch.Events.SequenceEqual(first))throw new InvalidOperationException("Journal event IDs changed");return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK));});
            if(journal.queue.Count!=0)throw new InvalidOperationException("Confirmed journal events not removed");
            var corrupt=Guid.NewGuid().ToString("N");File.WriteAllText(Path.Combine(root,"events-"+corrupt+".json"),"{");journal.Bind(corrupt);
            if(journal.queue.Count!=1||!diagnostics.Contains("JOURNAL_READ_FAILED"))throw new InvalidOperationException("Invalid JSON recovery failed");
        }finally{Directory.Delete(root,true);}
    }
}
