using F5.Shared;
using F5.Network;

// The installed Agent acknowledges one delivered job on its own authenticated heartbeat.
// Never start interactive applications from session zero or forward a launcher login to F5.
internal static class AppDispatch {
    sealed record Request(string Id,TaskCompletionSource<string> Completion);
    static Request? pending;
    static long supportedAt=long.MinValue;
    internal static bool Ready=>WorkerLaunch.Available&&Volatile.Read(ref supportedAt)>Environment.TickCount64-35_000;

    internal static string? Observe(bool supported,AppReceipt? receipt){
        Volatile.Write(ref supportedAt,supported?Environment.TickCount64:long.MinValue);
        var request=Volatile.Read(ref pending);
        if(request==null||!supported)return null;
        if(receipt?.Id==request.Id&&DesktopApps.Explain(receipt.Code)!=null){
            request.Completion.TrySetResult(receipt.Code);
            return null;
        }
        return request.Id;
    }

    static async Task<string> RequestOpen(string id,TimeSpan timeout){
        var request=new Request(id,new(TaskCreationOptions.RunContinuationsAsynchronously));
        if(Interlocked.CompareExchange(ref pending,request,null)!=null)throw new InvalidOperationException("Уже выполняется запуск.");
        try{return await request.Completion.Task.WaitAsync(timeout);}
        catch(TimeoutException){throw new TimeoutException("Нет ответа Agent. Проверьте состояние окна на ПК перед повтором.");}
        finally{Interlocked.CompareExchange(ref pending,null,request);}
    }

    static bool Confirmed(InstalledComponent before,InstalledComponent after)=>
        before.Key==after.Key&&LauncherLocation.Candidate(before)&&LauncherLocation.Candidate(after)&&
        before.InstallDrive==after.InstallDrive&&string.Equals(before.InstallPath,after.InstallPath,StringComparison.OrdinalIgnoreCase)&&
        LauncherWorkflow.Increased(before.Key,before.Version!,after.Version!);

    internal static async Task<string> Run(Job job,Action<string> progress,Func<Task<string>> refresh){
        if(!DesktopApps.Allowed(job)||!Ready)throw new InvalidOperationException("Нет подтверждённого запроса или интерактивного Agent.");
        if(job.Kind==DesktopApps.Stop)return MediaNetwork.Stop();
        string network="";
        if(DesktopApps.Media(job.Kind)){
            using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(5));
            network=await MediaNetwork.Prepare(job.Kind,progress,()=>Ready,timeout.Token)+" ";
        }
        if(!Ready)throw new InvalidOperationException("Сеанс обслуживания прерван.");
        var upgrade=DesktopApps.Upgrade(job.Kind);
        var product=DesktopApps.Product(job.Kind);
        var before=upgrade?LauncherInventory.Collect().Single(x=>x.Key==product!.Key):null;
        progress(network+(upgrade?"Проверка обновления. Если нужен вход, выполните его в официальном окне на ПК.":"Ожидание запуска в сеансе Windows."));
        var code=await RequestOpen(job.Id,TimeSpan.FromMinutes(upgrade?16:2));
        if(upgrade){
            progress("Повторная инвентаризация лаунчеров");
            var after=LauncherInventory.Collect().Single(x=>x.Key==product!.Key);
            try{await refresh();}catch{network+="Не удалось отправить обновлённую опись. ";}
            // The session Agent verifies Authenticode. Independently confirm the
            // installed build in Service. Opening a client or a site is not an update.
            if(code=="updated"&&Confirmed(before!,after))
                return network+$"{product!.Name} · {before!.Version} → {after.Version}. Версия и издатель подтверждены.";
            if(code is "updated" or "opened" or "site" or "youtube" or "browser")code="unverified";
        }
        var summary=network+DesktopApps.Explain(code);
        if(code is "opened" or "site" or "youtube" or "browser" or "updated")return summary;
        throw new InvalidOperationException(summary);
    }

    internal static async Task SelfTest(){
        var before=new InstalledComponent("steam","installed","1760000000",null,null,"Steam client manifest","C:",@"C:\Steam\steam.exe");
        var newer=before with{Version="1760000001"};
        var onD=before with{InstallDrive="D:",InstallPath=@"D:\Games\Steam\steam.exe"};
        if(!Confirmed(onD,onD with{Version=newer.Version})||
            Confirmed(before with{InstallPath=null},newer with{InstallDrive="D:",InstallPath=null})||
            !Confirmed(before,newer)||Confirmed(newer,before)||Confirmed(before,before)||
            Confirmed(before,newer with{InstallPath=@"C:\Other\steam.exe"})||Confirmed(before,newer with{InstallDrive="ambiguous"}))
            throw new Exception("Launcher receipt verification");
        if(DesktopApps.Kinds.Distinct().Count()!=27||DesktopApps.Valid("app-open-../steam")||
            DesktopApps.Valid("app-open-")||DesktopApps.Kinds.Any(id=>!MaintenanceJobs.Privileged(id)||
            !MaintenanceJobs.Valid(id,null)||MaintenanceJobs.Valid(id,"url")||MaintenanceCommandCatalog.Find(id)?.MaxTargets!=1))
            throw new Exception("Application allowlist");
        var id=Guid.NewGuid().ToString("N");var request=RequestOpen(id,TimeSpan.FromSeconds(3));
        if(Observe(false,null)!=null||Observe(true,new("other","opened"))!=id||Observe(true,new(id,"data"))!=id||
           request.IsCompleted||Observe(true,new(id,"opened"))!=null||await request!="opened"||Observe(true,null)!=null)
            throw new Exception("Application receipt isolation");
        await MediaNetwork.SelfTest();
        Console.WriteLine("PASS: fixed app commands, installed Agent handoff, scoped media profiles and station-local retry order");
    }
}
