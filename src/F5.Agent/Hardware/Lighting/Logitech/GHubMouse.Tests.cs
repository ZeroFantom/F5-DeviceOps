using F5.Shared;
using System.Diagnostics;
using Preference=F5.AgentInternal.GHubPreferences.State;

namespace F5.AgentInternal;

internal static partial class GHubMouse {
    internal static async Task SelfTest(){
        var exe=Path.Combine(Path.GetTempPath(),"LGHUB","lghub.exe");
        var info=TrayStart(exe);
        if(info.FileName!=exe||info.UseShellExecute||!info.CreateNoWindow||info.WindowStyle!=ProcessWindowStyle.Hidden||
            info.WorkingDirectory!=Path.GetDirectoryName(exe)||!info.ArgumentList.SequenceEqual(["--background"]))
            throw new Exception("G HUB background-only launch contract");

        int starts=0,writes=0,elapsed=0,reads=0;
        bool present=false,cancel=false;
        void Check(){if(cancel)throw new OperationCanceledException();}
        void Start(){starts++;present=true;}
        Task Delay(int ms){elapsed+=ms;return Task.CompletedTask;}
        Preference Match(){
            if(starts>0&&elapsed<2500)throw new Exception("Read before G HUB startup");
            reads++;
            return Preference.Matches;
        }
        Task<string> Apply(int rejected,bool restore=false)=>Run(restore,Check,()=>present,Start,()=>elapsed>=2500,Match,()=>{
            if(reads!=1)throw new Exception("Settings missing or read again during SDK retry");
            if(starts>0&&elapsed<2500)throw new Exception("SDK invoked before G HUB agent appeared");
            if(++writes<=rejected)throw new NotReady("fixture");
            return Task.FromResult("accepted");
        },Delay);

        var cold=await Apply(2);
        if(!cold.StartsWith("accepted",StringComparison.Ordinal)||starts!=1||writes!=3||elapsed<=2500)
            throw new Exception("Cold start, delayed worker and SDK readiness");
        starts=writes=elapsed=reads=0;
        var warm=await Apply(0);
        if(!warm.StartsWith("accepted")||!warm.Contains("Настройки G HUB проверены")||starts!=0||writes!=1||elapsed!=0)
            throw new Exception("Running tray instance relaunched or waited for a window");
        writes=reads=0;
        try{await Apply(3);throw new Exception("Rejected SDK call reported success");}
        catch(InvalidOperationException e) when(e.InnerException is NotReady&&e.Message.Contains("fixture")){}
        if(writes!=3||starts!=0)throw new Exception("Mouse retry budget exceeded");
        writes=reads=0;
        try{await Apply(3,true);throw new Exception("Failed restoration reported success");}
        catch(NotReady){}
        if(writes!=1)throw new Exception("Mouse restoration multiplied its retry budget");
        writes=reads=0;
        async Task CheckBudgets(Preference[] states,int expectedReads,int rejects,bool restoring,string detail){
            reads=writes=elapsed=0;
            var result=await Run(restoring,Check,()=>true,Start,()=>true,()=>states[reads++],()=>{
                if(reads!=expectedReads)throw new Exception("Wrong number of G HUB checks before writing");
                if(++writes<=rejects)throw new NotReady("SDK fixture");
                return Task.FromResult("2/3");
            },Delay);
            if(reads!=expectedReads||writes!=rejects+1||starts!=0||!result.Contains(detail)||!result.Contains("2/3")||
                result.Contains("Предупреждение")==(states[reads-1]==Preference.Matches))
                throw new Exception("Incorrect preference / LED budgets or missing feedback");
        }
        await CheckBudgets([Preference.Unknown,Preference.Matches],2,0,false,"попытка 2/3");
        await CheckBudgets([Preference.Unknown,Preference.Different,Preference.Matches],3,2,false,"попытка 3/3");
        await CheckBudgets([Preference.Different,Preference.Different,Preference.Different],3,2,false,"G HUB · настройки по умолчанию");
        await CheckBudgets([Preference.Unknown,Preference.Unknown,Preference.Unknown],3,2,false,"не подтверждены");
        await CheckBudgets([Preference.Unknown,Preference.Unknown,Preference.Unknown],3,0,true,"не подтверждены");
        async Task CheckCorrection(Preference[] states,int calls,string expected,bool allowed=true,bool restore=false,
            bool fail=false,int rejected=0){
            reads=writes=0;
            int configured=0;
            Task<GHubSettings.Result> Configure(){
                if(!allowed||++configured>1||writes!=0)throw new Exception("Unexpected G HUB UI");
                if(fail)throw new IOException("fixture");
                return Task.FromResult(new GHubSettings.Result(true,"applied","Применено."));
            }
            var result=await Run(restore,Check,()=>true,Start,()=>true,()=>states[reads++],()=>{
                if(++writes<=rejected)throw new NotReady("SDK fixture");
                return Task.FromResult("accepted");
            },Delay,new Correction(()=>allowed,Configure));
            if(configured!=calls||reads!=states.Length||writes!=rejected+1||!result.Contains(expected))
                throw new Exception("G HUB correction, readback or independent LED budget");
        }
        await CheckCorrection([Preference.Matches],0,"проверены");
        await CheckCorrection([Preference.Unknown,Preference.Matches],0,"проверены");
        await CheckCorrection([Preference.Different,Preference.Matches],1,"исправлены и проверены",rejected:2);
        await CheckCorrection([Preference.Different,Preference.Different,Preference.Matches],1,"попытка 3/3",restore:true);
        await CheckCorrection([Preference.Different,Preference.Different,Preference.Different],1,"Предупреждение",fail:true,rejected:2);
        await CheckCorrection([Preference.Different,Preference.Different,Preference.Different],0,"разрешение на обслуживание",allowed:false);
        await CheckCorrection([Preference.Unknown,Preference.Unknown],1,"проверены в окне G HUB");
        await CheckCorrection([Preference.LedOnProfileUnknown],1,"проверены в окне G HUB");
        await CheckCorrection([Preference.LedOffProfileUnknown,Preference.LedOnProfileUnknown],1,"проверены в окне G HUB");
        await CheckCorrection([Preference.LedOnProfileUnknown,Preference.LedOnProfileUnknown,Preference.LedOnProfileUnknown],
            0,"Постоянный профиль G HUB не подтверждён",allowed:false);
        reads=writes=0;
        try{
            await Run(false,Check,()=>true,Start,()=>true,()=>{reads++;return Preference.Different;},
                ()=>{writes++;return Task.FromResult("unexpected");},Delay,
                new Correction(()=>true,()=>{cancel=true;return Task.FromResult(new GHubSettings.Result(false,"blocked",""));}));
            throw new Exception("Cancellation during G HUB configuration ignored");
        }catch(OperationCanceledException){}
        if(reads!=1||writes!=0)throw new Exception("LED called after settings cancellation");
        cancel=false;
        reads=writes=0;
        try{
            await Run(false,Check,()=>true,Start,()=>true,()=>{reads++;return Preference.Different;},
                ()=>{writes++;throw new NotReady("fixture");},Delay);
            throw new Exception("Rejected SDK after preference warning reported success");
        }catch(InvalidOperationException e) when(e.InnerException is NotReady&&e.Message.Contains("настройки по умолчанию")){}
        if(reads!=3||writes!=3)throw new Exception("Preference failure consumed or multiplied SDK attempts");
        reads=writes=0;
        try{
            await Run(false,Check,()=>true,Start,()=>true,()=>{reads++;return Preference.Unknown;},
                ()=>{writes++;return Task.FromResult("unexpected");},_=>{cancel=true;return Task.CompletedTask;});
            throw new Exception("Cancellation during settings wait ignored");
        }catch(OperationCanceledException){}
        if(reads!=1||writes!=0)throw new Exception("G HUB used after cancellation");
        cancel=false;reads=0;
        try{
            await Run(false,Check,()=>true,Start,()=>true,()=>{reads++;cancel=true;return Preference.Matches;},
                ()=>{writes++;return Task.FromResult("unexpected");},Delay);
            throw new Exception("Authorization revoked during read");
        }catch(OperationCanceledException){}
        if(reads!=1||writes!=0)throw new Exception("An advisory check granted permission");
        cancel=false;reads=0;
        try{
            await Run(false,Check,()=>true,Start,()=>true,Match,()=>{writes++;throw new NotReady("fixture");},
                _=>{cancel=true;return Task.CompletedTask;});
            throw new Exception("Cancellation ignored");
        }catch(OperationCanceledException){}
        if(writes!=1||starts!=0)throw new Exception("Retry after cancellation");
        cancel=false;
        try{
            await Run(false,Check,()=>false,Start,()=>false,Match,()=>throw new Exception("Write after revocation"),
                _=>{cancel=true;return Task.CompletedTask;});
            throw new Exception("Lost authorization during startup ignored");
        }catch(OperationCanceledException){}
        if(starts!=1)throw new Exception("Duplicate launch after revocation");
        cancel=false;starts=0;
        try{
            await Run(false,Check,()=>false,()=>{starts++;throw new FileNotFoundException();},()=>false,Match,
                ()=>throw new Exception("Write without app"),Delay);
            throw new Exception("Missing installation reported success");
        }catch(FileNotFoundException){}
        if(starts!=1)throw new Exception("Retried a missing installation");
        starts=0;
        try{
            await Run(false,Check,()=>false,()=>starts++,()=>false,Match,()=>throw new Exception("Write without SDK host"),Delay);
            throw new Exception("Absent G HUB process reported success");
        }catch(InvalidOperationException e) when(e.InnerException is NotReady){}
        if(starts!=3||AgentJobControl.OutcomeEvent("rgb-mouse","failed")!=EventCodes.MouseLightingFailed||
            !EventCodes.Valid(EventCodes.MouseLightingFailed)||AgentJobControl.OutcomeEvent("rgb-mouse","cancelled")!="job-cancelled"||
            AgentJobControl.OutcomeEvent("rgb-pc","failed")!="rgb-switch-failed"||
            AgentJobControl.OutcomeEvent("rgb-keyboard-persist","failed")!="rgb-keyboard-failed"||
            !EventCodes.Valid("rgb-keyboard-failed")||!EventCodes.Valid("rgb-restore-keyboard-failed"))
            throw new Exception("Failed launch budget or event contract");
        Console.WriteLine("PASS: G HUB tray launch, read-only settings, independent SDK retries, boot budget, cancellation and failure event");
    }
}
