using System.Security.Cryptography;
using F5.Shared;

sealed partial class Store
{
    // Configured once by the server before accepting requests. Missing policy fails closed.
    internal Func<string, string?>? GameMaintenanceWindow { get; set; }
    internal NetworkTrafficStore? NetworkTraffic { get; set; }

    /// <summary>Учитывает текущий регион станции при выдаче сетевой команды.</summary>
    internal bool ZapretAllowed(string id) => NetworkTraffic?.ZapretAllowed(id) == true;
    internal Func<string, string, bool>? TargetGameUpdateAllowed { get; set; }

    /// <summary>Проверяет разрешение на обновление именно выбранной игры.</summary>
    bool UpdateAllowed(
        AgentRecord a,
        string kind) => GameRecovery.UpdateGame(kind) == null ||
            a.Snapshot?.TargetGameUpdateReady == true && TargetGameUpdateAllowed?.Invoke(a.Id, kind) == true;
    /// <summary>Атомарно погашает одноразовое разрешение после повторной проверки станции и задания.</summary>
    internal bool ConsumeGameUpdatePermit(string id, string jobId, string? session, bool remote = false)
    {
        lock (gate)
        {
            var a = FindStation(id);
            if (a == null || (remote ? !a.RemoteCommands : !PinStatus(id, session).SessionValid || !a.PinProtection))
                return false;
            a = ExpiredCopy(a);
            var n = a.Jobs.FindIndex(j => j.Id == jobId);
            if (n < 0)
                return false;
            var job = a.Jobs[n];
            if (GameRecovery.UpdateGame(job.Kind) == null || job.State != "delivered" || job.CancelRequested ||
                job.Origin != F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin || job.GameUpdatePermitAt != null || !UpdateAllowed(a, job.Kind) ||
                !GameWindowValid(id, job) || a.Jobs.Any(j => j.Id != job.Id && j.State is ("queued" or "delivered")))
                return false;
            a = Copy(a);
            a.Jobs[n] = job with
            {
                GameUpdatePermitAt = DateTimeOffset.UtcNow
            };
            Save(a);
            Changed?.Invoke();
            return true;
        }
    }

    internal Func<string, string, bool>? LauncherClientPilotReady { get; set; }

    internal Func<string, bool>? RecordingActive;
    /// <summary>Проверяет готовность станции к записи пользовательского сценария.</summary>
    internal bool CanRecord(string id)
    {
        lock (gate)
        {
            var pc = FindStation(id);
            return pc != null && ServiceOnline(pc) && pc.AutomationStatus == "on-demand" && pc.LastSeen is { } t &&
                DateTimeOffset.UtcNow - t < TimeSpan.FromSeconds(45) && !ExpiredCopy(pc).Jobs.Any(j =>
                j.State is "queued" or "delivered");
        }
    }

    /// <summary>Учитывает постоянный и запускаемый по требованию режим автоматизации.</summary>
    static bool CanAutomate(AgentRecord a) => a.AutomationReady || a.AutomationStatus == "on-demand";
    /// <summary>Проверяет объявленную поддержку обновления лаунчера и допуск пилотной станции.</summary>
    bool LauncherPilotAllowed(
        AgentRecord a,
        string kind) => a.LauncherWorkflowReady && CanAutomate(a) && ServiceOnline(a) &&
            LauncherClientPilotReady?.Invoke(a.Id, kind) == true;
    /// <summary>Проверяет, что выданное окно обслуживания не сменилось за время ожидания.</summary>
    bool GameWindowValid(
        string id,
        Job job) => job.GameMaintenanceWindowId is { } window && GameMaintenanceWindow?.Invoke(id) == window;
    /// <summary>Находит неподтверждённое сотрудником восстановление игры.</summary>
    internal bool GameReviewPending(string id)
    {
        lock (gate)
        {
            var a = FindStation(id);
            return a == null || ExpiredCopy(a).Jobs.Any(GameRecoveryEvidence.NeedsReview);
        }
    }

    /// <summary>Выбирает историю восстановления конкретной станции.</summary>
    internal Job[]? GameRecoveryJobs(string id)
    {
        lock (gate)
        {
            var a = FindStation(id);
            if (a == null)
                return null;
            return ExpiredCopy(a).Jobs.Where(j =>
                GameRecovery.Guide(j.Kind) != null).OrderByDescending(GameRecoveryEvidence.NeedsReview).ThenByDescending(j => j.Created).Take(20).ToArray();
        }
    }

    /// <summary>Фиксирует решение сотрудника для завершённого задания без повторной выдачи команды.</summary>
    internal Job? ReviewGameRecovery(string id, string jobId, GameRecoveryReviewRequest req, string actor)
    {
        if (!GameRecoveryEvidence.Valid(req) || string.IsNullOrWhiteSpace(actor) || actor.Length > 128)
            return null;
        lock (gate)
        {
            var a = FindStation(id);
            if (a == null)
                return null;
            a = ExpiredCopy(a);
            var index = a.Jobs.FindIndex(j => j.Id == jobId);
            if (index < 0 || !GameRecoveryEvidence.CanReview(a.Jobs[index]))
                return null;
            a = Copy(a);
            var j = a.Jobs[index] with
            {
                GameReview = new(req.Outcome, req.Note.Trim(), actor, DateTimeOffset.UtcNow)
            };
            a.Jobs[index] = j;
            Save(a);
            Changed?.Invoke();
            return j;
        }
    }

    /// <summary>Объясняет, почему на выбранном ПК нельзя принять условия установки NVIDIA App.</summary>
    static string? NvidiaAppTermsBlock(AgentRecord a)
    {
        if (LinuxStation(a))
            return "not-ready";
        if (!ServiceOnline(a))
            return "service-offline";
        if (a.ServiceVersion != ReleaseVersion.Current)
            return "old-service";
        if (a.LastSeen is not { } seen || DateTimeOffset.UtcNow - seen >= TimeSpan.FromSeconds(45))
            return "offline";
        return a.Snapshot?.AgentVersion == ReleaseVersion.Current ? null : "old-agent";
    }
}
