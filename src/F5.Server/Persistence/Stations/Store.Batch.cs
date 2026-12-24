using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using System.Security.Cryptography;
using F5.Shared;

sealed partial class Store
{
    /// <summary>Обрабатывает каждый уникальный идентификатор отдельно и сохраняет индивидуальный результат.</summary>
    public object[] Batch(BatchJob req, string? origin = null, string? actor = null)
    {
        lock (gate)
        {
            return req.AgentIds.Distinct().Select(id => BatchOne(id, req, origin, actor)).ToArray();
        }
    }

    /// <summary>Проверяет один ПК под общей блокировкой пакета без изменения порядка проверок.</summary>
    object BatchOne(string id, BatchJob req, string? origin, string? actor)
    {
        var a = FindStation(id);
        object Status(string status) => new
        {
            id,
            status,
            jobId = (string? )null
        };
        if (a == null)
            return Status("not-found");
        if (GameRecovery.Guide(req.Kind) != null)
            return Status("not-ready");
        if (req.Kind == CommandId.UpdateSteam)
            return Status("not-ready");
        if (req.WaitForDesktop)
        {
            if (origin != F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin || !MaintenanceJobs.ConfirmedDesktopWait(req))
                return Status("not-ready");
            if (DesktopWaitBlock(a) is { } block)
                return Status(block);
        }

        if (req.ConfirmNvidiaAppTerms && (origin != F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin || !MaintenanceJobs.ConfirmedNvidiaAppTerms(req)))
            return Status("not-ready");
        if (req.ConfirmNvidiaBundle && (origin != F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin || req.Kind != CommandId.UpdateNvidiaDriver ||
            !req.ConfirmInstallation))
            return Status("not-ready");
        if (req.ConfirmGHubBeforeMouse && (origin != F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin || req.Kind != CommandId.RgbMouse ||
            !req.ConfirmInstallation || !MaintenanceJobs.Valid(req.Kind, req.Color)))
            return Status("not-ready");
        var usb = MaintenanceJobs.UsbReconnect(req.Kind) || MaintenanceJobs.KeyboardSupport(req.Kind);
        if (MaintenanceJobs.KeyboardLight(req.Kind) && (!MaintenanceJobs.KeyboardLightOrigin(req.Kind, origin) ||
            !MaintenanceJobs.KeyboardLightRequest(req)))
            return Status("not-ready");
        if (usb && (origin != F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin || !(MaintenanceJobs.ConfirmedUsbReconnect(req) ||
            MaintenanceJobs.ConfirmedKeyboardSupport(req))))
            return Status("not-ready");
        if (MaintenanceJobs.NetworkStop(req.Kind) && (!req.ConfirmNetwork || origin != F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin))
            return Status("not-ready");
        if ((req.Kind == RgbSdkProvisioning.Command || req.Kind == MaintenanceJobs.Faceit) && (origin != F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin ||
            !req.ConfirmInstallation || req.AgentIds.Length != 1))
            return Status("not-ready");
        if (DesktopApps.Valid(req.Kind) && (req.AgentIds.Length != 1 ||
            DesktopApps.Network(req.Kind) && !req.ConfirmNetwork || DesktopApps.Upgrade(req.Kind) && !req.ConfirmInstallation))
            return Status("not-ready");
        if (LauncherWorkflow.FromKind(req.Kind) != null && (origin != F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin || !req.ConfirmInstallation ||
            req.AgentIds.Length != 1 || !LauncherPilotAllowed(a, req.Kind)))
            return Status("not-ready");
        a = ExpiredCopy(a);
        if (MaintenanceCommandCatalog.Find(req.Kind) is { } descriptor && req.AgentIds.Length > descriptor.MaxTargets)
            return Status("not-ready");
        if (MaintenanceJobs.Servicing(req.Kind) && (!req.ConfirmServicing || req.AgentIds.Length != 1))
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
            req.WaitForDesktop);
        return (object)new
        {
            id,
            status = j?.State ?? "not-found",
            jobId = j?.State == "queued" ? j.Id : null
        };
    }
}
