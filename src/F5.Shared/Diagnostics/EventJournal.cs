using System.Text.Json;
using System.Net.Http;
namespace F5.Shared;
/// <summary>Событие станции с постоянным идентификатором для повторной доставки и необязательной привязкой к заданию.</summary>
public record ClientEvent(string Id,DateTimeOffset At,string Code,string? JobId=null);
/// <summary>Пакет событий станции, передаваемый серверу за один запрос.</summary>
public record EventBatch(ClientEvent[] Events);
/// <summary>Список разрешённых кодов событий локального журнала станции.</summary>
public static class EventCodes {
    /// <summary>Код события о неудачной попытке настройки подсветки мыши.</summary>
    public const string MouseLightingFailed="rgb-mouse-failed";
    /// <summary>Проверяет, разрешено ли записывать и передавать указанный код события.</summary>
    public static bool Valid(string? code)=>code is "started" or "connected" or "disconnected" or "job-started" or "job-completed" or "job-failed" or "job-declined" or "job-cancelled" or "inventory-failed" or "inventory-completed" or "hardware-failed" or "ssh-repair-policy" or "ssh-repair-account" or "ssh-repair-conflict" or "ssh-repair-failed" or "ssh-repair-completed" or
        "ssh-repair-external" or "ssh-repair-stopped" or "ssh-repair-rollback" or "ssh-repair-rollback-failed" or "ssh-repair-unlisted" or "ssh-repair-capability" or "ssh-repair-restart" or "ssh-repair-download" or "ssh-repair-verification" or "ssh-repair-msi" or "ssh-repair-service" or "ssh-repair-config" or "ssh-repair-timeout" or "ssh-repair-evidence" or
        "chrome-driver-ready" or "chrome-driver-failed" or "rgb-sdk-failed" or "rgb-sdk-reboot" or
        "software-failed" or "software-completed" or "device-tests-opened" or "device-tests-error" or "process-close-request" or "events-dropped" or "device-tests-defect" or "device-tests-passed" or "local-source-opened" or "local-rgb-applied" or "local-rgb-failed" or MouseLightingFailed or "rgb-restore-keyboard-failed" or "rgb-keyboard-failed" or "rgb-package-failed" or "rgb-pawn-reboot" or "rgb-openrgb-fallback" or "rgb-switch-failed" or "rgb-restore-board-failed" or "rgb-restore-dram-failed" or "rgb-restore-mouse-failed" or "rgb-storage-failed" or "ipc-timeout" or "ipc-invalid-frame" or "ipc-truncated-frame" or "ipc-upstream-failed" or "ipc-io-failed" or "ipc-unexpected-failure" or "journal-invalid-records" or "journal-read-failed" or "journal-write-failed" or "journal-delivery-rejected" or "journal-delivery-failed" or "component-spool-invalid" or "component-spool-read-failed" or "component-spool-delivery-rejected" or "component-spool-delivery-failed" or "component-spool-cleanup-failed" or "network-monitor-failed" or "result-delivery-failed" or "desktop-operation-failed" or "realtime-unavailable" or "realtime-wake-failed" or "heartbeat-registration-rejected" or "heartbeat-station-not-found" or "heartbeat-server-unavailable" or "heartbeat-timeout" or "heartbeat-ipc-access-denied" or "heartbeat-invalid-response" or "heartbeat-ipc-failed" or "heartbeat-transport-failed" or "heartbeat-request-failed" or "server-address-recovered";
}
/// <summary>Ограниченная персистентная очередь событий; хранит только разрешённые коды и идентификаторы.</summary>
/// <remarks>Не повторяет задания. Повторяется только доставка событий с неизменными ID.</remarks>
public sealed class EventJournal(string folder,Action<string>? diagnostic=null) {
    readonly object gate=new(); readonly SemaphoreSlim sending=new(1); readonly Dictionary<string,DateTimeOffset> last=new();
    readonly Dictionary<string,DateTimeOffset> lastDiagnostic=new();
    string? identity; string? path; List<ClientEvent> queue=[]; DateTimeOffset next; long generation;

    // Journal failures enqueue a diagnostic in memory only. Never call Save from this path.
    void Report(string code){
        var eventCode=code.ToLowerInvariant().Replace('_','-');
        lock(gate){
            var now=DateTimeOffset.UtcNow;
            if(lastDiagnostic.TryGetValue(code,out var at)&&now-at<TimeSpan.FromMinutes(1))return;
            lastDiagnostic[code]=now;
            if(path!=null&&EventCodes.Valid(eventCode))Enqueue(eventCode,null,now);
        }
        try{diagnostic?.Invoke(code);}catch{/* Optional external logger. */}
    }
    void Enqueue(string code,string? job,DateTimeOffset now){
        if(queue.Count>=512){queue.RemoveRange(0,2);queue.Add(new(Guid.NewGuid().ToString("N"),now,"events-dropped"));}
        queue.Add(new(Guid.NewGuid().ToString("N"),now,code,job));
    }
    static bool Valid(ClientEvent? e,DateTimeOffset now)=>e!=null&&Guid.TryParseExact(e.Id,"N",out _)&&EventCodes.Valid(e.Code)&&(e.JobId==null||Guid.TryParseExact(e.JobId,"N",out _))&&e.At!=default&&e.At<=now.AddMinutes(10);

    /// <summary>Привязывает журнал к станции, проверяя сохранённые события до отправки.</summary>
    public void Bind(string id){
        lock(gate){
            if(identity==id||!Guid.TryParseExact(id,"N",out _))return;
            generation++;identity=id;path=Path.Combine(folder,"events-"+id+".json");queue=[];last.Clear();lastDiagnostic.Clear();next=default;
            try{
                if(File.Exists(path)){
                    // Bound input even if a local file has been damaged or replaced.
                    using var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
                    if(input.Length is <1 or >2*1024*1024)throw new InvalidDataException("Invalid event journal size");
                    var restored=JsonSerializer.Deserialize<List<ClientEvent?>>(input)??throw new InvalidDataException("Null event journal");
                    var now=DateTimeOffset.UtcNow;
                    queue=restored.Where(e=>Valid(e,now)).Select(e=>e!).DistinctBy(e=>e.Id).TakeLast(512).ToList();
                    if(queue.Count!=restored.Count)Report("JOURNAL_INVALID_RECORDS");
                }
            }catch{Report("JOURNAL_READ_FAILED");}
            AddLocked("started",null);
        }
    }

    void Save(){
        if(path==null)return;
        var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            Directory.CreateDirectory(folder);
            using(var f=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){JsonSerializer.Serialize(f,queue);f.Flush(true);}
            File.Move(temp,path,true);
        }catch{Report("JOURNAL_WRITE_FAILED");}
        finally{try{File.Delete(temp);}catch{/* A failed cleanup must not replace the original diagnostic. */}}
    }
    void AddLocked(string code,string? job){if(path==null||!EventCodes.Valid(code)||(job!=null&&!Guid.TryParseExact(job,"N",out _)))return;var now=DateTimeOffset.UtcNow;var k=code+":"+job;if(last.TryGetValue(k,out var at)&&now-at<(code=="inventory-completed"?TimeSpan.FromMinutes(30):TimeSpan.FromSeconds(30)))return;if(last.Count>=1024)last.Clear();last[k]=now;Enqueue(code,job,now);Save();}

    /// <summary>Добавляет разрешённое событие, ограничивая очередь и частоту одинаковых записей.</summary>
    public void Add(string code,string? job=null){lock(gate)AddLocked(code,job);}

    // Persist delivery diagnostics on the same binding only; Save reports its own failure without recursion.
    void DeliveryFailure(long bound,string code){
        lock(gate){
            if(bound!=generation)return;
            Report(code);
            Save();
        }
    }

    /// <summary>Отправляет до 64 событий и удаляет их только после подтверждения сервера для того же поколения привязки.</summary>
    public async Task Flush(Func<EventBatch,Task<HttpResponseMessage>> send){
        if(!await sending.WaitAsync(0))return;
        try{
            ClientEvent[] items;long bound;
            lock(gate){if(queue.Count==0||DateTimeOffset.UtcNow<next)return;next=DateTimeOffset.UtcNow.AddSeconds(30+Random.Shared.Next(0,10));items=queue.Take(64).ToArray();bound=generation;}
            try{
                using var r=await send(new(items));
                if(!r.IsSuccessStatusCode){DeliveryFailure(bound,"JOURNAL_DELIVERY_REJECTED");return;}
                lock(gate){if(bound!=generation)return;var ids=items.Select(x=>x.Id).ToHashSet();queue.RemoveAll(x=>ids.Contains(x.Id));Save();}
            }catch{DeliveryFailure(bound,"JOURNAL_DELIVERY_FAILED");}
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
            if(first==null||first.Length!=3||first.Count(x=>x.Id==e.Id)!=1||!diagnostics.Contains("JOURNAL_INVALID_RECORDS")||!diagnostics.Contains("JOURNAL_DELIVERY_REJECTED"))throw new InvalidOperationException("Journal recovery failed");
            var saved=JsonSerializer.Deserialize<ClientEvent[]>(File.ReadAllText(Path.Combine(root,"events-"+id+".json")));
            if(saved==null||!saved.Any(x=>x.Code=="journal-delivery-rejected"))throw new InvalidOperationException("Delivery diagnostic not durable");
            journal.next=default;await journal.Flush(batch=>{if(!batch.Events.Take(first.Length).SequenceEqual(first)||!batch.Events.Any(x=>x.Code=="journal-delivery-rejected"))throw new InvalidOperationException("Journal event IDs or failure diagnostic missing");return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK));});
            if(journal.queue.Count!=0)throw new InvalidOperationException("Confirmed journal events not removed");
            var corrupt=Guid.NewGuid().ToString("N");File.WriteAllText(Path.Combine(root,"events-"+corrupt+".json"),"{");journal.Bind(corrupt);
            if(journal.queue.Count!=2||!journal.queue.Any(x=>x.Code=="journal-read-failed")||!diagnostics.Contains("JOURNAL_READ_FAILED"))throw new InvalidOperationException("Invalid JSON recovery failed");
            // An in-flight response from an earlier binding must not modify the new queue, even A -> B -> A.
            var pending=new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            var prior=journal.Flush(_=>pending.Task);
            var other=Guid.NewGuid().ToString("N");journal.Bind(other);journal.Bind(corrupt);
            var before=journal.queue.ToArray();var diagnosticCount=diagnostics.Count;
            pending.SetResult(new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable));
            await prior;
            if(!journal.queue.SequenceEqual(before)||diagnostics.Count!=diagnosticCount)
                throw new InvalidOperationException("Stale delivery failure contaminated new binding");
            var accepted=new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            journal.next=default;var oldSuccess=journal.Flush(_=>accepted.Task);
            journal.Bind(other);journal.Bind(corrupt);before=journal.queue.ToArray();
            accepted.SetResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK));await oldSuccess;
            if(!journal.queue.SequenceEqual(before))throw new InvalidOperationException("Stale acknowledgement deleted events from new binding");
            journal.next=default;await journal.Flush(_=>Task.FromException<HttpResponseMessage>(new IOException("fixture")));
            if(!journal.queue.Any(x=>x.Code=="journal-delivery-failed"))throw new InvalidOperationException("Transport failure lost");
            var invalidTime=Guid.NewGuid().ToString("N");File.WriteAllText(Path.Combine(root,"events-"+invalidTime+".json"),JsonSerializer.Serialize(new[]{new ClientEvent(Guid.NewGuid().ToString("N"),default,"connected")}));
            journal.Bind(invalidTime);
            if(journal.queue.Any(x=>x.Code=="connected")||!journal.queue.Any(x=>x.Code=="journal-invalid-records"))throw new InvalidOperationException("Invalid event timestamp accepted");
            var blocked=Path.Combine(root,"blocked");File.WriteAllText(blocked,"file");
            var unavailable=new EventJournal(blocked);unavailable.Bind(id);
            if(unavailable.queue.Count!=2||!unavailable.queue.Any(x=>x.Code=="journal-write-failed"))throw new InvalidOperationException("Journal failure recursed or was hidden");
        }finally{Directory.Delete(root,true);}
    }
}
