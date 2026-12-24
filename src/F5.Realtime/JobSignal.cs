using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;

namespace F5.Shared;

// One connection per role. Failure only disables the hint channel, never REST.
internal sealed class JobSignal : IAsyncDisposable {
    readonly CancellationTokenSource stop=new();
    readonly Task loop;
    /// <summary>Поддерживает необязательный канал уведомлений, не заменяя REST heartbeat.</summary>
    public JobSignal(string server,string id,string token,bool service,Action wake,bool relay=false,Action<string>? diagnostic=null,string? tlsPin=null){
        loop=Run(server,id,token,service,wake,relay,stop.Token,new SignalDiagnostics(diagnostic),tlsPin);
    }

    // Only fixed codes leave this layer. A faulty diagnostic sink cannot stop reconnecting.
    sealed class SignalDiagnostics(Action<string>? sink){
        readonly object gate=new();
        readonly Dictionary<string,long> last=new(StringComparer.Ordinal);
        internal void Report(string code,long now){
            if(code is not ("realtime-unavailable" or "realtime-wake-failed"))return;
            lock(gate){
                if(last.TryGetValue(code,out var at)&&now-at<60000)return;
                last[code]=now;
            }
            try{sink?.Invoke(code);}catch{/* Diagnostics are optional. */}
        }
        internal void Wake(Action wake){
            try{wake();}catch{Report("realtime-wake-failed",Environment.TickCount64);}
        }
    }

    /// <summary>Проверяет ограничение частоты, фиксированный словарь и изоляцию отказа диагностики.</summary>
    internal static void SelfTest(){
        var codes=new List<string>();
        var report=new SignalDiagnostics(codes.Add);
        report.Report("realtime-unavailable",0);
        report.Report("realtime-unavailable",59999);
        report.Report("realtime-unavailable",60000);
        report.Report("invalid-secret-value",60000);
        report.Wake(()=>throw new InvalidOperationException("test secret"));
        if(!codes.SequenceEqual(new[]{"realtime-unavailable","realtime-unavailable","realtime-wake-failed"}))
            throw new InvalidOperationException("Realtime diagnostic contract failed");
        var bad=new SignalDiagnostics(_=>throw new IOException());
        bad.Report("realtime-unavailable",0);
        bad.Wake(()=>throw new IOException());
        bool woke=false;bad.Wake(()=>woke=true);
        if(!woke)throw new InvalidOperationException("Wake was blocked by diagnostics");
        Console.WriteLine("PASS: optional realtime diagnostics and rate limit");
    }
    static async Task Run(string server,string id,string token,bool service,Action wake,bool relay,CancellationToken ct,SignalDiagnostics diagnostics,string? tlsPin){
        var delay=2;
        while(!ct.IsCancellationRequested){
            try{
                await using var hub=new HubConnectionBuilder().WithUrl(server.TrimEnd('/')+DeviceOpsDefaults.Protocol.Hub,o=>{o.Transports=HttpTransportType.WebSockets;o.SkipNegotiation=true;if(tlsPin!=null)o.WebSocketConfiguration=w=>w.RemoteCertificateValidationCallback=(_,cert,_,errors)=>{if(cert==null)return false;using var copy=new System.Security.Cryptography.X509Certificates.X509Certificate2(cert);return LocalTls.VerifyForOrigin(copy,errors,tlsPin,new Uri(server));};}).Build();
                var closed=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                hub.Closed+=_=>{closed.TrySetResult(true);return Task.CompletedTask;};
                using var handler=hub.On(DeviceOpsDefaults.Protocol.Job,()=>{if(!ct.IsCancellationRequested)diagnostics.Wake(wake);});
                using var startup=CancellationTokenSource.CreateLinkedTokenSource(ct);startup.CancelAfter(TimeSpan.FromSeconds(10));
                await hub.StartAsync(startup.Token);
                if(!(relay?await hub.InvokeAsync<bool>("SubscribeRelay",id,token,startup.Token):await hub.InvokeAsync<bool>("SubscribePc",id,token,service,startup.Token)))throw new InvalidOperationException("Subscription refused");
                delay=2;diagnostics.Wake(wake);
                await closed.Task.WaitAsync(ct);
                if(!ct.IsCancellationRequested)diagnostics.Report("realtime-unavailable",Environment.TickCount64);
            }catch(OperationCanceledException) when(ct.IsCancellationRequested){break;}
            catch(Exception){if(!ct.IsCancellationRequested)diagnostics.Report("realtime-unavailable",Environment.TickCount64);/* Keep HTTP polling. */}
            try{await Task.Delay(TimeSpan.FromSeconds(delay+Random.Shared.Next(0,3)),ct);}catch(OperationCanceledException){break;}
            delay=Math.Min(delay*2,60);
        }
    }
    public async ValueTask DisposeAsync(){stop.Cancel();try{await loop;}finally{stop.Dispose();}}
}
