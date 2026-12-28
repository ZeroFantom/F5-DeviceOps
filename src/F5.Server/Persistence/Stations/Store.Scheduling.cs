using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using System.Security.Cryptography;
using F5.Shared;

sealed partial class Store
{
    /// <summary>Ограничивает историю, сохраняя активные задания и ожидающие решения оператора.</summary>
    static void TrimJobs(List<Job> jobs)
    {
        while (jobs.Count > 100)
        {
            var index = jobs.FindIndex(j => j.State is not ("queued" or "delivered") && !GameRecoveryEvidence.NeedsReview(j));
            if (index < 0)
                break;
            jobs.RemoveAt(index);
        }
    }

    /// <summary>Находит задание инвентаризации, относящееся к указанной станции.</summary>
    internal Job? SoftwareScanJob(string id, string jobId)
    {
        lock (gate)
        {
            var a = FindStation(id);
            return a == null ? null : ExpiredCopy(a).Jobs.FirstOrDefault(j =>
                j.Id == jobId && j.Kind == CommandId.UpdateSoftwareScan);
        }
    }

    /// <summary>Ставит инвентаризацию в очередь с учётом уже активного сканирования.</summary>
    internal Job? QueueSoftwareScan(string id)
    {
        lock (gate)
        {
            var a = FindStation(id);
            if (a == null)
                return null;
            if (!ServiceOnline(a) || !MaintenanceJobs.SupportsSoftwareRefresh(a.ServiceVersion) ||
                !ReleaseVersion.ServiceCompatible(a.ServiceVersion))
                return new("", CommandId.UpdateSoftwareScan, DateTimeOffset.UtcNow, "old-service");
            return Queue(id, CommandId.UpdateSoftwareScan);
        }
    }

    /// <summary>Проверяет последний успешный фикс браузера перед постановкой его отката.</summary>
    /// <param name="id">ID станции.</param>
    /// <param name="backup">ID задания, создавшего резервную копию.</param>
    /// <returns>Новое задание, отказ с пустым ID либо null для неизвестной станции.</returns>
    public Job? QueueBrowserRollback(string id, string backup)
    {
        lock (gate)
        {
            var a = FindStation(id);
            if (a == null)
                return null;
            a = ExpiredCopy(a);
            Job Reject(string state) => new("", MaintenanceJobs.BrowserRollback, DateTimeOffset.UtcNow, state);
            if (PendingConflict(a, MaintenanceJobs.BrowserRollback) || a.Jobs.Any(j => j.State is "queued" or "delivered"))
                return Reject("busy");
            if (!ServiceOnline(a) || !a.FixesReady || !a.BrowserRollbackReady)
                return Reject("old-service");
            var last = a.Jobs.LastOrDefault(j => j.Kind == CommandId.FixBrowserPrivacy ||
                j.Kind == MaintenanceJobs.BrowserRollback || j.Kind.StartsWith("browser-", StringComparison.Ordinal));
            if (last?.Id != backup || last.Kind != CommandId.FixBrowserPrivacy || last.State != "completed")
                return Reject("not-ready");
            return Queue(id, MaintenanceJobs.BrowserRollback, backup);
        }
    }

    /// <summary>Проверяет свежесть сведений об активном контроллере SignalRGB.</summary>
    static bool SignalReady(
        Snapshot? s) => s?.Rgb is { } w && w.At <= DateTimeOffset.UtcNow.AddMinutes(1) &&
            DateTimeOffset.UtcNow - w.At <= TimeSpan.FromSeconds(90) && RgbControllers.Valid(w, DateTimeOffset.UtcNow) &&
            w.Processes.All(p => p.Key == "signalrgb" ? p.State == "observed" : p.State == "not-observed");
    /// <summary>Ставит разрешённое вызывающим кодом задание в очередь с проверками занятости и возможностей станции.</summary>
    /// <param name="id">ID станции.</param>
    /// <param name="kind">Проверенный вид задания; внешняя авторизация и валидация выполняются до вызова.</param>
    /// <param name="color">Дополнительный параметр поддерживаемой операции, в том числе цвет или ID резервной копии.</param>
    /// <param name="origin">Канал, откуда поступила команда.</param>
    /// <param name="actor">Идентификатор оператора для аудита.</param>
    /// <param name="urgentRestart">Запрошен срочный перезапуск.</param>
    /// <param name="restartReason">Причина перезапуска, указанная оператором.</param>
    /// <param name="silentRestart">Признак тихой перезагрузки.</param>
    /// <param name="browserChanges">Изменения режимов выбранных браузеров.</param>
    /// <returns>Новое задание, отказ с пустым ID либо null для неизвестной станции.</returns>
    public Job? Queue(
        string id,
        string kind,
        string? color = null,
        string? origin = null,
        string? actor = null,
        bool urgentRestart = false,
        string? restartReason = null,
        bool silentRestart = false,
        BrowserChange[]? browserChanges = null) =>
            QueueCore(id, kind, color, origin, actor, urgentRestart, restartReason, silentRestart, browserChanges, false);
    // Only Batch has the operator's confirmation and the complete target list.
    /// <summary>Проверяет возможности станции, формирует задание и уведомляет исполнителя только после записи.</summary>
    Job? QueueCore(
        string id,
        string kind,
        string? color,
        string? origin,
        string? actor,
        bool urgentRestart,
        string? restartReason,
        bool silentRestart,
        BrowserChange[]? browserChanges,
        bool usbConfirmed,
        bool confirmNvidiaBundle = false,
        bool confirmGHubBeforeMouse = false,
        bool confirmNvidiaAppTerms = false,
        bool waitForDesktop = false,
        bool managedConfirmed = false,
        string? elfInstance = null)
    {
        lock (gate)
        {
            var a = FindStation(id);
            if (a == null)
                return null;
            a = ExpiredCopy(a);
            if (RetiredOrigin(origin))
                return new("", kind, DateTimeOffset.UtcNow, "not-ready");
            if (PendingConflict(a, kind) || RecordingActive?.Invoke(id) == true)
                return new("", kind, DateTimeOffset.UtcNow, "busy");
            if (kind == BrowserModes.OverrideCommand && (origin != F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin || !ServiceOnline(a) ||
                !BrowserModes.CanOverride(a.BrowserModes, browserChanges)))
                return new("", kind, DateTimeOffset.UtcNow, "not-ready");
            if (confirmNvidiaAppTerms)
            {
                if (kind != CommandId.UpdateNvidiaApp || origin != F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin || color != null || urgentRestart ||
                    silentRestart || restartReason != null || browserChanges != null || usbConfirmed ||
                    confirmNvidiaBundle || confirmGHubBeforeMouse)
                    return new("", kind, DateTimeOffset.UtcNow, "not-ready");
                if (NvidiaAppTermsBlock(a) is { } block)
                    return new("", kind, DateTimeOffset.UtcNow, block);
            }

            if (MaintenanceJobs.UsbReconnect(kind) || MaintenanceJobs.KeyboardSupport(kind))
            {
                if (!usbConfirmed || origin != F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin || color != null || browserChanges != null || LinuxStation(a))
                    return new("", kind, DateTimeOffset.UtcNow, "not-ready");
                if (!ServiceOnline(a))
                    return new("", kind, DateTimeOffset.UtcNow, "service-offline");
                if (a.ServiceVersion != ReleaseVersion.Current)
                    return new("", kind, DateTimeOffset.UtcNow, "old-service");
                if (kind == MaintenanceJobs.KeyboardInstall &&
                    (!KeyboardReady(a, InstallKeyboard(a), elfInstance) || PolicyPending(a, k => k == kind)))
                    return new("", kind, DateTimeOffset.UtcNow, "not-ready");
            }

            if (GuestConnection.IsGuest(origin))
            {
                if (origin == GuestConnection.ConsoleOrigin && (!GuestConnection.ConsoleTarget(actor) || !CurrentConsoleAgent(a)) ||
                    GuestConnection.Command(actor) != kind || color != null || LinuxStation(a) || !ServiceOnline(a) ||
                    !a.FixesReady || a.ServiceVersion != ReleaseVersion.Current || !a.ApexNetworkReady ||
                    kind == CommandId.FixApexWarp && !a.WarpFallbackReady)
                    return new("", kind, DateTimeOffset.UtcNow, "not-ready");
            }

            if (BrowserAutomation.Command(kind))
            {
                if (origin != F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin || LinuxStation(a) || color != null)
                    return new("", kind, DateTimeOffset.UtcNow, "not-ready");
                if (a.Snapshot?.AgentVersion != ReleaseVersion.Current || !a.RemoteCommands)
                    return new("", kind, DateTimeOffset.UtcNow, "old-agent");
                if (a.LastSeen is not { } contact || DateTimeOffset.UtcNow - contact >= TimeSpan.FromSeconds(45))
                    return new("", kind, DateTimeOffset.UtcNow, "offline");
            }

            if (OpenRgbMachine.ColorJob(kind))
            {
                if (origin != F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin || LinuxStation(a) || !PolicyRgbReady(a) ||
                    !MaintenanceJobs.Valid(kind, color))
                    return new("", kind, DateTimeOffset.UtcNow, "not-ready");
                if (a.Snapshot?.Rgb?.PcLighting == null)
                    return new("", kind, DateTimeOffset.UtcNow, "old-agent");
                if (OpenRgbMachine.RequiresRam(kind))
                {
                    if (a.Snapshot.AgentVersion != ReleaseVersion.Current)
                        return new("", kind, DateTimeOffset.UtcNow, "old-agent");
                    if (origin != F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin || a.Snapshot.Rgb.PcLighting.Package != "ready")
                        return new("", kind, DateTimeOffset.UtcNow, "not-ready");
                }

                if (a.Snapshot.Rgb.PcLighting.Package is "preparing" or "failed")
                    return new("", kind, DateTimeOffset.UtcNow, "not-ready");
                if (a.LastSeen is not { } seen || DateTimeOffset.UtcNow - seen >= TimeSpan.FromSeconds(45))
                    return new("", kind, DateTimeOffset.UtcNow, "offline");
            }

            if (MaintenanceJobs.MsiColor(kind))
            {
                if (origin != F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin || LinuxStation(a) || !PolicyRgbReady(a) ||
                    !MaintenanceJobs.Valid(kind, color))
                    return new("", kind, DateTimeOffset.UtcNow, "not-ready");
                if (!BoardZonesAvailable(a))
                    return new("", kind, DateTimeOffset.UtcNow, "old-agent");
            }

            if (MaintenanceJobs.KeyboardLight(kind))
            {
                if (!MaintenanceJobs.KeyboardLightOrigin(kind, origin) || browserChanges != null || LinuxStation(a) ||
                    !PolicyRgbReady(a) || !MaintenanceJobs.Valid(kind, color))
                    return new("", kind, DateTimeOffset.UtcNow, "not-ready");
                if (a.Snapshot?.AgentVersion != ReleaseVersion.Current)
                    return new("", kind, DateTimeOffset.UtcNow, "old-agent");
                if (a.LastSeen is not { } last || DateTimeOffset.UtcNow - last >= TimeSpan.FromSeconds(45))
                    return new("", kind, DateTimeOffset.UtcNow, "offline");
            }

            if (MaintenanceJobs.LightingSetup(kind))
            {
                if (origin != F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin || color != null || LinuxStation(a) || !PolicyRgbReady(a))
                    return new("", kind, DateTimeOffset.UtcNow, "not-ready");
                if (a.Snapshot?.Rgb?.SetupAvailable != true)
                    return new("", kind, DateTimeOffset.UtcNow, "old-agent");
                if (a.LastSeen is not { } last || DateTimeOffset.UtcNow - last >= TimeSpan.FromSeconds(45))
                    return new("", kind, DateTimeOffset.UtcNow, "offline");
            }

            if (LinuxStation(a) && kind.StartsWith("rgb-", StringComparison.Ordinal))
            {
                if (kind is not (CommandId.RgbPc or CommandId.RgbMouse) || !PolicyRgbReady(a) ||
                    !MaintenanceJobs.Valid(kind, color))
                    return new("", kind, DateTimeOffset.UtcNow, "not-ready");
                if (a.LastSeen is not { } seen || DateTimeOffset.UtcNow - seen >= TimeSpan.FromSeconds(45))
                    return new("", kind, DateTimeOffset.UtcNow, "offline");
            }

            if (MaintenanceJobs.NetworkStop(kind))
            {
                if (origin != F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin)
                    return new("", kind, DateTimeOffset.UtcNow, "not-ready");
                if (!ServiceOnline(a))
                    return new("", kind, DateTimeOffset.UtcNow, "service-offline");
                if (a.ServiceVersion != ReleaseVersion.Current)
                    return new("", kind, DateTimeOffset.UtcNow, "old-service");
            }

            if (kind == MaintenanceJobs.Faceit)
            {
                if (origin != F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin || color != null || LinuxStation(a) || !ServiceOnline(a))
                    return new("", kind, DateTimeOffset.UtcNow, "not-ready");
                if (a.ServiceVersion != ReleaseVersion.Current)
                    return new("", kind, DateTimeOffset.UtcNow, "old-service");
            }

            if (kind == RgbSdkProvisioning.Command)
            {
                if (origin != F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin || color != null || !ServiceOnline(a))
                    return new("", kind, DateTimeOffset.UtcNow, "not-ready");
                if (!RgbSdkProvisioning.Supported(a.ServiceVersion))
                    return new("", kind, DateTimeOffset.UtcNow, "old-service");
            }

            if (ManagedCommand(kind))
            {
                if (!managedConfirmed || origin != F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin)
                    return new("", kind, DateTimeOffset.UtcNow, "not-ready");
                if (ManagedBlock(a, kind) is { } reason)
                    return new("", kind, DateTimeOffset.UtcNow, reason);
            }

            if (DesktopApps.Valid(kind) && (origin != F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin || !ServiceOnline(a) || !AppReady(a, kind) || color != null))
                return new("", kind, DateTimeOffset.UtcNow, "not-ready");
            if (MaintenanceJobs.StartsZapret(kind) && !ZapretAllowed(id))
                return new("", kind, DateTimeOffset.UtcNow, "region-blocked");
            if (BrowserModes.Command(kind))
            {
                if (!ServiceOnline(a) || !BrowserModes.Valid(a.BrowserModes))
                    return new("", kind, DateTimeOffset.UtcNow, "old-service");
                if (!BrowserModes.ReadyForCommand(kind, a.BrowserModes))
                    return new("", kind, DateTimeOffset.UtcNow, "not-ready");
            }

            if (kind == CommandId.UpdateSteam || LauncherWorkflow.FromKind(kind) != null && (origin != F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin ||
                !LauncherPilotAllowed(a, kind)))
                return new("", kind, DateTimeOffset.UtcNow, "not-ready");
            var consent = MaintenanceJobs.Restart(kind) &&
                origin == F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin ? (silentRestart ? "silent" : urgentRestart ? "urgent" : "ask") : null;
            if (consent == "ask" && !a.RestartConsentReady)
                return new("", kind, DateTimeOffset.UtcNow, "old-service");
            if (silentRestart && (!a.RestartConsentReady || !Version.TryParse(a.ServiceVersion, out var serviceVersion) ||
                serviceVersion < new Version(1, 1, 7)))
                return new("", kind, DateTimeOffset.UtcNow, "old-service");
            if ((silentRestart || urgentRestart) && (consent is not ("urgent" or "silent") || origin != F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin ||
                string.IsNullOrWhiteSpace(restartReason) || restartReason.Length > 200 || restartReason.Any(char.IsControl)))
                return new("", kind, DateTimeOffset.UtcNow, "not-ready");
            if (a.Jobs.Any(j => j.State is "queued" or "delivered"))
                return new("", kind, DateTimeOffset.UtcNow, "busy");
            if (kind == OpenRgbCommand.Kind)
            {
                if (a.LastSeen is not { } rgbTime || DateTimeOffset.UtcNow - rgbTime >= TimeSpan.FromSeconds(45))
                    return new("", kind, DateTimeOffset.UtcNow, "offline");
                if (!a.RemoteCommands && (!PinConfigured(a) || !a.PinProtection ||
                    a.Snapshot?.MaintenanceAllowed != true) ||
                    !OpenRgbCommand.Ready(a.Snapshot?.Rgb, color, DateTimeOffset.UtcNow))
                    return new("", kind, DateTimeOffset.UtcNow, "old-agent");
            }

            if (MaintenanceJobs.SignalRgb(kind))
            {
                if (a.LastSeen is not { } rgbSeen || DateTimeOffset.UtcNow - rgbSeen >= TimeSpan.FromSeconds(45))
                    return new("", kind, DateTimeOffset.UtcNow, "offline");
                if (!a.RemoteCommands && (!PinConfigured(a) || !a.PinProtection ||
                    a.Snapshot?.MaintenanceAllowed != true) || !SignalReady(a.Snapshot))
                    return new("", kind, DateTimeOffset.UtcNow, "old-agent");
            }

            string? gameWindow = null;
            if (GameRecovery.Guide(kind) != null)
            {
                if (GameRecovery.UpdateGame(kind) != null && (origin != F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin || !UpdateAllowed(a, kind)))
                    return new("", kind, DateTimeOffset.UtcNow, "not-ready");
                if (a.Jobs.Any(GameRecoveryEvidence.NeedsReview))
                    return new("", kind, DateTimeOffset.UtcNow, "review-required");
                gameWindow = GameMaintenanceWindow?.Invoke(id);
                if (gameWindow == null)
                    return new("", kind, DateTimeOffset.UtcNow, "maintenance-blocked");
                if (a.LastSeen is not { } seenRecovery || DateTimeOffset.UtcNow - seenRecovery >= TimeSpan.FromSeconds(45))
                    return new("", kind, DateTimeOffset.UtcNow, "offline");
                if (a.Snapshot?.GameRecoveryReady != true || !a.RemoteCommands && (!PinConfigured(a) || !a.PinProtection))
                    return new("", kind, DateTimeOffset.UtcNow, "old-agent");
            }

            if (LauncherReview.Valid(kind))
            {
                if (a.LastSeen is not { } last || DateTimeOffset.UtcNow - last >= TimeSpan.FromSeconds(45))
                    return new("", kind, DateTimeOffset.UtcNow, "offline");
                if (!LauncherReview.SupportsKind(kind, a.Snapshot?.AgentVersion))
                    return new("", kind, DateTimeOffset.UtcNow, "old-agent");
            }

            if (kind == CommandId.AgentFullscreen)
            {
                if (a.LastSeen is not { } fullSeen || DateTimeOffset.UtcNow - fullSeen >= TimeSpan.FromSeconds(45))
                    return new("", kind, DateTimeOffset.UtcNow, "offline");
                if (!MaintenanceJobs.SupportsFullscreen(a.Snapshot?.AgentVersion))
                    return new("", kind, DateTimeOffset.UtcNow, "old-agent");
            }

            if (kind == CommandId.DeviceTestLocal)
            {
                if (a.LastSeen is not { } seenLocal || DateTimeOffset.UtcNow - seenLocal >= TimeSpan.FromSeconds(45))
                    return new("", kind, DateTimeOffset.UtcNow, "offline");
                if (a.Snapshot?.PeripheralHealthReady != true || !a.RemoteCommands && (!PinConfigured(a) || !a.PinProtection))
                    return new("", kind, DateTimeOffset.UtcNow, "old-agent");
            }

            if (kind == CommandId.DeviceTest)
            {
                if (a.LastSeen is not { } seen || DateTimeOffset.UtcNow - seen >= TimeSpan.FromSeconds(45))
                    return new("", kind, DateTimeOffset.UtcNow, "offline");
                if (!DeviceTests.Supports(a.Snapshot?.AgentVersion))
                    return new("", kind, DateTimeOffset.UtcNow, "old-agent");
            }

            var audit = waitForDesktop || confirmNvidiaBundle || confirmNvidiaAppTerms || BrowserAutomation.Command(kind) ||
                OpenRgbMachine.ColorJob(kind) ||
                kind is CommandId.UpdateGhub or CommandId.RgbPc or CommandId.RgbMouse or RgbSdkProvisioning.Command or
                MaintenanceJobs.Faceit or MaintenanceJobs.PreparationRecheck || MaintenanceJobs.UsbReconnect(kind) || MaintenanceJobs.KeyboardSupport(kind) ||
                MaintenanceJobs.KeyboardLight(kind) || MaintenanceJobs.MsiColor(kind) ||
                MaintenanceJobs.LightingSetup(kind) || MaintenanceJobs.NetworkFix(kind) ||
                MaintenanceJobs.NetworkStop(kind) || MaintenanceJobs.Restart(kind) ||
                LauncherWorkflow.FromKind(kind) != null || DesktopApps.Valid(kind) ||
                ManagedApplications.Close(kind) != null || GameRecovery.UpdateGame(kind) != null;
            var j = new Job(
                Guid.NewGuid().ToString("N"),
                kind,
                DateTimeOffset.UtcNow,
                Color: color,
                Origin: audit ? origin : null,
                Actor: audit ? actor : null,
                RestartConsent: consent,
                RestartReason: urgentRestart || silentRestart ? restartReason : null,
                GameMaintenanceWindowId: gameWindow,
                BrowserChanges: browserChanges,
                ConfirmNvidiaBundle: confirmNvidiaBundle,
                ConfirmNvidiaAppTerms: confirmNvidiaAppTerms,
                WaitForDesktop: waitForDesktop,
                KeyboardModel: kind == MaintenanceJobs.KeyboardInstall ? InstallKeyboard(a) : null,
                KeyboardInstance: kind == MaintenanceJobs.KeyboardInstall ? elfInstance : null,
                Progress: waitForDesktop ? DesktopWaitProgress : null);
            if (waitForDesktop && (!MaintenanceJobs.AuthorizedDesktopWait(j) || confirmGHubBeforeMouse ||
                DesktopWaitBlock(a) != null))
                return new("", kind, DateTimeOffset.UtcNow, "not-ready");
            if (confirmGHubBeforeMouse)
                j = PrepareMouse(a, j);
            a = Copy(a);
            a.Jobs.Add(j);
            TrimJobs(a.Jobs);
            Save(a);
            Changed?.Invoke();
            Queued?.Invoke(id, MaintenanceJobs.Privileged(j.Kind));
            return j;
        }
    }
}
