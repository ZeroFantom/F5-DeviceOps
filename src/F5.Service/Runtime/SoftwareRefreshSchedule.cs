using System.Net;

/// <summary>
/// Расписание только фоновой описи. Пропущенный из-за обслуживания сбор остаётся
/// ожидающим. Сетевые сбои допускают две ранние попытки без повторения команд оператора.
/// </summary>
internal sealed class SoftwareRefreshSchedule
{
    internal static readonly TimeSpan Regular = TimeSpan.FromMinutes(30);
    internal static readonly TimeSpan Deferred = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan[] Retry = [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5)];
    private int failures;

    /// <summary>Отказ в доступе, ошибка контракта или локального сбора не ускоряют опрос.</summary>
    internal static bool Transient(Exception error) => error switch
    {
        OperationCanceledException or TimeoutException => true,
        HttpRequestException http => http.StatusCode is null or HttpStatusCode.RequestTimeout
            or HttpStatusCode.BadGateway or HttpStatusCode.GatewayTimeout
            or HttpStatusCode.ServiceUnavailable or HttpStatusCode.InternalServerError,
        _ => false
    };

    internal TimeSpan AfterFailure(Exception error)
    {
        if (Transient(error) && failures < Retry.Length) return Retry[failures++];
        return Reset();
    }

    internal TimeSpan Reset()
    {
        failures = 0;
        return Regular;
    }

    internal static void SelfTest()
    {
        var schedule = new SoftwareRefreshSchedule();
        var timeout = new TaskCanceledException();
        var offline = new HttpRequestException();
        var unavailable = new HttpRequestException(null, null, HttpStatusCode.ServiceUnavailable);
        if (schedule.AfterFailure(timeout) != Retry[0] || schedule.AfterFailure(offline) != Retry[1] ||
            schedule.AfterFailure(unavailable) != Regular || schedule.AfterFailure(unavailable) != Retry[0] ||
            schedule.Reset() != Regular || schedule.AfterFailure(timeout) != Retry[0])
            throw new InvalidOperationException("Background inventory recovery must be bounded and reset after success");
        foreach (var code in new[] { 400, 401, 403, 404, 409, 429 })
            if (schedule.AfterFailure(new HttpRequestException(null, null, (HttpStatusCode)code)) != Regular)
                throw new InvalidOperationException("No accelerated retry after a rejected inventory");
        if (schedule.AfterFailure(new InvalidDataException()) != Regular)
            throw new InvalidOperationException("No accelerated retry after a local inventory failure");
        Console.WriteLine("PASS: bounded background software inventory recovery and rejection handling");
    }
}
