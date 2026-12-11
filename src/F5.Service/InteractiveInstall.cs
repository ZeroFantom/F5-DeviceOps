using F5.Shared;
static class InteractiveInstall {
    static string Queue=>Path.Combine(Operations.Root,"automation");
    internal static bool HasPending(string id)=>File.Exists(Path.Combine(Queue,id+".claimed.json"))||File.Exists(Path.Combine(Queue,id+".request.json"));
    internal static void RequireReady(){
        Directory.CreateDirectory(Queue);
        if(File.Exists(Path.Combine(Queue,"studio.claim"))||Directory.EnumerateFiles(Queue,"*.claimed.json").Any()||Directory.EnumerateFiles(Queue,"*.request.json").Any())throw new InvalidOperationException("Предыдущая интерактивная установка не подтверждена. Проверьте Worker и журнал вручную.");
        var ready=Path.Combine(Queue,"ready.json");
        if(!File.Exists(ready)||DateTime.UtcNow-File.GetLastWriteTimeUtc(ready)>TimeSpan.FromSeconds(15))throw new InvalidOperationException("FlaUI Worker не готов. Запустите FlaUI Worker из Setup Center в интерактивном сеансе администратора.");
    }
    internal static bool IsReady(){try{RequireReady();return true;}catch{return false;}}
    internal static async Task<string> Run(string kind,string id,string sha,Action<string> progress,string? profileSha256=null,string? beforeVersion=null){
        RequireReady();
        var request=Path.Combine(Queue,id+".request.json");var claim=Path.Combine(Queue,id+".claimed.json");var reply=Path.Combine(Queue,id+".reply.json");var status=Path.Combine(Queue,id+".progress.json");
        var deadline=DateTimeOffset.UtcNow.AddMinutes(2);
        InstallerProtocol.Write(request,new InstallerRequest(id,kind,sha,deadline,profileSha256,beforeVersion));
        progress("Ожидание FlaUI Worker в сеансе администратора");
        var finish=DateTimeOffset.UtcNow.AddMinutes(45);
        while(DateTimeOffset.UtcNow<finish){
            if(File.Exists(reply)){
                var r=InstallerProtocol.Read<InstallerReply>(reply);
                // Worker writes reply before releasing its claim. Wait for release.
                if(!r.Finished)throw new IOException(r.Detail);
                if(!File.Exists(claim)){File.Delete(reply);if(File.Exists(status))File.Delete(status);return r.Detail;}
            }
            if(DateTimeOffset.UtcNow>deadline&&File.Exists(request)){
                // Atomic withdrawal races safely with worker's atomic claim.
                try{File.Move(request,request+".expired");throw new TimeoutException("Worker не принял задание за 2 минуты");}catch(FileNotFoundException){}catch(IOException) when(!File.Exists(request)){}
            }
            if(File.Exists(status)){try{var text=InstallerProtocol.Read<string>(status);progress(text.Length>450?text[..450]:text);}catch(IOException){} }
            await Task.Delay(1000);
        }
        throw new TimeoutException("Тайм-аут графической установки. Пакет сохранён. Не запускайте повторно до ручной проверки.");
    }
}
