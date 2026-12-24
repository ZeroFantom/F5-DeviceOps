using F5.Shared;
using Microsoft.Extensions.Logging;

// A DHCP change invalidates the old connection coordinates. Independently
// re-read the managed public key. An IP report alone cannot replace a pin.
internal sealed class StationAddressReports(string id,Func<string,object,Task<HttpResponseMessage>> post,ILogger log,CancellationToken stop) {
    string[]? previous;
    Task<bool>? pending;
    public void Updated(string[] ips){
        if(ips.Length==0||stop.IsCancellationRequested||pending is {IsCompleted:false})return;
        if(previous!=null&&previous.SequenceEqual(ips)&&pending is not {IsCompletedSuccessfully:true,Result:false})return;
        var startup=previous==null;
        previous=ips;
        if(!File.Exists(Path.Combine(Operations.Root,"managed-ssh.json")))return;
        // Let enrollment deliver its original one-time verification request first.
        if(startup&&StationPreparation.Read(Operations.Root,id) is {} first&&DateTimeOffset.UtcNow-first.At<TimeSpan.FromMinutes(10))return;
        pending=Send(false);
    }
    public Task SendRecheck()=>Send(true);
    public async Task Stop(){if(pending!=null)await pending;}
    async Task<bool> Send(bool manual){
        try{
            var report=manual?StationPreparation.Read(Operations.Root,id,true):await StationPreparation.ObserveSsh(id,stop);
            if(report==null)return true;
            using var response=await post("ssh-observation",report);
            if(response.IsSuccessStatusCode||response.StatusCode is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.Forbidden)return true;
            response.EnsureSuccessStatusCode();
        }catch(OperationCanceledException) when(stop.IsCancellationRequested){return true;}
        catch(Exception e){log.LogWarning("SSH observation unavailable: {Type}",e.GetType().Name);}
        if(manual)return false;
        // Avoid retrying every heartbeat when local readback or transport fails.
        try{await Task.Delay(TimeSpan.FromSeconds(30),stop);}catch(OperationCanceledException){}
        return false;
    }
}
