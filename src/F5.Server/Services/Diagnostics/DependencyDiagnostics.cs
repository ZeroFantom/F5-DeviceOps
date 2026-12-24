using Microsoft.Extensions.Logging.Abstractions;

/// <summary>Ограниченная по частоте диагностика известных отказов необязательных подсистем.</summary>
/// <remarks>Не принимает IP, URL, токены, содержимое запросов или произвольный контекст.
/// Не повторяет операции и не пишет в базу синхронно.</remarks>
internal sealed class DependencyDiagnostics(ILogger logger, Action<string,string,string> persist, Func<long>? clock=null)
{
    internal enum Failure { Analytics, NasVerify, NasStream, NasNetwork, NasAccess, NasConflict, GeoLookup, Realtime, DatabaseMaintenance }
    private sealed record Rule(string Code,string Context);
    private static Rule RuleFor(Failure failure)=>failure switch
    {
        Failure.Analytics=>new("ANALYTICS_WRITE_FAILED","usage-analytics"),
        Failure.NasVerify=>new("NAS_VERIFY_FAILED","model-cache-verify"),
        Failure.NasStream=>new("NAS_STREAM_FAILED","model-cache-transfer"),
        Failure.NasNetwork=>new("NAS_NETWORK_FAILED","storage-network"),
        Failure.NasAccess=>new("NAS_ACCESS_REJECTED","storage-access"),
        Failure.NasConflict=>new("NAS_SESSION_CONFLICT","storage-session"),
        Failure.GeoLookup=>new("GEO_LOOKUP_FAILED","network-geolocation"),
        Failure.Realtime=>new("REALTIME_DISPATCH_FAILED","signalr-dispatch"),
        Failure.DatabaseMaintenance=>new("DATABASE_MAINTENANCE_FAILED","database-maintenance"),
        _=>throw new ArgumentOutOfRangeException(nameof(failure))
    };
    private readonly object gate=new();
    private readonly Dictionary<Failure,long> last=new();
    private long suppressed;
    /// <summary>Число подавленных повторных предупреждений с запуска процесса.</summary>
    internal long Suppressed=>Interlocked.Read(ref suppressed);
    /// <summary>Регистрирует фиксированный код и тип исключения не чаще одного раза в минуту для каждой подсистемы.</summary>
    internal void Report(Failure failure,Exception? exception=null)
    {
        var rule=RuleFor(failure);
        var now=clock?.Invoke()??Environment.TickCount64;
        lock(gate)
        {
            if(last.TryGetValue(failure,out var previous)&&now-previous<60000)
            {Interlocked.Increment(ref suppressed);return;}
            last[failure]=now;
        }
        logger.LogWarning("Dependency failure: {Code} {Context} {ExceptionType}",rule.Code,rule.Context,exception?.GetType().Name??"none");
        persist(rule.Code,"server",rule.Context);
    }
    /// <summary>Проверяет независимые лимиты, восстановление после интервала и отсутствие секретов в записи.</summary>
    internal static void SelfTest()
    {
        long now=0;
        var entries=new List<(string,string,string)>();
        var monitor=new DependencyDiagnostics(NullLogger.Instance,(a,b,c)=>entries.Add((a,b,c)),()=>now);
        monitor.Report(Failure.Analytics,new IOException("synthetic-secret"));
        monitor.Report(Failure.Analytics,new IOException("synthetic-secret"));
        monitor.Report(Failure.NasStream);
        if(entries.Count!=2||monitor.Suppressed!=1||entries.Any(x=>x.ToString().Contains("synthetic-secret",StringComparison.Ordinal)))
            throw new InvalidOperationException("Dependency diagnostic throttling failed");
        now=60000;monitor.Report(Failure.Analytics);
        if(entries.Count!=3||entries[2].Item1!="ANALYTICS_WRITE_FAILED")throw new InvalidOperationException("Dependency diagnostic recovery failed");
    }
}
