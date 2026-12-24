using System.Text.Json;
namespace F5.Shared;
/// <summary>Неизменяемые события доверенных локальных Worker/Updater; отправляет только Service.</summary>
public static class ComponentEventSpool {
    /// <summary>Проверяет, может ли указанный компонент создавать события в локальной очереди.</summary>
    public static bool SourceValid(string? source)=>source is "worker" or "updater";
    /// <summary>Сверяет код события со списком разрешённых событий конкретного компонента.</summary>
    public static bool CodeValid(string source,string? code){
        if(source=="worker")return code is "worker-started" or "worker-stopped" or "worker-job-started" or "worker-verified" or "worker-job-completed" or "worker-review" or "studio-started" or "studio-completed" or "studio-saved" or "events-dropped" || (code!=null&&code.StartsWith("worker-step-",StringComparison.Ordinal)&&int.TryParse(code.AsSpan(12),out var n)&&n is >=1 and <=40&&code=="worker-step-"+n);
        return source=="updater"&&(code is "updater-waiting" or "updater-downloading" or "updater-applying" or "updater-completed" or "updater-failed" or "updater-rolled-back" or "migration-started" or "migration-completed" or "migration-review" or "migration-restored" or "events-dropped" or "updater-agent-resume-failed" or "updater-self-package-staged" or "updater-self-package-not-staged" or "updater-self-handoff-armed" or "updater-self-completed" or "updater-self-rolled-back" or "updater-self-result-retained");
    }
    static string Folder(string root,string source,string id){if(!SourceValid(source)||!Guid.TryParseExact(id,"N",out _))throw new InvalidDataException("Invalid component spool identity");return Path.Combine(root,"component-events",id,source);}
    /// <summary>Сохраняет разрешённое событие. Ошибка журнала не прерывает обслуживание.</summary>
    public static void Add(string root,string source,string code,string? job=null){try{
        if(!CodeValid(source,code)||(job!=null&&!Guid.TryParseExact(job,"N",out _)))return;
        using var settings=JsonDocument.Parse(File.ReadAllText(Path.Combine(root,"settings.json")));var id=settings.RootElement.EnumerateObject().FirstOrDefault(p=>p.Name.Equals("id",StringComparison.OrdinalIgnoreCase)).Value.GetString();if(id==null)return;
        var folder=Folder(root,source,id);Directory.CreateDirectory(folder);
        // Bound storage even during an extended disconnect; drop oldest entries, not the current event.
        var files=Directory.EnumerateFiles(folder,"*.json").OrderBy(p=>Path.GetFileName(p),StringComparer.Ordinal).ToArray();
        if(files.Length>=512){foreach(var path in files.Take(files.Length-510))File.Delete(path);Write("events-dropped",null);}
        Write(code,job);
        void Write(string c,string? j){var e=new ClientEvent(Guid.NewGuid().ToString("N"),DateTimeOffset.UtcNow,c,j);InstallerProtocol.Write(Path.Combine(folder,e.At.UtcDateTime.Ticks.ToString("D19")+"-"+e.Id+".json"),e);}
    }catch(Exception e){try{System.Diagnostics.Trace.TraceWarning("Component spool write failed: {0}",e.GetType().Name);}catch{/* Logging cannot interrupt maintenance. */}}}
    /// <summary>Доставляет до 64 событий с прежними ID; повреждённые записи не блокируют очередь.</summary>
    public static async Task Flush(string root,string source,string id,Func<EventBatch,Task<HttpResponseMessage>> send,Action<string>? diagnostic=null){
        void Report(string code){try{diagnostic?.Invoke(code);}catch{/* Optional diagnostic sink. */}}
        void Delete(string path){try{File.Delete(path);}catch(FileNotFoundException){}catch{Report("component-spool-cleanup-failed");}}
        try{
            var folder=Folder(root,source,id);if(!Directory.Exists(folder))return;
            var pending=new List<(string Path,ClientEvent Event)>();
            var now=DateTimeOffset.UtcNow;
            foreach(var path in Directory.EnumerateFiles(folder,"*.json").OrderBy(p=>Path.GetFileName(p),StringComparer.Ordinal).Take(64)){
                try{
                    using var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
                    if(input.Length is <1 or >8192)throw new InvalidDataException("Invalid component event size");
                    var e=JsonSerializer.Deserialize<ClientEvent>(input);
                    if(e==null||!CodeValid(source,e.Code)||!Guid.TryParseExact(e.Id,"N",out _)||
                        e.At==default||e.At>now.AddMinutes(10)||(e.JobId!=null&&!Guid.TryParseExact(e.JobId,"N",out _)))
                        throw new InvalidDataException("Invalid component event");
                    pending.Add((path,e));
                }catch(FileNotFoundException){}
                catch(Exception e) when(e is JsonException or InvalidDataException){Report("component-spool-invalid");Delete(path);}
                catch(Exception e) when(e is IOException or UnauthorizedAccessException){Report("component-spool-read-failed");}
            }
            if(pending.Count==0)return;
            using var response=await send(new(pending.Select(x=>x.Event).ToArray()));
            if(!response.IsSuccessStatusCode){Report("component-spool-delivery-rejected");return;}
            foreach(var item in pending)Delete(item.Path);
        }catch{Report("component-spool-delivery-failed");}
    }

    /// <summary>Проверяет повреждённые и чрезмерные записи, отказ сервера и повтор доставки только событий.</summary>
    public static async Task SelfTestAsync(){
        var root=Path.Combine(Path.GetTempPath(),"f5-component-spool-"+Guid.NewGuid().ToString("N"));
        var pc=Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(root);
        try{
            File.WriteAllText(Path.Combine(root,"settings.json"),JsonSerializer.Serialize(new{Id=pc}));
            Add(root,"worker","worker-review");
            var folder=Folder(root,"worker",pc);
            File.WriteAllText(Path.Combine(folder,"000-invalid.json"),"{");
            File.WriteAllText(Path.Combine(folder,"001-large.json"),new string('x',8193));
            File.WriteAllText(Path.Combine(folder,"002-future.json"),JsonSerializer.Serialize(new ClientEvent(Guid.NewGuid().ToString("N"),DateTimeOffset.UtcNow.AddHours(1),"worker-review")));
            var codes=new List<string>();ClientEvent[]? first=null;
            await Flush(root,"worker",pc,b=>{first=b.Events;return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable));},codes.Add);
            if(first is not {Length:1}||Directory.GetFiles(folder,"*.json").Length!=1||
                codes.Count(c=>c=="component-spool-invalid")!=3||!codes.Contains("component-spool-delivery-rejected"))
                throw new InvalidOperationException("Component spool rejection test failed");
            bool same=false;
            await Flush(root,"worker",pc,b=>{same=b.Events.SequenceEqual(first);return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK));},codes.Add);
            if(!same||Directory.GetFiles(folder,"*.json").Length!=0)throw new InvalidOperationException("Component spool delivery test failed");
        }finally{Directory.Delete(root,true);}
    }
}
