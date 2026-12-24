using System.Collections.Concurrent;

namespace F5.AgentInternal;

internal static class AgentShutdownTests {
    internal static void Run(){
        var log=new ConcurrentQueue<string>();
        var exit=new AgentShutdown(log.Enqueue);
        using var heartbeat=new CancellationTokenSource();
        int requests=0,cleanups=0;
        void Cleanup(){cleanups++;heartbeat.Cancel();}
        if(exit.Request(()=>{requests++;throw new InvalidOperationException("sensitive-value");},Cleanup)||
           exit.Requesting||exit.Stopping||heartbeat.IsCancellationRequested||cleanups!=0||
           !log.Any(x=>x.Contains("desktop")&&x.Contains("InvalidOperationException"))||log.Any(x=>x.Contains("sensitive-value")))
            throw new Exception("Refused desktop shutdown disabled heartbeat or lost diagnostics");

        void Accepted(){
            requests++;
            if(!exit.Requesting||exit.Stopping||heartbeat.IsCancellationRequested)
                throw new Exception("Cleanup preceded desktop shutdown");
            exit.Commit(Cleanup);
        }
        if(!exit.Request(Accepted,Cleanup)||!exit.Request(Accepted,Cleanup)||requests!=2||cleanups!=1||
           !heartbeat.IsCancellationRequested||exit.Requesting||!exit.Stopping)
            throw new Exception("Retry or repeated application exit was unsafe");

        var fallback=new AgentShutdown(log.Enqueue);
        using var release=new ManualResetEventSlim();
        Task? sdk=null;
        bool closed=false,continued=false;
        try{
            if(!fallback.Request(()=>closed=true,()=>{
                fallback.Step("ui",()=>throw new IOException());
                sdk=fallback.Background("sdk",()=>{
                    if(!release.Wait(TimeSpan.FromSeconds(3)))throw new TimeoutException();
                    throw new InvalidOperationException();
                });
                _=fallback.Observe("guest",()=>Task.FromException(new IOException()));
                fallback.Step("tray",()=>continued=true);
            })||!closed||!continued||sdk==null||sdk.IsCompleted)
                throw new Exception("Shutdown blocked on cleanup or vendor SDK");
        }finally{release.Set();}
        if(!sdk.Wait(TimeSpan.FromSeconds(5))||!log.Any(x=>x.Contains("sdk")&&x.Contains("InvalidOperationException"))||
           !log.Any(x=>x.Contains("guest")&&x.Contains("IOException"))||!log.Any(x=>x.Contains("ui")&&x.Contains("IOException")))
            throw new Exception("Cleanup failures were not observed");

        var brokenLog=new AgentShutdown(_=>throw new IOException());
        if(!brokenLog.Request(()=>{},()=>throw new InvalidOperationException()))
            throw new Exception("Logging failure vetoed application shutdown");
        Console.WriteLine("PASS: rejected shutdown preserves heartbeat, idempotent exit and non-blocking SDK cleanup");
    }
}
