using F5.Shared;
static class InteractiveInstall {
    static string Queue=>Path.Combine(Operations.Root,"automation");
    internal static bool HasPending(string id)=>File.Exists(Path.Combine(Queue,id+".claimed.json"))||File.Exists(Path.Combine(Queue,id+".request.json"));
    // The worker replaces its JSON marker atomically. mtime alone can survive a restore or a clock change.
    internal static bool FreshMarker(string path,DateTimeOffset now,int maxAgeSeconds=15){
        using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
        if(stream.Length is <2 or >128)return false;
        Span<byte> data=stackalloc byte[(int)stream.Length];
        stream.ReadExactly(data);
        var at=System.Text.Json.JsonSerializer.Deserialize<DateTimeOffset>(data);
        return at>=now.AddSeconds(-maxAgeSeconds)&&at<=now.AddSeconds(5);
    }
    static bool NativeWorker(string dir,DateTimeOffset now){
        // The same worker cycle must have advertised both readiness and native support.
        // Old Workers reject a native request after claiming it, blocking the whole queue.
        try{
            var marker=Path.Combine(dir,"ghub-client-ready.json");
            var ready=Path.Combine(dir,"ready.json");
            return FreshMarker(marker,now)&&FreshMarker(ready,now)&&
                InstallerProtocol.Read<DateTimeOffset>(marker)==InstallerProtocol.Read<DateTimeOffset>(ready);
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException){return false;}
    }
    static string Inspect(string queue,DateTimeOffset now){
        try{
            if(File.Exists(Path.Combine(queue,"studio.claim")))return "studio";
            if(Directory.EnumerateFiles(queue,"*.claimed.json").Any())return "claimed";
            if(Directory.EnumerateFiles(queue,"*.request.json").Any())return "pending";
            var ready=Path.Combine(queue,"ready.json");
            var error=Path.Combine(queue,"provider-error.json");
            if(!File.Exists(ready)&&File.Exists(error)&&FreshMarker(error,now,120))return "provider-failed";
            return FreshMarker(ready,now)?"ready":"stale";
        }catch(Exception e) when(e is FileNotFoundException or DirectoryNotFoundException){return "missing";}
        catch(System.Text.Json.JsonException){return "stale";}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.Security.SecurityException){return "unavailable";}
    }
    internal static string State()=>Inspect(Queue,DateTimeOffset.UtcNow);
    internal static void RequireReady(){
        var status=State();
        if(status=="ready")return;
        throw new InvalidOperationException(status switch{
            "studio"=>"FlaUI занят записью сценария. Завершите запись или проверьте её в Setup.",
            "claimed"=>"Установщик ещё работает или требует проверки. Проверьте незавершённую автоматизацию в Setup.",
            "pending"=>"FlaUI ещё не принял предыдущее задание. Проверьте окно Worker.",
            "stale"=>"FlaUI Worker не обновляет состояние. Проверьте время Windows и окно Worker.",
            "provider-failed"=>"FlaUI Worker не смог открыть UI Automation. Проверьте Agent и локальный сеанс Windows.",
            "unavailable"=>"Служба не смогла прочитать состояние FlaUI. Проверьте установку через Setup.",
            _=>"Проверьте доступ к локальному сеансу Windows, установленный Agent и службу F5."
        });
    }
    internal static void SelfTest(){
        VendorUpdates.SelfTest();
        var dir=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
        var now=DateTimeOffset.UtcNow;
        var marker=Path.Combine(dir,"ready.json");
        void Check(string state){if(Inspect(dir,now)!=state)throw new Exception("FlaUI readiness: "+state);}
        Check("missing");
        Directory.CreateDirectory(dir);
        try{
            Check("missing");
            WorkerLaunch.SelfTest(dir).GetAwaiter().GetResult();
            var fault=Path.Combine(dir,"provider-error.json");
            InstallerProtocol.Write(fault,now);Check("provider-failed");
            InstallerProtocol.Write(fault,now.AddSeconds(-121));Check("missing");
            File.WriteAllText(marker,"null");Check("stale");
            File.WriteAllText(marker,new string('x',129));Check("stale");
            InstallerProtocol.Write(marker,now.AddSeconds(-16));Check("stale");
            InstallerProtocol.Write(marker,now.AddSeconds(6));Check("stale");
            InstallerProtocol.Write(marker,now);Check("ready");
            var support=Path.Combine(dir,"ghub-client-ready.json");
            if(NativeWorker(dir,now))throw new Exception("Legacy worker accepted");
            InstallerProtocol.Write(support,now.AddSeconds(-1));
            if(NativeWorker(dir,now))throw new Exception("Previous worker accepted");
            InstallerProtocol.Write(support,now);
            if(!NativeWorker(dir,now))throw new Exception("Native client unavailable");
            foreach(var (name,state) in new[]{("studio.claim","studio"),("a.claimed.json","claimed"),("a.request.json","pending")}){
                var path=Path.Combine(dir,name);File.WriteAllText(path,"");Check(state);File.Delete(path);Check("ready");
            }
        }finally{Directory.Delete(dir,true);}
        Console.WriteLine("PASS: FlaUI worker marker, freshness and queue ownership");
    }
    internal static async Task<string> Run(string kind,string id,string sha,Action<string> progress,string? profileSha256=null,string? beforeVersion=null){
        RequireReady();
        if(File.Exists(Path.Combine(Queue,id+".demand.json"))&&!WorkerLaunch.Available)
            throw new InvalidOperationException("Agent больше не подтверждает доступ к рабочему столу. Установщик не запущен.");
        var request=Path.Combine(Queue,id+".request.json");var claim=Path.Combine(Queue,id+".claimed.json");var reply=Path.Combine(Queue,id+".reply.json");var status=Path.Combine(Queue,id+".progress.json");
        var deadline=DateTimeOffset.UtcNow.AddMinutes(2);
        var message=new InstallerRequest(id,kind,sha,deadline,profileSha256,beforeVersion);
        if(!InstallerProtocol.Valid(message))throw new InvalidDataException("Проверьте тип пакета и SHA-256 перед установкой.");
        if(InstallerProtocol.GHubClient(message)&&!NativeWorker(Queue,DateTimeOffset.UtcNow)){
            // Markers are replaced independently. Allow the worker to finish its next pass.
            await Task.Delay(750);
            RequireReady();
            if(!NativeWorker(Queue,DateTimeOffset.UtcNow))
                throw new IOException("FlaUI не подтвердил поддержку обновления внутри G HUB. Обновите Agent и Service на станции.");
        }
        if(File.Exists(reply)||File.Exists(status)||File.Exists(request+".expired"))
            throw new InvalidOperationException("Найден ответ или след предыдущей установки с тем же номером. Требуется проверка.");
        InstallerProtocol.Write(request,message);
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
