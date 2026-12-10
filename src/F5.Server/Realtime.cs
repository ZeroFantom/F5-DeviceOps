using System.Collections.Concurrent;
using Microsoft.AspNetCore.SignalR;

// Notifications carry no jobs, credentials or inventory. REST remains authoritative.
sealed class RealtimeSignals(Store store, string adminKey,AdminSessions? sessions=null) {
    /// <summary>Проверяет браузерную административную сессию без передачи ключа в уведомлении.</summary>
    internal AdminSessions.Entry? Session(HttpContext? ctx,string? token)=>ctx!=null&&token!=null&&token.StartsWith("f5-session:",StringComparison.Ordinal)?sessions?.Find(ctx,token):null;
    public Store Store { get; } = store;
    public bool Admin(string? token) => token is {Length:>=32 and <=512} && Secrets.Match(token,Secrets.Hash(adminKey));
    public const string AdminGroup="f5-admin";
    public static string PcGroup(string id,bool service)=>$"f5-pc:{id}:{(service?"service":"agent")}";
    readonly ConcurrentDictionary<string,byte> wakes=new();
    sealed record PcSubscription(string Id,string Fingerprint,bool Service,Action Abort);
    readonly ConcurrentDictionary<string,PcSubscription> subscriptions=new(StringComparer.Ordinal);
    // Keep only the digest of the already authenticated token; never keep the raw token.
    internal bool Track(HubCallerContext context,string id,string token,bool service){
        var entry=new PcSubscription(id,Secrets.Hash(token),service,context.Abort);
        if(!subscriptions.TryAdd(context.ConnectionId,entry))return false;
        if(context.ConnectionAborted.IsCancellationRequested||!Store.AuthFingerprint(id,entry.Fingerprint,service)){
            Forget(context.ConnectionId);return false;
        }
        return true;
    }
    internal void Forget(string connectionId)=>subscriptions.TryRemove(connectionId,out _);
    /// <summary>Закрывает соединения удалённых станций и соединения с заменённым токеном.</summary>
    internal void Revalidate(){
        foreach(var pair in subscriptions)
            if(!Store.AuthFingerprint(pair.Value.Id,pair.Value.Fingerprint,pair.Value.Service)&&subscriptions.TryRemove(pair.Key,out var revoked))
                revoked.Abort();
    }
    int fleet,events;
    public void Fleet()=>Interlocked.Exchange(ref fleet,1);
    public void Events()=>Interlocked.Exchange(ref events,1);
    public void Wake(string id,bool service)=>wakes.TryAdd(PcGroup(id,service),0);
    public bool TakeFleet()=>Interlocked.Exchange(ref fleet,0)!=0;
    public bool TakeEvents()=>Interlocked.Exchange(ref events,0)!=0;
    public string[] TakeWakes()=>wakes.Keys.Where(k=>wakes.TryRemove(k,out _)).ToArray();
}
sealed class F5RealtimeHub(RealtimeSignals signals):Hub {
    /// <summary>Подписывает административное соединение после проверки ключа или сессии.</summary>
    public async Task<bool> SubscribeAdmin(string? token){
        var session=signals.Session(Context.GetHttpContext(),token);
        if(Context.Items.ContainsKey("role")||(!signals.Admin(token)&&session==null)){Context.Abort();return false;}
        if(session!=null){var context=Context;var reg=session.End.Token.Register(context.Abort);context.ConnectionAborted.Register(()=>reg.Dispose());}
        Context.Items["role"]="admin";
        await Groups.AddToGroupAsync(Context.ConnectionId,RealtimeSignals.AdminGroup,Context.ConnectionAborted);
        return true;
    }
    /// <summary>Подписывает доверенную службу на сигналы Agent и Service своей станции.</summary>
    public async Task<bool> SubscribeRelay(string id,string token){
        if(Context.Items.ContainsKey("role")||!Guid.TryParseExact(id,"N",out _)||token is not {Length:64}||!signals.Store.Auth(id,token,true)){Context.Abort();return false;}
        if(!signals.Track(Context,id,token,true)){Context.Abort();return false;}
        Context.Items["role"]="relay";
        await Groups.AddToGroupAsync(Context.ConnectionId,RealtimeSignals.PcGroup(id,true),Context.ConnectionAborted);
        await Groups.AddToGroupAsync(Context.ConnectionId,RealtimeSignals.PcGroup(id,false),Context.ConnectionAborted);
        return true;
    }
    /// <summary>Подписывает станцию только на сигналы её роли и идентификатора.</summary>
    public async Task<bool> SubscribePc(string id,string token,bool service){
        if(Context.Items.ContainsKey("role")||!Guid.TryParseExact(id,"N",out _)||token is not {Length:64}||!signals.Store.Auth(id,token,service)){Context.Abort();return false;}
        if(!signals.Track(Context,id,token,service)){Context.Abort();return false;}
        Context.Items["role"]="pc";
        await Groups.AddToGroupAsync(Context.ConnectionId,RealtimeSignals.PcGroup(id,service),Context.ConnectionAborted);
        return true;
    }
    public override Task OnDisconnectedAsync(Exception? exception){
        signals.Forget(Context.ConnectionId);
        return base.OnDisconnectedAsync(exception);
    }
}
sealed class RealtimeDispatch(RealtimeSignals signals,IHubContext<F5RealtimeHub> hub,DependencyDiagnostics diagnostics,InitializationGate? initializationGate=null):BackgroundService {
    protected override async Task ExecuteAsync(CancellationToken stoppingToken){
        if(initializationGate!=null)await initializationGate.WaitReady(stoppingToken);
        using var tick=new PeriodicTimer(TimeSpan.FromMilliseconds(500));
        var online="";var nextCheck=DateTimeOffset.MinValue;
        while(await tick.WaitForNextTickAsync(stoppingToken)){
            try {
                var wakes=signals.TakeWakes();
                // Recheck before dispatching wake hints and at least once per online-status cycle.
                if(wakes.Length!=0||DateTimeOffset.UtcNow>=nextCheck)signals.Revalidate();
                foreach(var group in wakes)await hub.Clients.Group(group).SendAsync("JobAvailable",stoppingToken);
                if(DateTimeOffset.UtcNow>=nextCheck){var current=signals.Store.OnlineSignature();if(current!=online){online=current;signals.Fleet();}nextCheck=DateTimeOffset.UtcNow.AddSeconds(5);}
                if(signals.TakeFleet())await hub.Clients.Group(RealtimeSignals.AdminGroup).SendAsync("FleetChanged",stoppingToken);
                if(signals.TakeEvents())await hub.Clients.Group(RealtimeSignals.AdminGroup).SendAsync("EventsChanged",stoppingToken);
            }catch(OperationCanceledException) when(stoppingToken.IsCancellationRequested){break;}
            catch(Exception e){diagnostics.Report(DependencyDiagnostics.Failure.Realtime,e);}
        }
    }
}
