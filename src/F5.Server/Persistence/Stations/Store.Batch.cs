using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using System.Text.Json.Serialization;
using static F5.Shared.DeviceOpsDefaults.Server;
using F5.Shared;

/// <summary>Состояние одной заявки. Идентификатор задания выдаётся только после его записи в очередь.</summary>
sealed record MaintenanceReceipt(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("jobId")] string? JobId = null);

sealed partial class Store
{
    /// <summary>Изолирует ошибки станций. Проверка занятости и запись задания атомарны в пределах одного ПК.</summary>
    public MaintenanceReceipt[] Batch(BatchJob req, string? origin = null, string? actor = null,
        Func<string, bool>? applyingRelease = null)
    {
        var rows = new List<MaintenanceReceipt>();
        foreach (var id in req.AgentIds.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                if (applyingRelease?.Invoke(id) == true)
                {
                    rows.Add(new(id, "release-applying"));
                    continue;
                }

                lock (gate)
                    rows.Add(BatchOne(id, req, origin, actor));
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
                Microsoft.Data.Sqlite.SqliteException or System.Text.Json.JsonException)
            {
                Console.Error.WriteLine($"Batch {req.Kind} / {id}: {ex.GetType().Name}");
                rows.Add(new(id, "queue-failed"));
            }
        }
        return rows.ToArray();
    }

    /// <summary>Выделяет команды управления приложениями, доступные только через подтверждаемую операцию панели.</summary>
    internal static bool ManagedCommand(string? kind) =>
        kind is LangameLaunch.Command or RobloxLaunch.Command || ManagedApplications.Open(kind) != null || ManagedApplications.Close(kind) != null;

    /// <summary>Требует согласия на конкретное действие и исключает чужие аргументы, включая поля вне схемы.</summary>
    internal static bool ManagedRequest(BatchJob req) => ManagedCommand(req.Kind) &&
        req.ConfirmServicing == (req.Kind == LangameLaunch.Command || ManagedApplications.Close(req.Kind) != null) &&
        req.ConfirmInstallation == (req.Kind == RobloxLaunch.Command) &&
        req is { ElfStations: null, ConfirmNetwork: false, ConfirmRestart: false, WaitForDesktop: false,
            BrowserChanges: null, Color: null, RestartReason: null, UrgentRestart: false, SilentRestart: false,
            ConfirmGHubBeforeMouse: false, ConfirmNvidiaAppTerms: false, ConfirmNvidiaBundle: false,
            Extra: null or { Count: 0 } };

    /// <summary>Проверяет рабочий стол, доступность исполнителей и версию перед выдачей клиентской команды.</summary>
    static string? ManagedBlock(AgentRecord station, string kind)
    {
        if (LinuxStation(station) || !ServiceOnline(station) || station.ServiceVersion != ReleaseVersion.Current)
            return "old-service";
        if (station.LastSeen is not { } last || DateTimeOffset.UtcNow - last >= TimeSpan.FromSeconds(45))
            return "offline";
        if (kind is RobloxLaunch.Command or LangameLaunch.Command)
        {
            if (station.Snapshot?.AgentVersion != ReleaseVersion.Current) return "old-agent";
            if (!station.DesktopAppsReady || station.AppsStatus != "ready") return "not-ready";
            if (kind == RobloxLaunch.Command)
                return station.RemoteCommands && station.Snapshot is { Elevated: false } ? null : "not-ready";
            // A timed-out UIA invocation may still have allocated a club account.
            if (station.Jobs.Any(job => job.Kind == kind && job.State is not ("queued" or "delivered") &&
                DateTimeOffset.UtcNow - job.Updated < TimeSpan.FromMinutes(2))) return "busy";
        }
        if (ManagedApplications.Open(kind) != null && station.Snapshot?.AgentVersion != ReleaseVersion.Current)
            return "old-agent";
        if (!station.LauncherOpenReady && !station.DesktopAppsReady ||
            ManagedApplications.Close(kind) != null && station.AppsStatus is not ("ready" or "shell"))
            return "not-ready";
        return null;
    }

    /// <summary>Проверяет возможности и согласия для одного ПК перед передачей в штатную очередь.</summary>
    MaintenanceReceipt BatchOne(string id, BatchJob req, string? origin, string? actor)
    {
        var a = FindStation(id);
        MaintenanceReceipt Status(string status) => new(id, status);
        if (a == null)
            return Status("not-found");
        if (RetiredOrigin(origin) || GameRecovery.Guide(req.Kind) != null)
            return Status("not-ready");
        if (req.Kind == CommandId.UpdateSteam)
            return Status("not-ready");
        if (req.WaitForDesktop)
        {
            if (origin != AdminJobOrigin || !MaintenanceJobs.ConfirmedDesktopWait(req))
                return Status("not-ready");
            if (DesktopWaitBlock(a) is { } block)
                return Status(block);
        }

        if (req.ConfirmNvidiaAppTerms && (origin != AdminJobOrigin || !MaintenanceJobs.ConfirmedNvidiaAppTerms(req)))
            return Status("not-ready");
        if (req.ConfirmNvidiaBundle && (origin != AdminJobOrigin || req.Kind != CommandId.UpdateNvidiaDriver ||
            !req.ConfirmInstallation))
            return Status("not-ready");
        if (req.ConfirmGHubBeforeMouse && (origin != AdminJobOrigin || req.Kind != CommandId.RgbMouse ||
            !req.ConfirmInstallation || !MaintenanceJobs.Valid(req.Kind, req.Color)))
            return Status("not-ready");
        var usb = MaintenanceJobs.UsbReconnect(req.Kind) || MaintenanceJobs.KeyboardSupport(req.Kind);
        if (MaintenanceJobs.KeyboardLight(req.Kind) && (!MaintenanceJobs.KeyboardLightOrigin(req.Kind, origin) ||
            !MaintenanceJobs.KeyboardLightRequest(req)))
            return Status("not-ready");
        if (usb && (origin != AdminJobOrigin || !(MaintenanceJobs.ConfirmedUsbReconnect(req) ||
            MaintenanceJobs.ConfirmedKeyboardSupport(req))))
            return Status("not-ready");
        if (MaintenanceJobs.NetworkStop(req.Kind) && (!req.ConfirmNetwork || origin != AdminJobOrigin))
            return Status("not-ready");
        if ((req.Kind == RgbSdkProvisioning.Command || req.Kind == MaintenanceJobs.Faceit) && (origin != AdminJobOrigin ||
            !req.ConfirmInstallation))
            return Status("not-ready");
        if (DesktopApps.Valid(req.Kind) && (origin != AdminJobOrigin ||
            DesktopApps.Network(req.Kind) && !req.ConfirmNetwork || DesktopApps.Upgrade(req.Kind) && !req.ConfirmInstallation))
            return Status("not-ready");
        if (LauncherWorkflow.FromKind(req.Kind) != null && (origin != AdminJobOrigin || !req.ConfirmInstallation ||
            !LauncherPilotAllowed(a, req.Kind)))
            return Status("not-ready");
        a = ExpiredCopy(a);
        if (MaintenanceCommandCatalog.Find(req.Kind) is { } descriptor && req.AgentIds.Length > descriptor.MaxTargets)
            return Status("not-ready");
        if (MaintenanceJobs.Servicing(req.Kind) && !req.ConfirmServicing)
            return Status("not-ready");
        var managed = ManagedCommand(req.Kind);
        if (managed && (origin != AdminJobOrigin || !ManagedRequest(req)))
            return Status("not-ready");
        if (a.Jobs.Any(j => j.State is "queued" or "delivered"))
            return Status("busy");
        if (MaintenanceJobs.Privileged(req.Kind))
        {
            if (!ServiceOnline(a))
                return Status("service-offline");
            if (MaintenanceJobs.Fix(req.Kind) && !a.FixesReady)
                return Status("old-service");
            if (MaintenanceJobs.GameNetwork(req.Kind) && !a.GameNetworkReady)
                return Status("old-service");
            if (MaintenanceJobs.BootHealth(req.Kind) && !a.BootHealthReady)
                return Status("old-service");
            if (MaintenanceJobs.StorageHealth(req.Kind) && !a.StorageHealthReady)
                return Status("old-service");
            if (MaintenanceJobs.Servicing(req.Kind) && !a.WindowsServicingReady)
                return Status("old-service");
            if (MaintenanceJobs.WindowsHealth(req.Kind) && !a.WindowsHealthReady)
                return Status("old-service");
            if (MaintenanceJobs.PackageStage(req.Kind) && !a.ZapretStageReady)
                return Status("old-service");
            if (MaintenanceJobs.ZapretNetworkFix(req.Kind) && !a.ApexNetworkReady)
                return Status("network-profile-not-ready");
            if (MaintenanceJobs.WarpFix(req.Kind) && !a.WarpFallbackReady)
                return Status("warp-profile-not-ready");
            if (req.Kind == CommandId.UpdateSteam && !MaintenanceJobs.SupportsSteamUpdate(a.ServiceVersion))
                return Status("old-service");
            if (MaintenanceJobs.Restart(req.Kind) && !MaintenanceJobs.SupportsRestart(a.ServiceVersion))
                return Status("old-service");
            if (req.Kind == CommandId.RestartFirmware && !a.FirmwareRestartReady)
                return Status("firmware-unavailable");
            if (req.Kind == CommandId.UpdateSoftwareScan && !MaintenanceJobs.SupportsSoftwareRefresh(a.ServiceVersion))
                return Status("old-service");
            if (req.Kind.StartsWith("update-") && !ReleaseVersion.ServiceCompatible(a.ServiceVersion))
                return Status("old-service");
            if (MaintenanceJobs.NeedsAutomation(req.Kind) && !CanAutomate(a) && !(req.WaitForDesktop &&
                a.AutomationStatus == "occupied"))
                return Status("automation-not-ready");
        }
        else
        {
            if (a.LastSeen is not { } t || DateTimeOffset.UtcNow - t >= TimeSpan.FromSeconds(45))
                return Status("offline");
            if (req.Kind.StartsWith("rgb-"))
            {
                if (a.Snapshot?.AgentVersion != "0.3.0" && !DeviceTests.Supports(a.Snapshot?.AgentVersion))
                    return Status("old-agent");
                if (!PolicyRgbReady(a))
                    return Status("not-ready");
            }
        }

        var j = QueueCore(
            id,
            req.Kind,
            req.Color,
            origin,
            actor,
            req.UrgentRestart,
            req.RestartReason,
            req.SilentRestart,
            req.BrowserChanges,
            usb,
            req.ConfirmNvidiaBundle,
            req.ConfirmGHubBeforeMouse,
            req.ConfirmNvidiaAppTerms,
            req.WaitForDesktop,
            managedConfirmed: managed,
            elfInstance: req.ElfStations?.GetValueOrDefault(id));
        return new(id, j?.State ?? "not-found", j?.State == "queued" ? j.Id : null);
    }
}
