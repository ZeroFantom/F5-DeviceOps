namespace F5.AgentInternal;

// Do not bind a command to a tray process or splash PID. A startup can replace
// the entire process tree. After binding, callers must never retarget an action.
internal readonly record struct VendorWindow(int Pid,IntPtr Handle,bool Blocked=false){
    internal bool Elevated {get;init;}
    internal static bool CanOpen(bool interaction,string job,string? progress,bool onTop)=>
        !interaction||onTop&&progress==job;
    internal bool Ready=>Pid>0&&Handle!=IntPtr.Zero&&!Blocked;

    internal static async Task<VendorWindow> Wait(Func<VendorWindow> find,Func<Task<bool>> launch,
        Func<bool> permitted,CancellationToken ct,int grace=0,Func<CancellationToken,Task>? delay=null){
        VendorWindow previous=default;
        bool attempted=false;
        int stable=0;
        for(int tick=0;tick<90;tick++){
            ct.ThrowIfCancellationRequested();
            if(!permitted())throw new OperationCanceledException();
            var current=find();
            if(current.Blocked&&current.Elevated)return current;
            if(current.Ready&&current==previous){
                if(++stable>=4)return current;
            }else stable=0;
            previous=current;
            if(!attempted&&!current.Ready&&!current.Blocked&&tick>=grace){
                attempted=true;
                if(!await launch())return default;
            }
            await (delay?.Invoke(ct)??Task.Delay(500,ct)).ConfigureAwait(false);
        }
        return previous.Blocked?previous:default;
    }

    internal static void SelfTest(){
        if(!CanOpen(false,"job",null,false)||!CanOpen(true,"job","job",true)||
            CanOpen(true,"job","other",true)||CanOpen(true,"job","job",false))
            throw new Exception("Own progress sheet must not block startup or override other interactions");
        if(new[]{"lghub","lghub_agent","lghub_system_tray","DCv2","MSI.CentralServer","Mystic_Light_Service","F5.Agent"}
            .Any(F5.Shared.UpdateSessionGuard.IsGame)||!F5.Shared.UpdateSessionGuard.IsGame("cs2"))
            throw new Exception("Vendor tools and the station widget are not games");
        int launches=0,ticks=0;
        Task<bool> Launch(){launches++;return Task.FromResult(true);}
        Task Pause(CancellationToken _){ticks++;return Task.CompletedTask;}
        var ready=new VendorWindow(17,new IntPtr(102));
        VendorWindow Run(Func<VendorWindow> find,int grace=0)=>Wait(find,Launch,()=>true,default,grace,Pause).GetAwaiter().GetResult();
        if(Run(()=>ready)!=ready||launches!=0)throw new Exception("Duplicate vendor startup");
        ticks=0;
        if(Run(()=>ticks switch{<5=>default,<8=>new(12,new IntPtr(100)),<14=>default,_=>ready})!=ready||
           launches!=1||ticks<18)throw new Exception("Vendor startup bound a stale window");
        ticks=launches=0;
        if(Run(()=>ticks<4?default:ready,10)!=ready||launches!=0)throw new Exception("Duplicate agent and worker activation");
        if(Run(()=>new(0,IntPtr.Zero,true)).Ready||launches!=0)throw new Exception("Launch with conflicting dialog");
        if(!Run(()=>new VendorWindow(0,IntPtr.Zero,true){Elevated=true}).Elevated||launches!=0)
            throw new Exception("Elevated vendor window must block launch");
        if(Run(()=>default).Ready||launches!=1)throw new Exception("Vendor launch retry loop");
        Console.WriteLine("PASS: vendor startup, splash replacement, late main window, launch once and conflicting dialog");
    }
}
