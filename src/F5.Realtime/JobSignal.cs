using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;

namespace F5.Shared;

// One connection per role. Failure only disables the hint channel, never REST.
internal sealed class JobSignal : IAsyncDisposable {
    readonly CancellationTokenSource stop=new();
    readonly Task loop;
    public JobSignal(string server,string id,string token,bool service,Action wake,bool relay=false){
        loop=Run(server,id,token,service,wake,relay,stop.Token);
    }
    static async Task Run(string server,string id,string token,bool service,Action wake,bool relay,CancellationToken ct){
        var delay=2;
        while(!ct.IsCancellationRequested){
            try{
                await using var hub=new HubConnectionBuilder().WithUrl(server.TrimEnd('/')+"/hubs/f5",o=>{o.Transports=HttpTransportType.WebSockets;o.SkipNegotiation=true;}).Build();
                var closed=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                hub.Closed+=_=>{closed.TrySetResult(true);return Task.CompletedTask;};
                using var handler=hub.On("JobAvailable",wake);
                using var startup=CancellationTokenSource.CreateLinkedTokenSource(ct);startup.CancelAfter(TimeSpan.FromSeconds(10));
                await hub.StartAsync(startup.Token);
                if(!(relay?await hub.InvokeAsync<bool>("SubscribeRelay",id,token,startup.Token):await hub.InvokeAsync<bool>("SubscribePc",id,token,service,startup.Token)))throw new InvalidOperationException("Subscription refused");
                delay=2;wake();
                await closed.Task.WaitAsync(ct);
            }catch(OperationCanceledException) when(ct.IsCancellationRequested){break;}
            catch(Exception){/* older server / network outage: keep HTTP polling */}
            try{await Task.Delay(TimeSpan.FromSeconds(delay+Random.Shared.Next(0,3)),ct);}catch(OperationCanceledException){break;}
            delay=Math.Min(delay*2,60);
        }
    }
    public async ValueTask DisposeAsync(){stop.Cancel();try{await loop;}finally{stop.Dispose();}}
}
