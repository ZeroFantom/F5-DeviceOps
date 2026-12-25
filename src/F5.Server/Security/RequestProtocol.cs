using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using F5.Shared;

/// <summary>Единые правила чтения заголовков и классификации запросов агента.</summary>
internal static class RequestProtocol
{
    /// <summary>Возвращает только значение Bearer, пустая строка означает отсутствие токена.</summary>
    internal static string Bearer(HttpContext c)
    {
        var h = c.Request.Headers.Authorization.ToString();
        return h.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? h[7..] : "";
    }

    /// <summary>Разрешает локальную заявку лишь для команд из ограниченного каталога.</summary>
    internal static bool LocalKind(
        string? kind) => kind != null && !Store.ManagedCommand(kind) && kind != MaintenanceJobs.PreparationRecheck && !MaintenanceJobs.GameNetwork(kind) &&
            !MaintenanceJobs.UsbReconnect(kind) && !MaintenanceJobs.KeyboardSupport(kind) &&
            !MaintenanceJobs.Servicing(kind) && !MaintenanceJobs.PackageStage(kind) && !MaintenanceJobs.NetworkFix(kind) &&
            !MaintenanceJobs.NetworkStop(kind) && kind != CommandId.RestartFirmware && MaintenanceJobs.Privileged(kind) &&
            MaintenanceJobs.Valid(kind, null);
}
