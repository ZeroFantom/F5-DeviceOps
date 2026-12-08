using System.Text.Json;
namespace F5.Shared;
// Trusted local producers (admin Worker / SYSTEM Updater) write immutable events. Only the service uploads them.
public static class ComponentEventSpool {
    public static bool SourceValid(string? source)=>source is "worker" or "updater";
    public static bool CodeValid(string source,string? code){
        if(source=="worker")return code is "worker-started" or "worker-stopped" or "worker-job-started" or "worker-verified" or "worker-job-completed" or "worker-review" or "studio-started" or "studio-completed" or "studio-saved" or "events-dropped" || (code!=null&&code.StartsWith("worker-step-",StringComparison.Ordinal)&&int.TryParse(code.AsSpan(12),out var n)&&n is >=1 and <=40&&code=="worker-step-"+n);
        return source=="updater"&&(code is "updater-waiting" or "updater-downloading" or "updater-applying" or "updater-completed" or "updater-failed" or "updater-rolled-back" or "migration-started" or "migration-completed" or "migration-review" or "migration-restored" or "events-dropped");
    }
    static string Folder(string root,string source,string id){if(!SourceValid(source)||!Guid.TryParseExact(id,"N",out _))throw new InvalidDataException("Invalid component spool identity");return Path.Combine(root,"component-events",id,source);}
    public static void Add(string root,string source,string code,string? job=null){try{
        if(!CodeValid(source,code)||(job!=null&&!Guid.TryParseExact(job,"N",out _)))return;
        using var settings=JsonDocument.Parse(File.ReadAllText(Path.Combine(root,"settings.json")));var id=settings.RootElement.EnumerateObject().FirstOrDefault(p=>p.Name.Equals("id",StringComparison.OrdinalIgnoreCase)).Value.GetString();if(id==null)return;
        var folder=Folder(root,source,id);Directory.CreateDirectory(folder);
        // Bound storage even during an extended disconnect; drop oldest entries, not the current event.
        var files=Directory.EnumerateFiles(folder,"*.json").OrderBy(p=>Path.GetFileName(p),StringComparer.Ordinal).ToArray();
        if(files.Length>=512){foreach(var path in files.Take(files.Length-510))File.Delete(path);Write("events-dropped",null);}
        Write(code,job);
        void Write(string c,string? j){var e=new ClientEvent(Guid.NewGuid().ToString("N"),DateTimeOffset.UtcNow,c,j);InstallerProtocol.Write(Path.Combine(folder,e.At.UtcDateTime.Ticks.ToString("D19")+"-"+e.Id+".json"),e);}
    }catch{/* Logging cannot interrupt maintenance. */}}
    public static async Task Flush(string root,string source,string id,Func<EventBatch,Task<HttpResponseMessage>> send){
        try{var folder=Folder(root,source,id);if(!Directory.Exists(folder))return;var pending=new List<(string Path,ClientEvent Event)>();foreach(var path in Directory.EnumerateFiles(folder,"*.json").OrderBy(p=>Path.GetFileName(p),StringComparer.Ordinal).Take(64)){
            try{var e=InstallerProtocol.Read<ClientEvent>(path);if(!CodeValid(source,e.Code)||!Guid.TryParseExact(e.Id,"N",out _)||(e.JobId!=null&&!Guid.TryParseExact(e.JobId,"N",out _))){File.Delete(path);continue;}pending.Add((path,e));}catch(FileNotFoundException){}catch(JsonException){File.Delete(path);}catch(InvalidDataException){File.Delete(path);}
        }if(pending.Count==0)return;using var response=await send(new(pending.Select(x=>x.Event).ToArray()));if(response.IsSuccessStatusCode)foreach(var item in pending)File.Delete(item.Path);
        }catch{/* retry on next scheduled flush; server deduplicates IDs */}
    }
}
