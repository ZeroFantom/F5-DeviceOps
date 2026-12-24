using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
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
    const string GHubMarker="ghub-client-ready.json",NvidiaMarker="nv-client-ready.json";
    static bool NativeWorker(string dir,DateTimeOffset now,string capability=GHubMarker){
        // The same worker cycle must have advertised both readiness and native support.
        // Old Workers reject a native request after claiming it, blocking the whole queue.
        try{
            var marker=Path.Combine(dir,capability);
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
            LocalAgentBridge.NvidiaClientSelfTest(dir);
            JobCancellation.SelfTest().GetAwaiter().GetResult();
            CentralClient.DownloadSelfTest(dir).GetAwaiter().GetResult();
            CancellationSelfTest(dir).GetAwaiter().GetResult();
            var request=Path.Combine(dir,"nvidia.json");
            var driver=new InstallerRequest(Guid.NewGuid().ToString("N"),CommandId.UpdateNvidiaDriver,InstallerProtocol.GameReady62147,now.AddMinutes(2));
            InstallerProtocol.Write(request,driver);
            if(File.ReadAllText(request).Contains(nameof(InstallerRequest.ConfirmNvidiaBundle))||
                File.ReadAllText(request).Contains(nameof(InstallerRequest.ConfirmNvidiaAppTerms))||
                InstallerProtocol.Read<InstallerRequest>(request) is not {ConfirmNvidiaBundle:false,ConfirmNvidiaAppTerms:false})
                throw new Exception("Legacy installer request unexpectedly confirmed a bundle");
            NvidiaAppTermsSelfTest(request,driver);
            var bundle=driver with{ConfirmNvidiaBundle=true};
            InstallerProtocol.Write(request,bundle);
            if(InstallerProtocol.Read<InstallerRequest>(request)!=bundle||!InstallerProtocol.Valid(bundle)||
                InstallerProtocol.Valid(bundle with{Kind=CommandId.UpdateNvidiaApp})||InstallerProtocol.Valid(bundle with{Kind=CommandId.UpdateGhub}))
                throw new Exception("NVIDIA confirmation not scoped to the driver request");
            var client=bundle with{NvidiaTarget="621.04",Sha256=new string('C',64)};
            if(File.ReadAllText(request).Contains(nameof(InstallerRequest.NvidiaTarget))||InstallerProtocol.NvidiaClient(bundle))
                throw new Exception("Package and native NVIDIA request confused");
            InstallerProtocol.Write(request,client);
            if(InstallerProtocol.Read<InstallerRequest>(request)!=client||!InstallerProtocol.NvidiaClient(client)||!InstallerProtocol.Valid(client)||
                InstallerProtocol.Valid(client with{ConfirmNvidiaBundle=false})||InstallerProtocol.Valid(client with{ProfileSha256=client.Sha256})||
                InstallerProtocol.Valid(client with{BeforeVersion="11.0.9.603"})||InstallerProtocol.Valid(client with{Sha256="bad"})||
                InstallerProtocol.Valid(client with{Kind=CommandId.UpdateNvidiaApp})||InstallerProtocol.Valid(client with{Kind=CommandId.UpdateSteam,ConfirmNvidiaBundle=false})||
                InstallerProtocol.Valid(client with{Kind=CommandId.UpdateGhub,BeforeVersion="2026.8.1.0",ConfirmNvidiaBundle=false})||
                new[]{"","621.4","621.047","621.47\n","621-47","621.４７","62x.47"," 21.47"}.Any(v=>InstallerProtocol.Valid(client with{NvidiaTarget=v})))
                throw new Exception("Native NVIDIA request validation");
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
            var nv=Path.Combine(dir,NvidiaMarker);
            if(NativeWorker(dir,now,NvidiaMarker))throw new Exception("G HUB marker granted native NVIDIA support");
            InstallerProtocol.Write(nv,now.AddSeconds(-1));
            if(NativeWorker(dir,now,NvidiaMarker))throw new Exception("Previous NVIDIA worker accepted");
            InstallerProtocol.Write(nv,now);
            if(!NativeWorker(dir,now,NvidiaMarker)||NativeWorker(dir,now.AddSeconds(16),NvidiaMarker))
                throw new Exception("NVIDIA worker readiness lifetime");
            foreach(var (name,state) in new[]{("studio.claim","studio"),("a.claimed.json","claimed"),("a.request.json","pending")}){
                var path=Path.Combine(dir,name);File.WriteAllText(path,"");Check(state);File.Delete(path);Check("ready");
            }
        }finally{Directory.Delete(dir,true);}
        Console.WriteLine("PASS: FlaUI worker marker, freshness and queue ownership");
    }
    internal static void NvidiaAppTermsSelfTest(string path,InstallerRequest driver){
        var app=driver with{Kind=CommandId.UpdateNvidiaApp,Sha256=new string('A',64),ConfirmNvidiaAppTerms=true};
        InstallerProtocol.Write(path,app);
        using var stream=File.OpenRead(path);
        if(!InstallerProtocol.Valid(app)||InstallerProtocol.Read<InstallerRequest>(path)!=app||
            System.Text.Json.JsonSerializer.Deserialize<InstallerRequest>(stream)!=app||
            app==app with{ConfirmNvidiaAppTerms=false}||!InstallerProtocol.Valid(app with{ConfirmNvidiaAppTerms=false}))
            throw new InvalidOperationException("NVIDIA App request flag lost in claim");
        foreach(var invalid in new[]{app with{Kind=CommandId.UpdateNvidiaDriver},app with{Kind=CommandId.UpdateGhub},app with{Kind=CommandId.UpdateSteam},
            app with{ConfirmNvidiaBundle=true},app with{BeforeVersion="1.0.0.0"},app with{NvidiaTarget="621.47"},
            app with{ProfileSha256=app.Sha256},app with{Sha256="bad"}})
            if(InstallerProtocol.Valid(invalid))throw new InvalidOperationException("Invalid NVIDIA App request accepted");
        Console.WriteLine("PASS: separate NVIDIA App terms, installer claim and cancellation identity");
    }
    internal static async Task<string> Run(string kind,string id,string sha,Action<string> progress,string? profileSha256=null,string? beforeVersion=null,CancellationToken cancel=default,bool confirmNvidiaBundle=false,string? nvidiaTarget=null,bool confirmNvidiaAppTerms=false){
        cancel.ThrowIfCancellationRequested();
        RequireReady();
        if(File.Exists(Path.Combine(Queue,id+".demand.json"))&&!WorkerLaunch.Available)
            throw new InvalidOperationException("Agent больше не подтверждает доступ к рабочему столу. Установщик не запущен.");
        var deadline=DateTimeOffset.UtcNow.AddMinutes(2);
        var message=new InstallerRequest(id,kind,sha,deadline,profileSha256,beforeVersion,confirmNvidiaBundle,nvidiaTarget,confirmNvidiaAppTerms);
        if(!InstallerProtocol.Valid(message))throw new InvalidDataException("Проверьте тип пакета и SHA-256 перед установкой.");
        var capability=InstallerProtocol.NvidiaClient(message)?NvidiaMarker:InstallerProtocol.GHubClient(message)?GHubMarker:null;
        if(capability!=null&&!NativeWorker(Queue,DateTimeOffset.UtcNow,capability)){
            // Markers are replaced independently. Allow the worker to finish its next pass.
            await Task.Delay(750,cancel);
            RequireReady();
            if(!NativeWorker(Queue,DateTimeOffset.UtcNow,capability))
                throw new IOException($"FlaUI не подтвердил поддержку обновления внутри {(capability==NvidiaMarker?"NVIDIA App":"G HUB")}. Обновите Agent и Service на станции.");
        }
        return await Exchange(Queue,message,progress,cancel);
    }

    // Only the winner of the rename may declare that the request never reached FlaUI.
    static bool Withdraw(string request,string suffix){
        try{File.Move(request,request+suffix);return true;}
        // The worker may have won, or an antivirus scanner may briefly hold the file.
        // Leave ownership unresolved and retry rather than releasing the operation gate.
        catch(IOException){return false;}
        catch(UnauthorizedAccessException){return false;}
    }

    static async Task<string> Exchange(string queue,InstallerRequest message,Action<string> progress,CancellationToken cancel){
        var prefix=Path.Combine(queue,message.Id);
        var request=prefix+".request.json";var claim=prefix+".claimed.json";var reply=prefix+".reply.json";
        var status=prefix+".progress.json";var marker=prefix+".cancel.json";
        if(File.Exists(reply)||File.Exists(status)||File.Exists(request+".expired")||File.Exists(marker)||
           File.Exists(request)||File.Exists(claim)||File.Exists(request+".withdrawn")||File.Exists(prefix+".execution.json"))
            throw new InvalidOperationException("Найден ответ или след предыдущей установки с тем же номером. Требуется проверка.");
        cancel.ThrowIfCancellationRequested();
        InstallerProtocol.Write(request,message);
        progress("Ожидание FlaUI Worker в сеансе администратора");
        var finish=DateTimeOffset.UtcNow.AddMinutes(45);
        bool sent=false;
        while(DateTimeOffset.UtcNow<finish){
            if(cancel.IsCancellationRequested&&!File.Exists(reply)){
                if(File.Exists(request)&&Withdraw(request,".withdrawn")){
                    File.Delete(request+".withdrawn");
                    if(sent)File.Delete(marker);
                    throw new OperationCanceledException(cancel);
                }
                // The worker may have won. Never delete its claim, abandon the package, or kill its process.
                if(!sent&&(File.Exists(claim)||File.Exists(request))&&!File.Exists(reply)){
                    try{
                        InstallerProtocol.Write(marker,message);
                        sent=true;
                        progress("Отмена передана FlaUI. Ждём подтверждения на ПК.");
                    }catch(Exception e) when(e is IOException or UnauthorizedAccessException){
                        progress("FlaUI пока не принял отмену. Ожидаем ответ.");
                    }
                }
            }
            if(File.Exists(reply)){
                var r=InstallerProtocol.Read<InstallerReply>(reply);
                // Only an explicit pre-launch acknowledgement with a released claim is safe.
                // A failed/manual-review reply keeps its claim and package for inspection.
                bool stopped=sent&&!r.Finished&&r.Detail=="cancelled-before-start"&&!File.Exists(prefix+".execution.json");
                if(!r.Finished&&!stopped)throw new IOException(r.Detail=="cancelled-before-start"
                    ?"FlaUI не подтвердил отмену до запуска. Проверьте состояние на ПК.":r.Detail);
                if(!File.Exists(claim)){
                    File.Delete(reply);
                    File.Delete(status);
                    if(sent)File.Delete(marker);
                    if(stopped)throw new OperationCanceledException(cancel);
                    return r.Detail;
                }
            }
            if(!cancel.IsCancellationRequested&&DateTimeOffset.UtcNow>message.Expires&&File.Exists(request)&&Withdraw(request,".expired"))
                throw new TimeoutException("Worker не принял задание за 2 минуты");
            if(File.Exists(status)&&!sent){try{var text=InstallerProtocol.Read<string>(status);progress(text.Length>450?text[..450]:text);}catch(IOException){} }
            // Once published, cancellation must go through the protocol above, including the
            // claim race. Wake promptly but never unwind directly from a cancelled delay.
            try{await Task.Delay(750,cancel.IsCancellationRequested?CancellationToken.None:cancel);}
            catch(OperationCanceledException) when(cancel.IsCancellationRequested){}
        }
        throw new TimeoutException("Тайм-аут графической установки. Пакет сохранён. Не запускайте повторно до ручной проверки.");
    }

    static async Task CancellationSelfTest(string dir){
        var queue=Directory.CreateDirectory(Path.Combine(dir,"cancel-tests")).FullName;
        foreach(var mode in new[]{"before","pending","claimed","completed","review","unexpected","started"}){
            using var cancel=new CancellationTokenSource();
            var message=new InstallerRequest(Guid.NewGuid().ToString("N"),CommandId.UpdateGhub,new string('A',64),DateTimeOffset.UtcNow.AddMinutes(2));
            var prefix=Path.Combine(queue,message.Id);
            var request=prefix+".request.json";var claim=prefix+".claimed.json";var reply=prefix+".reply.json";
            var marker=prefix+".cancel.json";
            if(mode=="before")cancel.Cancel();
            var task=Exchange(queue,message,_=>{
                if(!File.Exists(request))return;
                if(mode!="pending")File.Move(request,claim);
                if(mode!="unexpected")cancel.Cancel();
            },cancel.Token);
            if(mode is "claimed" or "completed" or "review" or "unexpected" or "started"){
                if(mode=="started")File.WriteAllText(prefix+".execution.json","{}");
                if(task.IsCompleted||!File.Exists(claim)||mode!="unexpected"&&InstallerProtocol.Read<InstallerRequest>(marker)!=message)
                    throw new Exception("FlaUI claim or marker lost");
                var response=mode switch{
                    "completed"=>new InstallerReply(true,"ok"),
                    "review"=>new InstallerReply(false,"inspect"),
                    _=>new InstallerReply(false,"cancelled-before-start")
                };
                InstallerProtocol.Write(reply,response);
                if(mode=="claimed"){
                    await Task.Delay(850);
                    if(task.IsCompleted||!File.Exists(claim))throw new Exception("Cancellation accepted before claim release");
                }
                if(mode!="review")File.Delete(claim);
            }
            try{
                var result=await task.WaitAsync(TimeSpan.FromSeconds(5));
                if(mode!="completed"||result!="ok")throw new Exception("FlaUI result changed by cancellation");
            }catch(OperationCanceledException e) when(e.CancellationToken==cancel.Token&&cancel.IsCancellationRequested&&mode is "before" or "pending" or "claimed"){}
            catch(IOException e) when(mode=="review"&&e.Message=="inspect"||
                mode is "unexpected" or "started"&&e.Message.Contains("не подтвердил отмену")){}
            if(File.Exists(request)||File.Exists(claim)!=(mode=="review")||File.Exists(marker)!=(mode is "review" or "started"))
                throw new Exception("FlaUI cancellation queue ownership");
        }
        Console.WriteLine("PASS: Service cancellation IDs, download, atomic withdrawal, pre-start, completed and manual-review claims");
    }
}
