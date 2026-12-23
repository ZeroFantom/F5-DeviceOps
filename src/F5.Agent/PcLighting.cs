using F5.Shared;
using Microsoft.Win32;

namespace F5.AgentInternal;

internal static partial class PcLighting {
    static readonly SemaphoreSlim Gate=new(1,1);
    internal static bool PreferredOpen{
        get{
            if(!OperatingSystem.IsWindows())return false;
            using var state=Registry.CurrentUser.OpenSubKey(Settings);
            return state?.GetValue("Controller") as string=="openrgb";
        }
    }
    internal static bool WholeCase{
        get{using var state=Registry.CurrentUser.OpenSubKey(Settings);return state?.GetValue("WholeCase") is 1;}
    }
    internal static PcLightingReport Report()=>new(PreferredOpen?"openrgb":"msi",OpenRgbMachine.Status());
    internal static bool Exclusive()=>RgbLocal.Observe().Processes.All(p=>p.Key switch{
        "ghub"=>true,"openrgb"=>p.State=="observed",_=>p.State=="not-observed"
    });
    static void Check(Func<bool> allowed,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        if(!allowed()||!LightingSetup.Interactive())throw new OperationCanceledException("Сеанс управления подсветкой завершён.");
    }
    static void Remember(bool open,string? zone){
        Startup(open);
        using var state=Registry.CurrentUser.CreateSubKey(Settings);
        if(!open||zone!="dram")state.SetValue("WholeCase",open&&zone is "all" or "case"?1:0,RegistryValueKind.DWord);
        state.SetValue("Controller",open?"openrgb":"msi");
    }
    // Keep ownership transitions ordered. Never start or write to a second
    // controller until the previous process and its lighting service are gone.
    static async Task Handoff(bool open,bool running,Func<string,Task> close,Func<bool,Task> services,
        Action verify,Func<Task> start){
        foreach(var app in SignalApps)await close(app);
        // Mystic Light skips DRAM reserved by FURY CTRL. OpenRGB needs exclusive access.
        if(open)foreach(var app in FuryApps)await close(app);
        if(!open||!running)await close("OpenRGB");
        if(open){
            foreach(var app in MsiApps)await close(app);
            await services(true);
            verify();
            if(!running)await start();
        }else{
            verify();
            await services(false);
        }
    }
    static async Task Prepare(bool open,Func<bool> allowed,CancellationToken ct){
        Check(allowed,ct);
        if(open&&!OpenRgbMachine.Installed())
            throw new InvalidOperationException("Служба ещё не подготовила OpenRGB. Проверьте состояние пакета.");
        void Verify(){
            Check(allowed,ct);
            if(!open){RgbLocal.CheckControllers("msi");return;}
            var remaining=RgbLocal.Observe().Processes.Where(p=>
                (p.Key is "msi" or "signalrgb" or "fury-ctrl")&&p.State!="not-observed").ToArray();
            if(remaining.Length!=0)throw new InvalidOperationException("Не удалось освободить подсветку для OpenRGB. Проверьте "+string.Join(", ",remaining.Select(p=>p.Key))+".");
        }
        async Task ServiceSwitch(bool pause){
            Check(allowed,ct);
            if(pause||PreferredOpen||File.Exists(OpenRgbMachine.PausedFile))await Services(pause,ct);
        }
        await Handoff(open,OpenRgbProfile.Owned(),name=>Close(name,allowed,ct),ServiceSwitch,Verify,()=>OpenRgbProfile.Start(allowed,ct));
        Check(allowed,ct);
    }
    static async Task RestoreNative(){
        using var rollback=new CancellationTokenSource(TimeSpan.FromSeconds(35));
        if(OpenRgbProfile.Owned()||File.Exists(OpenRgbMachine.PausedFile))
            await Close("OpenRGB",()=>true,rollback.Token);
        if(File.Exists(OpenRgbMachine.PausedFile)){
            RgbLocal.CheckControllers("msi");
            await Services(false,rollback.Token);
        }
    }
    static async Task<T> Switch<T>(bool open,Func<bool> allowed,Func<Task<T>> apply,Func<T,bool> success,CancellationToken ct,string? zone=null){
        await Gate.WaitAsync(ct);
        bool previous=open,committed=false;
        try{
            previous=PreferredOpen;
            await Prepare(open,allowed,ct);
            var result=await apply();
            if(!success(result))return result;
            Check(allowed,ct);
            Remember(open,zone);committed=true;
            return result;
        }finally{
            try{
                if(!committed&&previous!=open){
                    if(!previous)await RestoreNative();
                    else if(!ct.IsCancellationRequested&&allowed()){
                        using var rollback=new CancellationTokenSource(TimeSpan.FromSeconds(35));
                        await Prepare(true,allowed,rollback.Token);
                    }
                }
            }finally{Gate.Release();}
        }
    }
    internal static Task<string> Apply(string kind,string color,Func<bool> allowed,CancellationToken ct,string? zone=null){
        bool open=OpenRgbMachine.ColorJob(kind);
        zone??=kind==OpenRgbMachine.Board?"board":"all";
        return Switch(open,allowed,()=>open
            ?OpenRgbSdk.ApplyPc(zone,color,allowed,ct)
            :LightingSetup.BoardColor(color,allowed,"MSI Center.",kind=="rgb-pc"?null:kind),_=>true,ct,zone);
    }
    internal static Task<JobResult> MsiSettings(Func<bool> allowed,CancellationToken ct)=>
        Switch(false,allowed,()=>LightingSetup.Run("rgb-setup-msi",allowed,ct),r=>r.State=="completed",ct);
    internal static async Task Boot(Func<bool> allowed,CancellationToken ct){
        await Gate.WaitAsync(ct);
        try{
            var open=PreferredOpen;
            await Prepare(open,allowed,ct);
            Startup(open);
        }finally{Gate.Release();}
    }
}
