using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using F5.Shared;
using Microsoft.Win32;

namespace F5.AgentInternal;

internal static partial class PcLighting {
    static readonly SemaphoreSlim Gate=new(1,1);
    static bool LastOpen{
        get{
            if(!OperatingSystem.IsWindows())return false;
            using var state=Registry.CurrentUser.OpenSubKey(Settings);
            return state?.GetValue("Controller") as string=="openrgb";
        }
    }
    internal static PcLightingReport Report()=>new(LastOpen?"openrgb":"msi",OpenRgbMachine.Status());
    internal static bool Exclusive()=>RgbLocal.Observe().Processes.All(p=>p.Key switch{
        "ghub"=>true,"openrgb"=>p.State=="observed",_=>p.State=="not-observed"
    });
    static void Check(Func<bool> allowed,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        if(!allowed()||!LightingSetup.Interactive())throw new OperationCanceledException("Сеанс управления подсветкой завершён.");
    }
    static void Remember(bool open){
        Startup(open);
        using var state=Registry.CurrentUser.CreateSubKey(Settings);
        state.SetValue("Controller",open?"openrgb":"msi");
    }
    // Keep ownership transitions ordered. Never start or write to a second
    // controller until the previous process and its lighting service are gone.
    static async Task Handoff(bool open,bool running,Func<string,Task> close,Func<bool,Task> services,
        Action verify,Func<Task> start){
        foreach(var app in SignalApps)await close(app);
        if(!open||!running)await close("OpenRGB");
        if(open){
            foreach(var app in MsiApps)await close(app);
            await services(true);
            verify();
            if(!running){
                await start();
                verify();
            }
        }else{
            verify();
            await services(false);
        }
    }
    internal static async Task PreparePeripheral(Func<bool> allowed,CancellationToken ct,bool guest=false){
        await Gate.WaitAsync(ct);
        try{
            Check(allowed,ct);
            if(guest){RgbLocal.CheckControllers("ghub");return;}
            Startup(false,conflictsOnly:true);
            foreach(var app in SignalApps)await Close(app,allowed,ct);
            // The managed tray server has mouse and keyboard detectors disabled.
            if(!OpenRgbProfile.Owned())await Close("OpenRGB",allowed,ct);
            Check(allowed,ct);
            RgbLocal.CheckControllers("ghub");
        }finally{Gate.Release();}
    }
    static bool ShouldPrepare(string? zone,string status,bool installed)=>
        status!="reboot"&&(!installed||status!="ready"||zone is "dram" or "both");
    static async Task EnsurePackage(string? zone,Func<bool> allowed,CancellationToken ct){
        bool Installed()=>OpenRgbMachine.Installed()&&File.Exists(Path.Combine(OpenRgbMachine.Folder,"PawnIOLib.dll"))&&
            File.Exists(Path.Combine(OpenRgbMachine.Folder,"platforms","qwindows.dll"));
        // The persisted ready flag can outlive a stopped PawnIO driver.
        if(ShouldPrepare(zone,OpenRgbMachine.Status(),Installed()))
            await ServiceRequest("prepare",ct);
        Check(allowed,ct);
        if(!Installed())throw new InvalidOperationException("Служба F5 не подготовила пакет OpenRGB.");
        var status=OpenRgbMachine.Status();
        if(zone is "dram" or "both"&&status!="ready")
            throw new InvalidOperationException(status=="reboot"?"Для доступа к памяти через PawnIO нужна перезагрузка.":
                "Служба F5 не подтвердила готовность PawnIO для управления памятью.");
    }
    // A controller change or a write to RAM cannot assume exclusive access to FURY.
    // The native board tab can be used without touching a separate RAM controller.
    static void CheckMemory(bool open,string? zone,bool reserved){
        if(reserved&&(open||zone is "dram" or "both"))
            throw new InvalidOperationException("Не подтверждён свободный доступ к памяти. Проверьте FURY CTRL. Агент не отключает его автозапуск.");
    }

    static async Task Prepare(bool open,Func<bool> allowed,CancellationToken ct,string? zone=null){
        Check(allowed,ct);
        CheckMemory(open,zone,RgbLocal.ReserveMemory(RgbLocal.Observe()));
        if(open)await EnsurePackage(zone,allowed,ct);
        Startup(open,conflictsOnly:true);
        void Verify(){
            Check(allowed,ct);
            if(!open){RgbLocal.CheckControllers("msi");return;}
            RequireMsiStopped();
            var remaining=RgbLocal.Observe().Processes.Where(p=>
                (p.Key is "msi" or "signalrgb" or "fury-ctrl")&&p.State!="not-observed").ToArray();
            if(remaining.Length!=0)throw new InvalidOperationException("Не удалось освободить подсветку для OpenRGB. Проверьте "+string.Join(", ",remaining.Select(p=>p.Key))+".");
        }
        async Task ServiceSwitch(bool pause){
            Check(allowed,ct);
            if(pause)await CloseHelpers(allowed,ct);
            Check(allowed,ct);
            if(pause||LastOpen||File.Exists(OpenRgbMachine.PausedFile))
                await ServiceRequest(pause?"openrgb":"msi",ct);
        }
        // Also check during startup. MSI can relaunch between the SCM stop,
        // creating the tray process and the SDK accepting its first connection.
        bool CanLaunch(){Verify();return true;}
        await Handoff(open,OpenRgbProfile.Owned(),name=>Close(name,allowed,ct),ServiceSwitch,Verify,()=>OpenRgbProfile.Start(CanLaunch,ct));
        Check(allowed,ct);
        CheckMemory(open,zone,RgbLocal.ReserveMemory(RgbLocal.Observe()));
    }
    static async Task RestoreNative(){
        using var rollback=new CancellationTokenSource(TimeSpan.FromSeconds(100));
        if(OpenRgbProfile.Owned()||File.Exists(OpenRgbMachine.PausedFile))
            await Close("OpenRGB",()=>true,rollback.Token);
        if(File.Exists(OpenRgbMachine.PausedFile)){
            RgbLocal.CheckControllers("msi");
            await ServiceRequest("msi",rollback.Token);
        }
    }
    static async Task<JobResult> WithRollback(Func<Task<JobResult>> run,Func<Task> rollback){
        async Task<string?> Restore(){
            try{await rollback();return null;}
            catch(Exception e)when(e is not OutOfMemoryException){return " Не удалось восстановить прежний контроллер. "+e.Message;}
        }
        JobResult result;
        try{result=await run();}
        catch(Exception e)when(e is not OutOfMemoryException){
            var detail=await Restore();
            if(detail==null)throw;
            if(e is OperationCanceledException cancelled)
                throw new OperationCanceledException(e.Message+detail,e,cancelled.CancellationToken);
            throw new InvalidOperationException(e.Message+detail,e);
        }
        if(result.State=="completed")return result;
        var issue=await Restore();
        return issue==null?result:result with{Summary=result.Summary+issue};
    }
    // One lock for both attempts so another request cannot race the handoff.
    static async Task<JobResult> Switch(Func<bool> allowed,Func<Task<JobResult>> apply,CancellationToken ct,bool guest=false){
        await Gate.WaitAsync(ct);
        try{
            Check(allowed,ct);
            // The guest may use the available controller but never perform a
            // handoff, install software, or run its recovery path.
            if(guest)return await apply();
            bool previous=OpenRgbProfile.Owned();
            bool cancelled=false;
            return await WithRollback(async()=>{
                try{return await apply();}
                catch(OperationCanceledException){cancelled=true;throw;}
            },async()=>{
                if(!previous)await RestoreNative();
                else if(!cancelled&&!OpenRgbProfile.Owned()&&!ct.IsCancellationRequested&&allowed()){
                    using var rollback=new CancellationTokenSource(TimeSpan.FromSeconds(100));
                    await Prepare(true,allowed,rollback.Token);
                }
            });
        }finally{Gate.Release();}
    }
    internal static string Zone(string kind,string? scope)=>kind switch{
        OpenRgbMachine.Board or MaintenanceJobs.MsiBoard=>"board",
        OpenRgbMachine.Ram or MaintenanceJobs.MsiRam=>"dram",
        OpenRgbMachine.Both or MaintenanceJobs.MsiBoth=>"both",
        _=>scope??"all"
    };
    static string? Alternative(string kind)=>kind switch{
        MaintenanceJobs.MsiBoard=>OpenRgbMachine.Board,
        MaintenanceJobs.MsiRam=>OpenRgbMachine.Ram,
        MaintenanceJobs.MsiBoth or CommandId.RgbPc=>OpenRgbMachine.Both,
        _=>null
    };
    // Existing jobs and persisted per-zone targets may still name the old controller.
    // They describe the destination, never a preference for the next operation.
    static string Primary(string kind,string? scope)=>kind switch{
        OpenRgbMachine.Board or MaintenanceJobs.MsiBoard=>MaintenanceJobs.MsiBoard,
        OpenRgbMachine.Ram or MaintenanceJobs.MsiRam=>MaintenanceJobs.MsiRam,
        OpenRgbMachine.Both or MaintenanceJobs.MsiBoth or CommandId.RgbPc=>MaintenanceJobs.MsiBoth,
        OpenRgbMachine.Command when scope=="board"=>MaintenanceJobs.MsiBoard,
        OpenRgbMachine.Command when scope=="dram"=>MaintenanceJobs.MsiRam,
        OpenRgbMachine.Command when scope=="both"=>MaintenanceJobs.MsiBoth,
        OpenRgbMachine.Command when scope is null or "all" or "case"=>OpenRgbMachine.Command,
        _=>throw new InvalidDataException("Неизвестная зона подсветки.")
    };
    static async Task<string> Auto(string kind,string color,string? scope,Action check,Func<string,Task<string>> apply){
        if(!OpenRgbCommand.ValidColor(color))throw new InvalidDataException("Проверьте цвет.");
        string first=Primary(kind,scope);
        check();
        if(Alternative(first) is not {} second)return await apply(first);
        try{return await apply(first);}
        catch(Exception msi)when(msi is not (OperationCanceledException or OutOfMemoryException or LightingSetup.LinkedZones)){
            check();
            try{
                var result=await apply(second);
                return result+" Резервный режим. "+msi.Message;
            }catch(Exception open)when(open is not (OperationCanceledException or OutOfMemoryException)){
                check();
                var area=first==MaintenanceJobs.MsiBoard?"платы":first==MaintenanceJobs.MsiRam?"памяти":"платы и памяти";
                throw new InvalidOperationException($"Изменение подсветки {area} не подтверждено. MSI Center · {msi.Message} OpenRGB · {open.Message}",open);
            }
        }
    }
    internal static async Task<string> Apply(string kind,string color,Func<bool> allowed,CancellationToken ct,string? zone=null,bool guest=false,string? jobId=null){
        var target=Primary(kind,zone);
        if(guest&&target==OpenRgbMachine.Command)throw new InvalidDataException("Гостю доступна только подсветка платы и памяти.");
        if(!OpenRgbCommand.ValidColor(color))throw new InvalidDataException("Проверьте цвет.");
        bool revoked=false;
        bool Authorized(){
            if(Volatile.Read(ref revoked))return false;
            try{
                if(allowed()&&LightingSetup.Interactive())return true;
            }catch{
                Volatile.Write(ref revoked,true);
                throw;
            }
            Volatile.Write(ref revoked,true);
            return false;
        }
        void Validate(){
            Check(Authorized,ct);
            if(target!=OpenRgbMachine.Command){
                try{Lighting.RequireMsiTargets(target);}
                catch{Volatile.Write(ref revoked,true);throw;}
            }
        }
        Validate();
        bool open=false;
        async Task<string> Attempt(string controller){
            open=OpenRgbMachine.ColorJob(controller);
            string scope=Zone(controller,zone);
            if(!guest)await Prepare(open,Authorized,ct,scope);
            else if(open){
                if(!OpenRgbProfile.Owned()||!Exclusive())throw new InvalidOperationException("Сервер подсветки недоступен. Обратитесь к администратору.");
                RequireMsiStopped();
            }else{
                var watch=RgbLocal.CheckControllers("msi");
                if(target!=MaintenanceJobs.MsiBoard&&RgbLocal.ReserveMemory(watch))
                    throw new InvalidOperationException("Память занята другим контроллером.");
            }
            Validate();
            if(!open){
                if(!guest&&jobId!=null)await ClientPreparation.Before(jobId,"msi",Authorized,ct);
                return await LightingSetup.BoardColor(color,Authorized,controller,ct);
            }
            try{return await OpenRgbSdk.ApplyPc(scope,color,Authorized,ct);}
            catch(OperationCanceledException)when(!ct.IsCancellationRequested&&Authorized()){
                throw new TimeoutException("Время ожидания ответа SDK OpenRGB истекло.");
            }
        }
        var result=await Switch(Authorized,async()=>{
            var summary=await Auto(kind,color,zone,Validate,Attempt);
            Validate();
            if(!guest)Remember(open);
            return new JobResult("completed",summary);
        },ct,guest);
        return result.Summary;
    }
    internal static Task<JobResult> MsiSettings(Func<bool> allowed,CancellationToken ct)=>
        Switch(allowed,async()=>{
            await Prepare(false,allowed,ct);
            var result=await LightingSetup.Run(CommandId.RgbSetupMsi,allowed,ct);
            if(result.State=="completed"){Check(allowed,ct);Remember(false);}
            return result;
        },ct);
    internal static async Task Boot(Func<bool> allowed,CancellationToken ct){
        await Gate.WaitAsync(ct);
        try{
            await Prepare(false,allowed,ct);
            Remember(false);
        }finally{Gate.Release();}
    }
}
