using F5.Shared;
using System.Diagnostics;

namespace F5.AgentInternal;

internal static partial class GHubMouse {
    internal static async Task SelfTest(){
        var exe=Path.Combine(Path.GetTempPath(),"LGHUB","lghub.exe");
        var info=TrayStart(exe);
        if(info.FileName!=exe||info.UseShellExecute||!info.CreateNoWindow||info.WindowStyle!=ProcessWindowStyle.Hidden||
            info.WorkingDirectory!=Path.GetDirectoryName(exe)||!info.ArgumentList.SequenceEqual(["--background"]))
            throw new Exception("G HUB background-only launch contract");

        int starts=0,writes=0,elapsed=0;
        bool present=false,cancel=false;
        void Check(){if(cancel)throw new OperationCanceledException();}
        void Start(){starts++;present=true;}
        Task Delay(int ms){elapsed+=ms;return Task.CompletedTask;}
        Task<string> Apply(int rejected,bool restore=false)=>Run(restore,Check,()=>present,Start,()=>elapsed>=2500,()=>{
            if(starts>0&&elapsed<2500)throw new Exception("SDK invoked before G HUB agent appeared");
            if(++writes<=rejected)throw new NotReady("fixture");
            return Task.FromResult("accepted");
        },Delay);

        var cold=await Apply(2);
        if(!cold.StartsWith("accepted",StringComparison.Ordinal)||starts!=1||writes!=3||elapsed<=2500)
            throw new Exception("Cold start, delayed worker and SDK readiness");
        starts=writes=elapsed=0;
        if(await Apply(0)!="accepted"||starts!=0||writes!=1||elapsed!=0)
            throw new Exception("Running tray instance relaunched or waited for a window");
        writes=0;
        try{await Apply(3);throw new Exception("Rejected SDK call reported success");}
        catch(InvalidOperationException e) when(e.InnerException is NotReady&&e.Message.Contains("fixture")){}
        if(writes!=3||starts!=0)throw new Exception("Mouse retry budget exceeded");
        writes=0;
        try{await Apply(3,true);throw new Exception("Failed restoration reported success");}
        catch(NotReady){}
        if(writes!=1)throw new Exception("Mouse restoration multiplied its retry budget");
        writes=0;
        try{
            await Run(false,Check,()=>true,Start,()=>true,()=>{writes++;throw new NotReady("fixture");},
                _=>{cancel=true;return Task.CompletedTask;});
            throw new Exception("Cancellation ignored");
        }catch(OperationCanceledException){}
        if(writes!=1||starts!=0)throw new Exception("Retry after cancellation");
        cancel=false;
        try{
            await Run(false,Check,()=>false,Start,()=>false,()=>throw new Exception("Write after revocation"),
                _=>{cancel=true;return Task.CompletedTask;});
            throw new Exception("Lost authorization during startup ignored");
        }catch(OperationCanceledException){}
        if(starts!=1)throw new Exception("Duplicate launch after revocation");
        cancel=false;starts=0;
        try{
            await Run(false,Check,()=>false,()=>{starts++;throw new FileNotFoundException();},()=>false,
                ()=>throw new Exception("Write without app"),Delay);
            throw new Exception("Missing installation reported success");
        }catch(FileNotFoundException){}
        if(starts!=1)throw new Exception("Retried a missing installation");
        starts=0;
        try{
            await Run(false,Check,()=>false,()=>starts++,()=>false,()=>throw new Exception("Write without SDK host"),Delay);
            throw new Exception("Absent G HUB process reported success");
        }catch(InvalidOperationException e) when(e.InnerException is NotReady){}
        if(starts!=3||AgentJobControl.OutcomeEvent("rgb-mouse","failed")!=EventCodes.MouseLightingFailed||
            !EventCodes.Valid(EventCodes.MouseLightingFailed)||AgentJobControl.OutcomeEvent("rgb-mouse","cancelled")!="job-cancelled"||
            AgentJobControl.OutcomeEvent("rgb-pc","failed")!="job-failed")
            throw new Exception("Failed launch budget or event contract");
        Console.WriteLine("PASS: G HUB tray launch, reuse, SDK retries, boot budget, cancellation and failure event");
    }
}
