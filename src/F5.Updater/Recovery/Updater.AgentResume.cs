using StationFiles = F5.Shared.DeviceOpsDefaults.Station;
using System.Diagnostics;
using System.Runtime.InteropServices;
using F5.Shared;

sealed partial class Updater {
    // Protected by run.lock and the Updater ACL. No program paths, arguments or privileges
    // come from this receipt. The task and installed version are read anew after commit/rollback.
    static string ResumePath=>Path.Combine(Up,"agent-resume.json");
    sealed record AgentResume(string Id,string User,DateTimeOffset Requested,int Passes);
    static string? ResumeUser(object? verifiedTask){
        if(verifiedTask==null)return null;
        dynamic task=verifiedTask;
        if(!(bool)task.Enabled)return null;
        string? user=task.Definition.Principal.UserId;
        return string.IsNullOrWhiteSpace(user)?null:user;
    }
    static bool ResumeAllowed(AgentResume r,DateTimeOffset now)=>Guid.TryParseExact(r.Id,"N",out _)&&
        !string.IsNullOrWhiteSpace(r.User)&&r.Passes is 1 or 2&&r.Requested<=now.AddSeconds(5)&&r.Requested>=now.AddHours(-1);
    static bool ResumeBlocked(string root,string updater)=>!PathAbsent(Path.Combine(updater,"transaction.json"))||
        !PathAbsent(Path.Combine(root,"migration.json"))||!PathAbsent(Path.Combine(updater,"self-repair.json"))||
        !PathAbsent(Path.Combine(updater,"self-stage","pending","attempt.json"));
    static bool ResumeBlocked()=>ResumeBlocked(Root,Up);

    enum AgentState { Blocked, Waiting, Requested, Observed }
    readonly record struct AgentSample(AgentState State,int Pid=0);
    static AgentSample ObserveResume(AgentResume r,bool allowStart){
        if(ResumeBlocked()||!PathAbsent(PausePath)||AutomationBusy())return new(AgentState.Blocked);
        object? verified=AgentTask();
        if(!string.Equals(ResumeUser(verified),r.User,StringComparison.OrdinalIgnoreCase))return new(AgentState.Blocked);
        dynamic task=verified!;
        int instances=(int)task.GetInstances(0).Count,state=(int)task.State;
        var processes=Process.GetProcessesByName("F5.Agent");
        try{
            if(processes.Length!=0){
                // An old instance may still be shutting down. Neither a lingering process nor
                // a Setup/Worker executable alone confirms that the tray task was restarted.
                if(processes.Length==1&&instances==1&&state==4){
                    var p=processes[0];
                    if(p.SessionId>0&&p.StartTime.ToUniversalTime()>=r.Requested.UtcDateTime&&
                       string.Equals(p.MainModule?.FileName,Path.Combine(Agent,StationFiles.AgentExecutable),StringComparison.OrdinalIgnoreCase))
                        return new(AgentState.Observed,p.Id);
                }
                return new(AgentState.Waiting);
            }
        }catch(InvalidOperationException){return new(AgentState.Waiting);}
        finally{foreach(var p in processes)p.Dispose();}
        // TASK_STATE_READY only. IgnoreNew may silently discard Run while the previous
        // instance is still registered, even though its process has already exited.
        if(!allowStart||instances!=0||state!=3)return new(AgentState.Waiting);
        var version=Package.ReadText(Current,256).Trim();
        if(!Package.ValidVersion(version))return new(AgentState.Blocked);
        Package.RequireComponent(Agent,"agent",version);
        if(ResumeBlocked()||!PathAbsent(PausePath)||Busy())return new(AgentState.Blocked);
        try{task.Run(null);}catch(COMException){/* Observe again before any retry. */}
        return new(AgentState.Requested);
    }
    static async Task<bool> ResumeLoop(Func<bool,AgentSample> observe,Func<Task> delay){
        int attempts=0,next=0,previous=0;
        for(int tick=0;tick<=12;tick++){
            if(tick>0)await delay();
            var sample=observe(attempts<2&&tick>=next&&tick<=10);
            if(sample.State==AgentState.Blocked)return false;
            if(sample.State==AgentState.Requested){attempts++;next=tick+5;}
            if(sample.State==AgentState.Observed&&sample.Pid>0&&sample.Pid==previous)return true;
            previous=sample.State==AgentState.Observed?sample.Pid:0;
        }
        return false;
    }
    static AgentResume? TakeResume(string receipt,string marker,Func<string?> legacyUser){
        var r=File.Exists(receipt)?Package.Read<AgentResume>(receipt):null;
        if(!File.Exists(marker))return r;
        var pause=Package.Read<UpdatePause>(marker);
        if(pause.Installer||!Guid.TryParseExact(pause.Id,"N",out _))return null;
        // A pre-upgrade Updater could leave the original marker without a receipt.
        if(r==null&&legacyUser() is {} user){
            r=new(pause.Id,user,pause.ExpiresAt.AddMinutes(-2),2);
            Save(receipt,r);
        }
        if(r!=null&&r.Id!=pause.Id)throw new InvalidDataException("Another pause is pending");
        File.Delete(marker);
        return r;
    }
    static async Task ResumeAgent(){
        try{
            if(ResumeBlocked())return;
            var r=TakeResume(ResumePath,PausePath,()=>ResumeUser((object?)AgentTask()));
            if(r==null)return;
            if(!ResumeAllowed(r,DateTimeOffset.UtcNow)){
                File.Delete(ResumePath);
                throw new InvalidDataException("Expired Agent resume request");
            }
            // Reserve the attempt before Run. At most one additional scheduled poll may retry.
            Save(ResumePath,r with{Passes=r.Passes-1});
            bool confirmed=await ResumeLoop(start=>ObserveResume(r,start),()=>Task.Delay(1000));
            if(confirmed||r.Passes==1)File.Delete(ResumePath);
            if(!confirmed)throw new IOException("Agent task start was not observed");
        }catch(Exception e) when(e is not OutOfMemoryException){
            ComponentEventSpool.Add(Root,"updater","updater-agent-resume-failed");
            Console.Error.WriteLine("Не подтверждён запуск F5DeviceOpsAgent после паузы ("+e.GetType().Name+"). Проверьте задачу и сеанс пользователя.");
        }
    }
}
