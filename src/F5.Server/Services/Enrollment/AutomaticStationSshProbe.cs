using F5.Shared;

// Drain persisted first-install attempts and explicitly enabled, previously verified refreshes.
// A failed, cancelled or changed binding is never retried automatically.
internal sealed class AutomaticStationSshProbe(Database db,Store store,BootstrapEnrollment bootstrap,string dataDir,ILogger<AutomaticStationSshProbe> log,InitializationGate initializationGate,ReleasePersistenceGate persistence):BackgroundService {
    protected override async Task ExecuteAsync(CancellationToken stoppingToken){
        if(!OperatingSystem.IsWindows())return;
        await initializationGate.WaitReady(stoppingToken);
        while(!stoppingToken.IsCancellationRequested){
            try{
                if(bootstrap.RemoteDefaults() is {} policy){
                    var now=DateTimeOffset.UtcNow;
                    var onlineIds=store.Views()
                        .Where(s=>s.ServiceOnline && s.Club.Equals(policy.Club,StringComparison.OrdinalIgnoreCase))
                        .Select(s=>s.Id).ToHashSet(StringComparer.Ordinal);
                    var pending=StationSshTrust.Pending(db,now,policy.AutoRefreshSshLogin?policy.Ssh:null);
                    var next=pending.FirstOrDefault(row=>(StationSshTrust.AutoEligible(row,policy.Ssh,now)||
                        policy.AutoRefreshSshLogin&&StationSshTrust.RefreshEligible(row,policy.Ssh,now))&&
                        onlineIds.Contains(row.Id)&&
                        SshManagement.OnLink(row.Ip));
                    if(next!=null){
                        var refresh=next.LastProbe.HasValue&&!next.AutoPending;
                        // No Store/database lock held during the fixed read-only pinned probe.
                        SshProfile? CurrentPolicy(){
                            var active=bootstrap.RemoteDefaults();
                            return initializationGate.Ready&&active!=null&&(!refresh&&!next.AutoRequiresPolicy||active.AutoRefreshSshLogin)&&
                                SshManagement.OnLink(next.Ip)&&store.Views().Any(a=>a.Id==next.Id&&a.ServiceOnline&&a.Club.Equals(active.Club,StringComparison.OrdinalIgnoreCase))?active.Ssh:null;
                        }
                        using var cancellation=CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                        async Task Watch(){
                            try{while(!cancellation.IsCancellationRequested){await Task.Delay(TimeSpan.FromSeconds(2),cancellation.Token);
                                if(CurrentPolicy() is not {} p||p.PublicKey!=next.ServerPublicKey||p.AdminUser!=next.AdminUser||!StationSshTrust.StillCurrent(db,next,DateTimeOffset.UtcNow)){await cancellation.CancelAsync();break;}}}
                            catch(OperationCanceledException) when(cancellation.IsCancellationRequested){}
                            catch{await cancellation.CancelAsync();}
                        }
                        var watch=Watch();
                        try{
                            var result=await StationSshTrust.Check(db,dataDir,next.Id,CurrentPolicy,cancellation.Token,
                                automatic:true,refresh:refresh,expected:next,corroborate:persistence.ObserveSsh);
                            // The claim was consumed. Drain the next due station without a five-second idle interval.
                            if(result is IStatusCodeHttpResult {StatusCode:StatusCodes.Status200OK})continue;
                        }
                        catch(OperationCanceledException) when(cancellation.IsCancellationRequested&&!stoppingToken.IsCancellationRequested){}
                        finally{await cancellation.CancelAsync();await watch;}
                    }
                }
            }catch(OperationCanceledException) when(stoppingToken.IsCancellationRequested){break;}
            catch(Exception e){log.LogWarning("Automatic SSH verification unavailable: {Kind}",e.GetType().Name);}
            try{await Task.Delay(TimeSpan.FromSeconds(5),stoppingToken);}
            catch(OperationCanceledException) when(stoppingToken.IsCancellationRequested){break;}
        }
    }
}
