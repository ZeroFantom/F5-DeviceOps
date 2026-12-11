using F5.Shared;

/// <summary>Свидетельства производительности выбранной игры и станции; не диагноз причины.</summary>
internal static class AdminAiPerformance {
    internal sealed record Metric(double? Average,double? Peak,long Samples);
    internal sealed record Frames(long Samples,double? Fps,double? Low1Fps,double? Low01Fps,double? MeanFrameMs,double? MeanP99Ms,long RecentSamples,long BaselineSamples,double? FpsChangePercent,double? Low1ChangePercent,string Status);
    internal sealed record CurrentHardware(DateTimeOffset? At,bool Fresh,double? CpuPercent,double? GpuMaxPercent,double? RamUsedPercent);
    internal sealed record CurrentNetwork(DateTimeOffset? At,bool Fresh,double? DownloadMbps,double? UploadMbps);
    internal sealed record Context(int Schema,DateTimeOffset At,string Game,DateTimeOffset From,DateTimeOffset RecentFrom,int MinimumSamples,
        Frames FrameMetrics,Metric CpuPercent,Metric GpuPercent,Metric RamBytes,CurrentHardware Hardware,CurrentNetwork Network,string[] Limitations);
    static double? Percent(double? v)=>v is double x&&double.IsFinite(x)&&x>=0&&x<=100?x:null;
    static double? Nonnegative(double? v)=>v is double x&&double.IsFinite(x)&&x>=0?x:null;
    static Metric Aggregate(IEnumerable<(double? Average,double? Peak,long Count)> data){
        var rows=data.Where(x=>x.Count>0&&Nonnegative(x.Average)!=null&&Nonnegative(x.Peak)!=null).ToArray();
        var count=rows.Sum(x=>x.Count);
        return new(count>0?rows.Sum(x=>x.Average!.Value*x.Count)/count:null,count>0?rows.Max(x=>x.Peak):null,count);
    }
    internal static Context Build(AgentView pc,string game,ClubAnalytics.PerformanceComparison comparison,ClubAnalytics.HourlyUsage[] hourly,
        HardwareReading? hardware,NetworkTrafficStore.Station network,DateTimeOffset now){
        var frame=comparison.Stations.Single();
        bool hwFresh=pc.ServiceOnline&&hardware?.At is {} at&&at<=now&&now-at<=TimeSpan.FromMinutes(3);
        var sample=hwFresh?hardware!.Sample:null;
        var gpu=sample?.Gpus.Select(x=>Percent(x.Load)).Where(x=>x.HasValue).DefaultIfEmpty().Max();
        double? ram=sample?.RamTotal is long total&&total>0&&sample.RamFree is long free&&free>=0&&free<=total?100.0*(total-free)/total:null;
        bool netFresh=pc.ServiceOnline&&network.Fresh&&network.Latest?.At is {} stamp&&stamp<=now&&now-stamp<=TimeSpan.FromSeconds(45);
        var net=netFresh?network.Latest!.Sample:null;
        return new(1,now,game,comparison.From,comparison.RecentFrom,comparison.MinimumSamples,
            new(frame.Samples,frame.Fps,frame.Low1Fps,frame.Low01Fps,frame.MeanFrameMs,frame.MeanP99Ms,frame.RecentSamples,frame.BaselineSamples,frame.FpsChangePercent,frame.Low1ChangePercent,frame.Status),
            Aggregate(hourly.Select(x=>(Percent(x.AverageCpuPercent),Percent(x.PeakCpuPercent),x.CpuSamples))),
            Aggregate(hourly.Select(x=>(Percent(x.Graphics?.AverageGpuPercent),Percent(x.Graphics?.PeakGpuPercent),x.Graphics?.GpuSamples??0))),
            Aggregate(hourly.Select(x=>(x.AverageRamBytes,(double?)x.PeakRamBytes,x.RamSamples))),
            new(hardware?.At,hwFresh,Percent(sample?.CpuLoad),gpu,ram),
            new(network.Latest?.At,netFresh,Nonnegative(net?.DownloadMbps),Nonnegative(net?.UploadMbps)),
            ["FPS: среднее по сохранённым замерам, не непрерывное измерение. Сравнение последних 6 часов с предыдущими 18 часами не контролирует настройки, карты или нагрузку.",
             "Ресурсы игры агрегированы по 24 UTC-часовым корзинам, включая текущую неполную; они не синхронизированы с конкретным замером FPS.",
             "Текущая нагрузка относится ко всей станции и может не совпадать с игровой сессией. Трафик не является измерением задержки, потерь пакетов или качества соединения.",
             "Недостаток данных не означает нормальную производительность; совпадение признаков не доказывает причину."]);
    }
    internal static void SelfTest(){
        var now=DateTimeOffset.UtcNow;
        var pc=new AgentView("a","secret-name","secret-club",now,null,[],true,false);
        var comparison=new ClubAnalytics.PerformanceComparison(now.AddHours(-24),now.AddHours(-6),now,5,
            [new("a","secret-name",0,null,null,null,null,null,0,0,null,null,null,null,null,null,"no-data")]);
        var network=new NetworkTrafficStore.Station("a","secret-name",true,new(now,"secret-ip",new([],20,10,[],"estimated")),[],null,null);
        var result=Build(pc,"Counter-Strike 2",comparison,[],null,network,now);
        if(result.FrameMetrics.Status!="no-data"||result.CpuPercent.Average!=null||result.Hardware.Fresh||result.Network.Fresh||
            result.Network.DownloadMbps!=null||System.Text.Json.JsonSerializer.Serialize(result).Contains("secret"))
            throw new InvalidOperationException("Admin AI performance missing data or disclosure");
        var weighted=Aggregate([(10,20,1),(40,60,3)]);
        if(weighted!=new Metric(32.5,60,4))throw new InvalidOperationException("Admin AI weighted resource metric");
    }
}
