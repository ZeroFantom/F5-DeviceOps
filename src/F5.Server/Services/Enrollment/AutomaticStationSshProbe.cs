using F5.Shared;

// Drain only persisted initial-install candidates. No scanning, no retry after a claim,
// no work for recheck-only reports or historical stations without a pending initial attempt.
internal sealed class AutomaticStationSshProbe(Database db,Store store,BootstrapEnrollment bootstrap,string dataDir,ILogger<AutomaticStationSshProbe> log,InitializationGate initializationGate):BackgroundService {
    protected override async Task ExecuteAsync(CancellationToken stoppingToken){
        if(!OperatingSystem.IsWindows())return;
        await initializationGate.WaitReady(stoppingToken);
        while(!stoppingToken.IsCancellationRequested){
            try{
                var pending=StationSshTrust.Pending(db,DateTimeOffset.UtcNow);
                if(pending.Length!=0&&bootstrap.RemoteDefaults() is {} policy){
                    var stations=store.Views();
                    var next=pending.FirstOrDefault(row=>StationSshTrust.AutoEligible(row,policy.Ssh,DateTimeOffset.UtcNow)&&
                        stations.Any(a=>a.Id==row.Id&&a.ServiceOnline&&a.Club.Equals(policy.Club,StringComparison.OrdinalIgnoreCase))&&
                        SshManagement.OnLink(row.Ip));
                    if(next!=null){
                        // No Store or database lock is held during the fixed read-only SSH probe.
                        SshProfile? CurrentPolicy(){
                            var active=bootstrap.RemoteDefaults();
                            return initializationGate.Ready&&active!=null&&store.Views().Any(a=>a.Id==next.Id&&a.ServiceOnline&&a.Club.Equals(active.Club,StringComparison.OrdinalIgnoreCase))?active.Ssh:null;
                        }
                        await StationSshTrust.Check(db,dataDir,next.Id,CurrentPolicy,stoppingToken,automatic:true);
                    }
                }
            }catch(OperationCanceledException) when(stoppingToken.IsCancellationRequested){break;}
            catch(Exception e){log.LogWarning("Automatic initial SSH verification unavailable: {Kind}",e.GetType().Name);}
            try{await Task.Delay(TimeSpan.FromSeconds(5),stoppingToken);}
            catch(OperationCanceledException) when(stoppingToken.IsCancellationRequested){break;}
        }
    }
}
