using F5.Shared;
using Microsoft.Extensions.Logging;

// A DHCP change invalidates the old connection coordinates. Independently
// re-read the managed public key. An IP report alone cannot replace a pin.
internal sealed class StationAddressReports(string id,Func<string,object,Task<HttpResponseMessage>> post,ILogger log,CancellationToken stop,bool enabled) {
    string[]? previous;
    Task<bool>? pending;
    readonly SemaphoreSlim observationGate=new(1,1);
    long nextObservation;
    bool observedManaged;
    const int MinObservationMs=180_000,MaxObservationMs=240_000;
    /// <summary>Обновляет наблюдение даже при прежнем адресе; сетевые пробы входа здесь не выполняются.</summary>
    internal static bool ObservationDue(bool changed,bool failed,long now,long next)=>changed||failed||now>=next;
    public void Updated(string[] ips){
        if(!enabled||ips.Length==0||stop.IsCancellationRequested||pending is {IsCompleted:false})return;
        var startup=previous==null;
        var now=Environment.TickCount64;
        if(!ObservationDue(startup||!previous!.SequenceEqual(ips),pending is {IsCompletedSuccessfully:true,Result:false},now,nextObservation))return;
        previous=ips;
        nextObservation=now+Random.Shared.Next(MinObservationMs,MaxObservationMs+1);
        var managed=File.Exists(Path.Combine(Operations.Root,"managed-ssh.json"));
        if(!managed&&!observedManaged)return;
        observedManaged=managed;
        // Let enrollment deliver its original one-time verification request first.
        if(startup&&StationPreparation.Read(Operations.Root,id) is {} first&&DateTimeOffset.UtcNow-first.At<TimeSpan.FromMinutes(10))return;
        pending=Send(false);
    }
    public Task SendRecheck()=>enabled?Send(true):Task.CompletedTask;
    public async Task Stop(){if(pending!=null)await pending;}
    internal static void SelfTest(){
        if(!ObservationDue(true,false,0,100)||ObservationDue(false,false,99,100)||!ObservationDue(false,false,100,100)||
            !ObservationDue(false,true,1,100)||MaxObservationMs>=TimeSpan.FromMinutes(10).TotalMilliseconds||MinObservationMs<TimeSpan.FromMinutes(3).TotalMilliseconds)
            throw new Exception("SSH periodic observation cadence");
        Console.WriteLine("PASS: unchanged SSH address observation, bounded cadence and retry eligibility (no network)");
    }
    async Task<bool> Send(bool manual){
        try{
            await observationGate.WaitAsync(stop);
            try{
            var report=manual?StationPreparation.Read(Operations.Root,id,true):await StationPreparation.ObserveSsh(id,stop);
            if(report==null)return true;
            using var response=await post("ssh-observation",report);
            if(response.IsSuccessStatusCode||response.StatusCode is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.Forbidden)return true;
            response.EnsureSuccessStatusCode();
            }finally{observationGate.Release();}
        }catch(OperationCanceledException) when(stop.IsCancellationRequested){return true;}
        catch(Exception e){log.LogWarning("SSH observation unavailable: {Type}",e.GetType().Name);}
        if(manual)return false;
        // Avoid retrying every heartbeat when local readback or transport fails.
        try{await Task.Delay(TimeSpan.FromSeconds(30),stop);}catch(OperationCanceledException){}
        return false;
    }
}
