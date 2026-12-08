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
        Context.Items["role"]="relay";
        await Groups.AddToGroupAsync(Context.ConnectionId,RealtimeSignals.PcGroup(id,true),Context.ConnectionAborted);
        await Groups.AddToGroupAsync(Context.ConnectionId,RealtimeSignals.PcGroup(id,false),Context.ConnectionAborted);
        return true;
    }
    /// <summary>Подписывает станцию только на сигналы её роли и идентификатора.</summary>
    public async Task<bool> SubscribePc(string id,string token,bool service){
        if(Context.Items.ContainsKey("role")||!Guid.TryParseExact(id,"N",out _)||token is not {Length:64}||!signals.Store.Auth(id,token,service)){Context.Abort();return false;}
        Context.Items["role"]="pc";
        await Groups.AddToGroupAsync(Context.ConnectionId,RealtimeSignals.PcGroup(id,service),Context.ConnectionAborted);
        return true;
    }
}
sealed class RealtimeDispatch(RealtimeSignals signals,IHubContext<F5RealtimeHub> hub,ILogger<RealtimeDispatch> log):BackgroundService {
    protected override async Task ExecuteAsync(CancellationToken stoppingToken){
        using var tick=new PeriodicTimer(TimeSpan.FromMilliseconds(500));
        var online="";var nextCheck=DateTimeOffset.MinValue;
        while(await tick.WaitForNextTickAsync(stoppingToken)){
            try {
                foreach(var group in signals.TakeWakes())await hub.Clients.Group(group).SendAsync("JobAvailable",stoppingToken);
                if(DateTimeOffset.UtcNow>=nextCheck){var current=signals.Store.OnlineSignature();if(current!=online){online=current;signals.Fleet();}nextCheck=DateTimeOffset.UtcNow.AddSeconds(5);}
                if(signals.TakeFleet())await hub.Clients.Group(RealtimeSignals.AdminGroup).SendAsync("FleetChanged",stoppingToken);
                if(signals.TakeEvents())await hub.Clients.Group(RealtimeSignals.AdminGroup).SendAsync("EventsChanged",stoppingToken);
            }catch(OperationCanceledException) when(stoppingToken.IsCancellationRequested){break;}
            catch(Exception e){log.LogWarning("Realtime notification failed: {Type}",e.GetType().Name);}
        }
    }
}
