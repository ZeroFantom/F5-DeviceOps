using CommandId = F5.Shared.DeviceOpsDefaults.Commands;

namespace F5.Shared;

/// <summary>Фиксированные действия для клиентских программ. Пути, PID и аргументы по сети не принимаются.</summary>
public static class ManagedApplications
{
    const string OpenPrefix = "app-open-";
    const string ClosePrefix = "app-close-";

    /// <summary>Список команд открытия утилит. Для запуска игровых клиентов служит DesktopApps.</summary>
    public static IEnumerable<string> OpenKinds => [CommandId.AppOpenGhub, CommandId.AppOpenMsi, CommandId.AppOpenNvidiaApp];

    /// <summary>Команды закрытия пользовательских клиентов, для которых служба умеет проверить издателя и сеанс.</summary>
    public static IEnumerable<string> CloseKinds => [
        CommandId.AppCloseGhub, CommandId.AppCloseMsi, CommandId.AppCloseNvidiaApp, CommandId.AppCloseDiscord,
        ..LauncherWorkflow.Products.Select(product => ClosePrefix + product.Key)
    ];

    /// <summary>Возвращает только ключ известной утилиты, которую можно открыть через агента.</summary>
    public static string? Open(string? kind) => kind != null && kind.StartsWith(OpenPrefix, StringComparison.Ordinal) && OpenKinds.Contains(kind, StringComparer.Ordinal)
        ? kind[OpenPrefix.Length..] : null;

    /// <summary>Отбрасывает неизвестных клиентов и произвольные имена процессов.</summary>
    public static string? Close(string? kind) => kind != null && kind.StartsWith(ClosePrefix, StringComparison.Ordinal) && CloseKinds.Contains(kind, StringComparer.Ordinal)
        ? kind[ClosePrefix.Length..] : null;

    /// <summary>Проверяет полученное службой задание закрытия без дополнительных параметров и чужих согласий.</summary>
    public static bool Allowed(Job job) => Close(job.Kind) != null && Guid.TryParseExact(job.Id, "N", out _) &&
        job is { Origin: DeviceOpsDefaults.Server.AdminJobOrigin, Color: null, CancelRequested: false,
            BrowserChanges: null, MouseAfterGHub: null, RestartConsent: null, RestartReason: null, WaitForDesktop: false,
            ConfirmNvidiaAppTerms: false, ConfirmNvidiaBundle: false, GameMaintenanceWindowId: null,
            GameDeliveredAt: null, GameReview: null, GameUpdatePermitAt: null };
}
