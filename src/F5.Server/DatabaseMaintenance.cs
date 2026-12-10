sealed class DatabaseMaintenance(Database database,DependencyDiagnostics diagnostics):BackgroundService {
    protected override async Task ExecuteAsync(CancellationToken stoppingToken){
        using var timer=new PeriodicTimer(TimeSpan.FromMinutes(15));
        while(await timer.WaitForNextTickAsync(stoppingToken)){
            try{using var c=database.Open();using(var t=c.BeginTransaction()){
                var now=DateTimeOffset.UtcNow;
                OperationTracker.Prune(c,t,now);GuestTickets.Prune(c,t,now);DiagnosticStore.Prune(c,t,now);
                Database.Execute(c,t,"DELETE FROM hardware_points WHERE at<$cut",("$cut",Database.Time(now.AddHours(-24))));
                Database.Execute(c,t,"DELETE FROM events WHERE received<$cut",("$cut",Database.Time(now.AddDays(-7))));
                Database.Execute(c,t,"DELETE FROM analytics_network_points WHERE at<$cut",("$cut",Database.Time(now.AddHours(-4))));
                var day=now.ToUnixTimeSeconds()/86400-89;Database.Execute(c,t,"DELETE FROM analytics_usage WHERE day<$d",("$d",day));Database.Execute(c,t,"DELETE FROM analytics_traffic WHERE day<$d",("$d",day));Database.Execute(c,t,"DELETE FROM analytics_resources WHERE day<$d",("$d",day));Database.Execute(c,t,"DELETE FROM analytics_cs2_maps WHERE day<$d",("$d",day));Database.Execute(c,t,"DELETE FROM analytics_dota WHERE day<$d",("$d",day));Database.Execute(c,t,"DELETE FROM analytics_sessions WHERE seen<$cut",("$cut",Database.Time(now.AddDays(-90))));Database.Execute(c,t,"DELETE FROM analytics_frames WHERE at<$cut",("$cut",Database.Time(now.AddDays(-30))));Database.Execute(c,t,"DELETE FROM analytics_hourly WHERE hour<$h",("$h",now.ToUnixTimeSeconds()/3600-719));Database.Execute(c,t,"DELETE FROM analytics_graphics WHERE (kind=0 AND bucket<$d) OR (kind=1 AND bucket<$h)",("$d",day),("$h",now.ToUnixTimeSeconds()/3600-719));t.Commit();}
                using var cmd=Database.Command(c,null,"PRAGMA wal_checkpoint(PASSIVE)");using var r=cmd.ExecuteReader();while(r.Read()){};
            }catch(Exception e){diagnostics.Report(DependencyDiagnostics.Failure.DatabaseMaintenance,e);}
        }
    }
}
