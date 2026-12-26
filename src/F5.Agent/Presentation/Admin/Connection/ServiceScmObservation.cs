using System.ServiceProcess;
using StationFiles=F5.Shared.DeviceOpsDefaults.Station;
namespace F5.AgentInternal;
internal sealed partial class LocalWindow{
    // Poll local SCM outside the UI thread, at most one query in flight.
    // Unknown or stale data is never reused as a stopped/running assertion.
    static readonly object scmObservationGate=new();
    static Task<(string State,DateTimeOffset At)>? scmObservation;
    static DateTimeOffset scmObservationAt;
    static DateTimeOffset nextScmObservation;
    static string? scmState;
    static string ReadLocalServiceState(){
        try{
            using var service=new ServiceController(StationFiles.ServiceName);
            return service.Status switch{
                ServiceControllerStatus.Running=>"running",ServiceControllerStatus.Stopped=>"stopped",
                ServiceControllerStatus.Paused=>"paused",_=>"pending"
            };
        }catch(Exception e) when(e is InvalidOperationException or System.ComponentModel.Win32Exception or UnauthorizedAccessException or NotSupportedException){return "unknown";}
    }
    static string? ObserveServiceScm(){
        lock(scmObservationGate){
            var now=DateTimeOffset.UtcNow;
            if(scmObservation is {IsCompleted:true} done){
                if(done.IsCompletedSuccessfully){scmState=done.Result.State;scmObservationAt=done.Result.At;}else{scmState="unknown";scmObservationAt=now;}
                scmObservation=null;
            }
            if(scmObservation==null&&now>=nextScmObservation){
                nextScmObservation=now.AddSeconds(15);
                scmObservation=Task.Run(()=>(ReadLocalServiceState(),DateTimeOffset.UtcNow));
            }
            return now-scmObservationAt<=TimeSpan.FromSeconds(30)&&now>=scmObservationAt?scmState:null;
        }
    }
}
