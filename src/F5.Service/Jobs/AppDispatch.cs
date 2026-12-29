using F5.Shared;
using F5.Network;

// The installed Agent acknowledges one delivered job on its own authenticated heartbeat.
// Never start interactive applications from session zero or forward a launcher login to F5.
internal static partial class AppDispatch {
    // State is private to a single delivered GTA 6 job. A late heartbeat cannot
    // rewind a stage, invent a cache hit after preparation or reset counters.
    sealed class GameUpdates(bool enhanced=false) {
        GameStage? stage;
        int seconds;
        long? read,written;
        long lastAt;
        internal string? Accept(GameProgressReport report,long now){
            if(!report.Valid())return null;
            var value=report.Value;
            if(stage==GameStage.Launching||stage==GameStage.Cached&&value.Stage!=GameStage.Launching||
               stage==GameStage.Preparing&&(value.Stage is GameStage.Checking or GameStage.Cached||report.Cached))return null;
            if(value.Stage==stage&&(value.Stage!=GameStage.Preparing||now-lastAt<3000||
                value.Seconds<=seconds||value.ReadBytes<read||value.WrittenBytes<written))return null;
            bool reused=report.Cached||stage==GameStage.Cached;
            stage=value.Stage;
            lastAt=now;
            seconds=value.Seconds;
            read=value.ReadBytes??read;
            written=value.WrittenBytes??written;
            return value.Format(enhanced)+(reused?" · кэш шейдеров уже подготовлен":"");
        }
    }
    sealed class Request(string id,CancellationToken cancel,bool openOnly,Action<string>? gameProgress,bool enhanced,string? check){
        internal bool CanUseShell=>openOnly;
        internal readonly TaskCompletionSource<string> Completion=new(TaskCreationOptions.RunContinuationsAsynchronously);
        readonly GameUpdates? updates=gameProgress==null?null:new(enhanced);
        bool delivered,closed;
        (uint Pid,long Started) owner;
        internal void Close(){lock(this)closed=true;}

        // Serialize the first handoff and a withdrawal. After delivery only the authenticated
        // Agent can tell whether it opened an application before seeing the cancellation.
        internal void Withdraw(){
            lock(this)if(!delivered)Completion.TrySetCanceled(cancel);
        }
        internal string? Offer(AppReceipt? receipt,bool supported,GameProgressReport? report,(uint Pid,long Started) agent){
            lock(this){
                // Only the Agent instance that received this job may see it again or acknowledge it.
                if(closed||Completion.Task.IsCompleted||delivered&&agent!=owner)return null;
                if(!delivered&&cancel.IsCancellationRequested){Completion.TrySetCanceled(cancel);return null;}
                if(delivered&&receipt?.Id==id){
                    if(receipt.Code=="cancelled-before-start"&&cancel.IsCancellationRequested){
                        Completion.TrySetCanceled(cancel);
                        return null;
                    }
                    if(updates!=null&&receipt.Code=="declined"&&DesktopApps.GameInterruption(receipt.GameIssue)!=null){
                        Completion.TrySetResult("session-"+receipt.GameIssue);
                        return null;
                    }
                    if(check==RobloxLaunch.Command){
                        if(RobloxLaunch.Result(check,receipt.Code)!=null||receipt.Code is "declined" or "failed")
                            Completion.TrySetResult(receipt.Code);
                        return null;
                    }
                    if(LangameLaunch.Explain(check,receipt.Code)!=null||StationAppChecks.Explain(check,receipt.Code)!=null||DesktopApps.Explain(receipt.Code)!=null||
                       TLauncherMaintenance.Receipt(check,receipt.Code)!=null){
                        Completion.TrySetResult(receipt.Code);
                        return null;
                    }
                }
                if(delivered&&receipt==null&&!cancel.IsCancellationRequested&&report!=null&&report.Id==id&&
                   updates?.Accept(report,Environment.TickCount64) is {} text)gameProgress!(text);
                // A delivered job can finish just as the desktop becomes busy.
                if(!supported)return null;
                owner=agent;
                delivered=true;
                return id;
            }
        }
    }
    static Request? pending;
    sealed record DesktopState(string Status,long At);
    static DesktopState? observed;
    internal static string Status=>Volatile.Read(ref observed) is {} s&&Environment.TickCount64-s.At<35_000?s.Status:"stale";
    internal static bool Ready=>WorkerLaunch.Available&&Status=="ready";
    internal static bool CanOpen=>Status is "ready" or "shell";

    internal static string? Observe(bool supported,AppReceipt? receipt,string? status=null,GameProgressReport? report=null,(uint Pid,long Started) agent=default){
        var state=supported?"ready":DesktopApps.KnownStatus(status) is {} key&&key!="ready"?key:"unavailable";
        Volatile.Write(ref observed,new(state,Environment.TickCount64));
        var request=Volatile.Read(ref pending);
        return request?.Offer(receipt,supported||state=="shell"&&request.CanUseShell,report,agent);
    }

    static async Task<string> RequestOpen(string id,TimeSpan timeout,CancellationToken cancel=default,bool openOnly=false,Action<string>? gameProgress=null,bool enhanced=false,string? check=null){
        cancel.ThrowIfCancellationRequested();
        var request=new Request(id,cancel,openOnly,gameProgress,enhanced,check);
        if(Interlocked.CompareExchange(ref pending,request,null)!=null)throw new InvalidOperationException("Уже выполняется запуск.");
        using var stop=cancel.Register(request.Withdraw);
        try{return await request.Completion.Task.WaitAsync(timeout);}
        catch(TimeoutException){throw new TimeoutException("Нет ответа Agent. Проверьте состояние окна на ПК перед повтором.");}
        finally{request.Close();Interlocked.CompareExchange(ref pending,null,request);}
    }

    static bool Confirmed(InstalledComponent before,InstalledComponent after)=>
        before.Key==after.Key&&LauncherLocation.Candidate(before)&&LauncherLocation.Candidate(after)&&
        before.InstallDrive==after.InstallDrive&&string.Equals(before.InstallPath,after.InstallPath,StringComparison.OrdinalIgnoreCase)&&
        LauncherWorkflow.Increased(before.Key,before.Version!,after.Version!);

    static async Task GameProgressSelfTest(){
        var id=Guid.NewGuid().ToString("N");
        var other=Guid.NewGuid().ToString("N");
        var warm=new GameProgressReport(id,new(GameStage.Preparing,133,15_200_000_000,2000));
        var next=warm with{Value=warm.Value with{Seconds=136,ReadBytes=16_000_000_000}};
        var launching=new GameProgressReport(id,new(GameStage.Launching));
        var cached=new GameProgressReport(id,new(GameStage.Cached));
        var updates=new GameUpdates();
        if(updates.Accept(new(id,new(GameStage.Checking)),0)!="VODKA · Проверка файлов"||
           updates.Accept(warm,1)!="VODKA · Подготовка шейдеров · 02:13 · прочитано 15,2 ГБ"||
           updates.Accept(next,3000)!=null||updates.Accept(next,3001)==null||updates.Accept(next,6100)!=null||
           updates.Accept(warm,6100)!=null||updates.Accept(next with{Value=new(GameStage.Preparing,140,0)},6100)!=null||
           updates.Accept(next with{Value=new(GameStage.Preparing,140,null,0)},6100)!=null||
           updates.Accept(cached,6200)!=null||updates.Accept(launching with{Cached=true},6300)!=null||
           updates.Accept(launching,6400)!="VODKA · Запуск GTA 6"||updates.Accept(warm,12000)!=null)
            throw new Exception("Warm-up throttle or stage order");
        if(new GameUpdates(true).Accept(launching,0)!="VODKA · GTA 6 · Расширенный запуск")throw new Exception("Enhanced launch progress");
        var hit=new GameUpdates();
        var skipped=new GameUpdates();
        if(hit.Accept(cached,0)==null||hit.Accept(warm,1)!=null||
           hit.Accept(launching,2)!="VODKA · Запуск GTA 6 · кэш шейдеров уже подготовлен"||
           skipped.Accept(launching with{Cached=true},0)!="VODKA · Запуск GTA 6 · кэш шейдеров уже подготовлен")
            throw new Exception("Warm cache reporting");
        List<string> messages=[];
        using var stop=new CancellationTokenSource();
        var bound=RequestOpen(other,TimeSpan.FromSeconds(3),gameProgress:messages.Add);
        if(Observe(true,null,agent:(7,10))!=other||Observe(true,null,agent:(8,10))!=null||
            Observe(true,new(other,"game-first"),agent:(7,11))!=null||bound.IsCompleted||
            Observe(true,null,agent:(7,10))!=other||Observe(true,new(other,"declined"),agent:(7,10))!=null||
            await bound!="declined")throw new Exception("Application job must stay with one Agent instance");
        var pendingGame=RequestOpen(id,TimeSpan.FromSeconds(3),stop.Token,gameProgress:messages.Add);
        if(Observe(true,null,report:warm)!=id||Observe(true,null,report:warm with{Id=other})!=id||
           Observe(true,null,report:warm with{Value=new(GameStage.Preparing,-1)})!=id||messages.Count!=0||
           Observe(true,null,report:warm)!=id||messages.Count!=1||pendingGame.IsCompleted)
            throw new Exception("Undelivered, invalid or foreign warm-up progress");
        stop.Cancel();
        if(Observe(true,null,report:launching)!=id||messages.Count!=1||
           Observe(false,new(id,"declined"))!=null||await pendingGame!="declined"||
           Observe(true,null,report:launching)!=null||messages.Count!=1)
            throw new Exception("Cancelled or completed warm-up progress");
        foreach(var issue in new[]{"desktop","session","job","occupied","ui-timeout","game-window","game-process","exit-unknown",
            "slots-restoring","slots-decision","slots-sending","slots-review","game-first","arbitrary"}){
            var nextId=Guid.NewGuid().ToString("N");
            var check=RequestOpen(nextId,TimeSpan.FromSeconds(3),gameProgress:messages.Add);
            bool valid=issue is not ("game-first" or "arbitrary");
            if(Observe(true,null)!=nextId||Observe(false,new(nextId,"declined",issue))!=null)
                throw new Exception("Game session receipt");
            var code=await check;
            if((DesktopApps.GameInterruption(issue)!=null)!=valid||code!=(valid?"session-"+issue:"declined")||
               ReceiptText(DesktopApps.Gta6,code)!=(DesktopApps.GameInterruption(issue)??DesktopApps.Explain("declined")))
                throw new Exception("Game session diagnostics");
        }
    }

    // "opened" covers both Process.Start and a handoff to Explorer. Neither can
    // confirm that the launcher loaded its profile or even reached its main view.
    static string? ReceiptText(string kind,string code){
        if(ManagedApplications.Open(kind)=="nvidia-app")return code switch{
            "missing"=>"NVIDIA App · агент не нашёл клиент в стандартной папке. Проверьте установку и обновите опись.",
            "failed"=>"NVIDIA App · агент не подтвердил одно доступное окно. Проверьте подпись, права клиента и сеанс Windows. Окно могло открыться.",
            "opened"=>"NVIDIA App · агент подтвердил видимое окно подписанного клиента. Версия драйвера не проверялась.",
            _=>DesktopApps.Explain(code)
        };
        if(kind=="app-refresh-tlauncher"&&code=="manual")
            return "TLauncher · адрес инструкции издателя передан браузеру. Обновите клиент вручную на ПК. Версия не проверена.";
        if(kind=="app-refresh-tlauncher"&&code=="missing")
            return "TLauncher · агент не подтвердил установку. Для ручной настройки выберите «Сайт издателя». Версия не проверена.";
        if(DesktopApps.IsGta(kind)&&code.StartsWith("session-",StringComparison.Ordinal))
            return DesktopApps.GameInterruption(code["session-".Length..])??DesktopApps.Explain("declined");
        if(code=="opened"&&DesktopApps.LocalGame(kind))
            return (kind==DesktopApps.Vodka?"VODKA":kind==DesktopApps.Gta6Plus?"GTA 6 · Расширенный запуск":"GTA 6 через VODKA")+" · Комплект проверен по SHA-256. Процесс работает. Загрузка главного меню не проверена.";
        if(code!="opened"||!kind.StartsWith("app-open-",StringComparison.Ordinal)||DesktopApps.Product(kind) is not {} product)
            return DesktopApps.Explain(code);
        var hint=product.Key=="tlauncher"?" При ошибке доступа проверьте права пользователя на папку .tlauncher\\starter.":"";
        return $"{product.Name} · подпись проверена, запрос запуска передан Windows. Готовность программы не проверена.{hint}";
    }

    static bool ConfirmedLaunch(string kind,string code)=>code switch{
        "plus-first" or "plus-repeat"=>kind==DesktopApps.Gta6Plus,
        "game-first" or "game-repeat"=>kind==DesktopApps.Gta6,
        "game-no-record"=>DesktopApps.IsGta(kind),
        _=>false
    };

    internal static async Task<string> Run(Job job,Action<string> progress,Func<Task<string>> refresh,CancellationToken cancel,Func<bool> zapretAllowed,AltPlan plan){
        cancel.ThrowIfCancellationRequested();
        bool Available()=>job.Kind==DesktopApps.Stop||(DesktopApps.OpenOnly(job.Kind)?CanOpen:Ready);
        if(!DesktopApps.Allowed(job)||!Available())throw new InvalidOperationException("Нет подтверждённого запроса или интерактивного Agent.");
        if(job.Kind==RobloxLaunch.Command){
            progress("Roblox · проверка клиента и версии. При необходимости запустится установщик издателя.");
            var receipt=await RequestOpen(job.Id,TimeSpan.FromMinutes(4),cancel,check:job.Kind);
            var outcome=RobloxLaunch.Result(job.Kind,receipt);
            if(outcome is { Success:true } confirmed)return confirmed.Text;
            var fallback=receipt=="declined"?RobloxLaunch.Session:RobloxLaunch.Unconfirmed;
            throw new InvalidOperationException(outcome?.Text??RobloxLaunch.Result(job.Kind,fallback)!.Value.Text);
        }
        if(job.Kind==LangameLaunch.Command){
            progress("LANGAME · проверка активного окна и точного совпадения Counter-Strike 2.");
            var receipt=await RequestOpen(job.Id,TimeSpan.FromSeconds(100),cancel,check:job.Kind);
            var report=LangameLaunch.Explain(job.Kind,receipt);
            if(receipt==LangameLaunch.Window)return report!;
            throw new InvalidOperationException(report??LangameLaunch.Explain(job.Kind,"langame-unconfirmed"));
        }
        if(StationAppChecks.Includes(job.Kind)){
            cancel.ThrowIfCancellationRequested();
            progress("Проверка состояния без запуска приложений");
            if(job.Kind==DeviceOpsDefaults.Commands.AppCheckProfile)return NetworkStop.ProfileReport();
            if(job.Kind==DeviceOpsDefaults.Commands.AppCheckInstallation)return ClientProcesses.InstallationStatus();
            var observed=await RequestOpen(job.Id,TimeSpan.FromSeconds(45),cancel,check:job.Kind);
            if(StationAppChecks.Explain(job.Kind,observed) is {} report)
                return job.Kind==DeviceOpsDefaults.Commands.AppCheckTlauncher?TLauncherDiagnostic(report):report;
            throw new InvalidOperationException("Состояние не подтверждено. Проверьте сеанс Windows.");
        }
        if(job.Kind==DesktopApps.Stop)return MediaNetwork.Stop();
        string network="";
        if(DesktopApps.Media(job.Kind)){
            using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(5));
            network=await MediaNetwork.Prepare(job.Kind,progress,Available,timeout.Token,zapretAllowed,cancel,plan)+" ";
        }
        if(!Available())throw new InvalidOperationException("Сеанс обслуживания прерван.");
        var upgrade=DesktopApps.Upgrade(job.Kind);
        var product=DesktopApps.Product(job.Kind);
        if(job.Kind is DeviceOpsDefaults.Commands.AppTlauncherAutoOn or DeviceOpsDefaults.Commands.AppTlauncherAutoOff)
            return SetTLauncherPolicy(job.Kind==DeviceOpsDefaults.Commands.AppTlauncherAutoOn);
        var launcherExe=job.Kind is TLauncherMaintenance.Update or DeviceOpsDefaults.Commands.AppRepairTlauncher;
        var before=upgrade&&!launcherExe?LauncherInventory.Collect().Single(x=>x.Key==product!.Key):null;
        var game=DesktopApps.IsGta(job.Kind);
        progress(network+(game?"VODKA · Ожидание проверки файлов":
            launcherExe?"TLauncher · проверка пускателя, подписи издателя и доступа к starter.":
            upgrade?"Проверка обновления. Если нужен вход, выполните его в официальном окне на ПК.":"Ожидание запуска в сеансе Windows."));
        var code=await RequestOpen(job.Id,TimeSpan.FromMinutes(game?72:upgrade?16:2),cancel,DesktopApps.OpenOnly(job.Kind),game?progress:null,job.Kind==DesktopApps.Gta6Plus,check:job.Kind);
        if(TLauncherMaintenance.Receipt(job.Kind,code) is {} result){
            if(launcherExe)try{await refresh();}catch{network+="Не удалось отправить обновлённую опись. ";}
            return network+result;
        }
        if(launcherExe){
            // A publisher URL is never proof of a client update, including receipts from older agents.
            if(code is "updated" or "opened" or "site" or "youtube" or "browser")code="unverified";
        }else if(upgrade){
            progress("Повторная инвентаризация лаунчеров");
            var after=LauncherInventory.Collect().Single(x=>x.Key==product!.Key);
            try{await refresh();}catch{network+="Не удалось отправить обновлённую опись. ";}
            // The session Agent verifies Authenticode. Independently confirm the
            // installed build in Service. Opening a client or a site is not an update.
            if(code=="updated"&&Confirmed(before!,after))
                return network+$"{product!.Name} · {before!.Version} → {after.Version}. Версия и издатель подтверждены.";
            if(code is "updated" or "opened" or "site" or "youtube" or "browser")code="unverified";
        }
        var summary=network+ReceiptText(job.Kind,code);
        if(ConfirmedLaunch(job.Kind,code))return summary;
        if(code is "opened" or "site" or "youtube" or "browser" or "updated")return summary;
        throw new InvalidOperationException(summary);
    }

    internal static async Task SelfTest(){
        TLauncherDiagnosticSelfTest();
        await RobloxSelfTest();
        if(LangameLaunch.Explain(LangameLaunch.Command,"opened")!=null||
            LangameLaunch.Explain("app-open-steam",LangameLaunch.Window)!=null||
            LangameLaunch.Explain(LangameLaunch.Command,LangameLaunch.Window)==null||
            DesktopApps.Valid("app-langame-apex")||DesktopApps.OpenOnly(LangameLaunch.Command))
            throw new InvalidOperationException("LANGAME receipt scope");
        await GameProgressSelfTest();
        const string nvidia=DeviceOpsDefaults.Commands.AppOpenNvidiaApp;
        if(ReceiptText(nvidia,"failed")?.Contains("окно")!=true||ReceiptText(nvidia,"missing")?.Contains("папке")!=true||
            ReceiptText(nvidia,"opened")?.Contains("видимое окно")!=true)
            throw new Exception("NVIDIA App result classification");
        foreach(var code in new[]{"plus-first","plus-repeat","game-account","game-setup"}){
            if(ReceiptText(DesktopApps.Gta6Plus,code)==null||ConfirmedLaunch(DesktopApps.Gta6,code)||
               ConfirmedLaunch(DesktopApps.Gta6Plus,code)!=code.StartsWith("plus-",StringComparison.Ordinal))
                throw new Exception("Enhanced launch receipt scope");
        }
        if(ReceiptText("app-refresh-tlauncher","manual")?.Contains("Версия не проверена")!=true||
           ReceiptText("app-open-tlauncher","starter-access-denied")?.Contains("отказала")!=true||
           DesktopApps.Explain("starter-missing")==null||DesktopApps.Explain("starter-unconfirmed")==null||
           DesktopApps.Explain("tlauncher-ambiguous")==null)
            throw new Exception("TLauncher manual update and guest access feedback");
        if(ReceiptText("app-open-tlauncher","opened")?.Contains(".tlauncher\\starter")!=true||
           ReceiptText("app-open-steam","opened")?.Contains("Готовность программы не проверена")!=true||
           ReceiptText("app-open-steam","failed")!=DesktopApps.Explain("failed")||
           ReceiptText("app-refresh-riot","manual")!=DesktopApps.Explain("manual"))
            throw new Exception("Launcher handoff evidence");
        var before=new InstalledComponent("steam","installed","1760000000",null,null,"Steam client manifest","C:",@"C:\Steam\steam.exe");
        var newer=before with{Version="1760000001"};
        var onD=before with{InstallDrive="D:",InstallPath=@"D:\Games\Steam\steam.exe"};
        if(!Confirmed(onD,onD with{Version=newer.Version})||
            Confirmed(before with{InstallPath=null},newer with{InstallDrive="D:",InstallPath=null})||
            !Confirmed(before,newer)||Confirmed(newer,before)||Confirmed(before,before)||
            Confirmed(before,newer with{InstallPath=@"C:\Other\steam.exe"})||Confirmed(before,newer with{InstallDrive="ambiguous"}))
            throw new Exception("Launcher receipt verification");
        if(StationAppChecks.Explain(DeviceOpsDefaults.Commands.AppCheckGta6,"gta.game-process.b11111")==null||
            StationAppChecks.Explain(DeviceOpsDefaults.Commands.AppCheckGtaSession,"exit.slots-decision.b")==null||
            StationAppChecks.Explain(DeviceOpsDefaults.Commands.AppCheckGtaSession,"gta.idle.f11111")!=null||
            StationAppChecks.Explain(DeviceOpsDefaults.Commands.AppCheckGta6,"gta.idle.f1109x")!=null||
            StationAppChecks.Explain(DesktopApps.Gta6,"gta.idle.f11111")!=null||
            StationAppChecks.Explain(DeviceOpsDefaults.Commands.AppCheckGta6,"gta.idle.f11111.extra")!=null)
            throw new InvalidOperationException("Station checks must be specific and closed");
        if(DesktopApps.Kinds.Distinct().Count()!=32+TLauncherMaintenance.Kinds.Count()+StationAppChecks.Kinds.Count()+ManagedApplications.OpenKinds.Count()||DesktopApps.Valid("app-open-../steam")||
            !DesktopApps.IsGta(DesktopApps.Gta6)||!DesktopApps.IsGta(DesktopApps.Gta6Plus)||DesktopApps.IsGta(DesktopApps.Vodka)||
            DesktopApps.Valid("app-refresh-gta6-plus")||DesktopApps.Valid("app-site-gta6-plus")||
            DesktopApps.Valid("app-site-gta6")||DesktopApps.Valid("app-refresh-vodka")||
            ReceiptText(DesktopApps.Gta6Plus,"opened")?.Contains("Расширенный запуск")!=true||
            ReceiptText(DesktopApps.Gta6,"opened")?.Contains("VODKA")!=true||
            DesktopApps.Valid("app-open-")||DesktopApps.Kinds.Any(id=>!MaintenanceJobs.Privileged(id)||
            !MaintenanceJobs.Valid(id,null)||MaintenanceJobs.Valid(id,"url")||MaintenanceCommandCatalog.Find(id)?.MaxTargets!=100))
            throw new Exception("Application allowlist");
        var id=Guid.NewGuid().ToString("N");var request=RequestOpen(id,TimeSpan.FromSeconds(3));
        if(Observe(false,null)!=null||Observe(true,new("other","opened"))!=id||Observe(true,new(id,"data"))!=id||
           request.IsCompleted||Observe(false,new(id,"opened"))!=null||await request!="opened"||Observe(true,null)!=null)
            throw new Exception("Application receipt isolation");
        foreach(var mode in new[]{"pending","declined","completed"}){
            using var cancel=new CancellationTokenSource();
            var key=Guid.NewGuid().ToString("N");
            var app=RequestOpen(key,TimeSpan.FromSeconds(3),cancel.Token);
            if(mode!="pending"&&(Observe(true,null)!=key||Observe(true,new(key,"cancelled-before-start"))!=key))
                throw new Exception("Unexpected application withdrawal");
            cancel.Cancel();
            if(mode!="pending"&&(app.IsCompleted||Observe(true,new(key,mode=="completed"?"updated":"cancelled-before-start"))!=null))
                throw new Exception("Application outcome lost");
            try{
                if(await app!="updated"||mode!="completed")throw new Exception("Application cancellation ignored");
            }catch(OperationCanceledException e) when(mode!="completed"&&e.CancellationToken==cancel.Token){}
            if(Observe(true,null)!=null)throw new Exception("Cancelled app request leaked");
        }
        if(DesktopApps.OpenOnly(DesktopApps.Stop)||DesktopApps.OpenOnly("app-open-../x")||DesktopApps.OpenOnly(null))throw new Exception("Shell command boundaries");
        foreach(var kind in DesktopApps.Kinds){
            var installer=kind.StartsWith("app-refresh-",StringComparison.Ordinal);
            if(kind==DesktopApps.Stop)continue;
            if(kind is LangameLaunch.Command or RobloxLaunch.Command||DesktopApps.LocalGame(kind)||StationAppChecks.Includes(kind)){
                if(DesktopApps.OpenOnly(kind)||DesktopApps.Upgrade(kind)||DesktopApps.Network(kind))
                    throw new Exception("Local game requires an ordinary session");
                continue;
            }
            if(DesktopApps.OpenOnly(kind)==installer)throw new Exception("Wrong shell access for "+kind);
            if(installer)continue;
            var open=RequestOpen(id,TimeSpan.FromSeconds(3),openOnly:DesktopApps.OpenOnly(kind));
            if(Observe(false,null,"locked")!=null||CanOpen||Observe(false,null,"shell")!=id||!CanOpen||Ready||
               Observe(false,new(id,"opened"),"shell")!=null||await open!="opened")throw new Exception("Explorer handoff: "+kind);
        }
        var update=RequestOpen(id,TimeSpan.FromSeconds(3));
        if(Observe(false,null,"shell")!=null||Observe(false,null,"ready")!=null||CanOpen||Observe(true,null)!=id||
           Observe(true,new(id,"updated"))!=null||await update!="updated")throw new Exception("Installer cannot use shell-only handoff");
        await MediaNetwork.SelfTest();
        Console.WriteLine("PASS: fixed app commands, installed Agent handoff, scoped media profiles and station-local retry order");
    }
}
