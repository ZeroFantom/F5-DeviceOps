using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using F5.Shared;
using static F5.Shared.DeviceOpsDefaults.Server;

/// <summary>Каталог команд и проверка условий массового запуска.</summary>
internal sealed class AdminBatchEndpoints(IRequestAccess access, Releases releases, Store store)
{
    /// <summary>Регистрирует операции модуля в существующей группе маршрутов.</summary>
    internal void Map(RouteGroupBuilder admin)
    {
        admin.MapGet("/jobs/catalog", () => Results.Ok(MaintenanceCommandCatalog.List()));
        admin.MapPost("/jobs/batch", PostJobsBatch);
    }

    /// <summary>Проверяет параметры всего пакета до первой записи. Отказы конкретных станций возвращаются поштучно.</summary>
    IResult PostJobsBatch(BatchJob req, HttpContext ctx)
    {
        if (!AdminSessions.SameOrigin(ctx))
            return Results.Unauthorized();
        if (req.Kind == CommandId.UpdateSteam)
            req = req with { Kind = "update-launcher-steam" };

        var rejection = ValidateRequest(req)
            ?? ValidateApprovals(req)
            ?? ValidatePeripherals(req)
            ?? ValidateMaintenance(req)
            ?? ValidateRestart(req);
        if (rejection != null)
            return rejection;

        var rows = store.Batch(req, AdminJobOrigin, access.AuditActor(ctx),
            id => releases.ObservedTarget(id)?.State == "applying");
        // Preserve the single-station conflict contract for clients which handle HTTP 409.
        if (rows is [{ Status: "release-applying" }])
            return Results.Conflict(new { error = "На ПК применяется выпуск F5. Повторите команду после обновления." });
        return Results.Ok(rows);
    }

    /// <summary>Требует явного списка уникальных станций и исключает команды с отдельным протоколом подтверждения.</summary>
    static IResult? ValidateRequest(BatchJob req)
    {
        if (req.ElfStations is {} elf && (req.Kind != MaintenanceJobs.KeyboardInstall ||
            req.AgentIds == null || elf.Count == 0 || elf.Count > req.AgentIds.Length ||
            elf.Any(pair => !req.AgentIds.Contains(pair.Key) || !Store.ValidElfInstance(pair.Value))))
            return Results.BadRequest(new { error = "Подтвердите модель ELF отдельно для выбранных ПК." });
        if (req.Kind == MaintenanceJobs.PreparationRecheck)
            return Results.BadRequest(new { error = "Используйте отдельную проверку выбранной станции" });
        if (req.Kind == MaintenanceJobs.BrowserRollback)
            return Results.BadRequest(new { error = "Используйте отдельную операцию отката" });
        if (MaintenanceJobs.SignalRgb(req.Kind))
            return Results.BadRequest(new { error = "Используйте отдельную подтверждаемую операцию SignalRGB." });
        if (MaintenanceCommandCatalog.Find(req.Kind) is not { Route: "batch" } descriptor ||
            !MaintenanceJobs.Valid(req.Kind, req.Color) || req.AgentIds is null ||
            req.AgentIds.Length is < 1 or > MaxStationsPerBatch || req.AgentIds.Length > descriptor.MaxTargets ||
            req.AgentIds.Any(id => !Guid.TryParseExact(id, "N", out _)) ||
            req.AgentIds.Distinct(StringComparer.OrdinalIgnoreCase).Count() != req.AgentIds.Length)
            return Results.BadRequest(new { error = $"Проверьте команду и список ПК (1–{MaxStationsPerBatch}, без повторов)." });
        if (req.Kind == BrowserModes.OverrideCommand ? !BrowserModes.ValidChanges(req.BrowserChanges) : req.BrowserChanges != null)
            return Results.BadRequest(new { error = "Некорректные режимы браузеров" });
        return null;
    }

    /// <summary>Проверяет подтверждения для установки драйверов и обновлений на рабочем столе.</summary>
    static IResult? ValidateApprovals(BatchJob req)
    {
        if (req.WaitForDesktop && !MaintenanceJobs.ConfirmedDesktopWait(req))
            return Results.BadRequest(new { error = "Для ожидания завершения игры подтвердите обновление NVIDIA или G HUB без дополнительных действий." });
        if (req.ConfirmNvidiaAppTerms && !MaintenanceJobs.ConfirmedNvidiaAppTerms(req))
            return Results.BadRequest(new { error = "Подтвердите установку и условия NVIDIA App для выбранных ПК без дополнительных параметров." });
        if (req.ConfirmNvidiaBundle && (req.Kind != CommandId.UpdateNvidiaDriver || !req.ConfirmInstallation))
            return Results.BadRequest(new { error = "Подтверждение комплекта NVIDIA требует команды установки драйвера и подтверждения установки." });
        if (req.ConfirmGHubBeforeMouse && (req.Kind != CommandId.RgbMouse || !req.ConfirmInstallation))
            return Results.BadRequest(new { error = "Обновление установленного G HUB требует подтверждения в команде подсветки мыши." });
        return null;
    }

    /// <summary>Проверяет отдельные разрешения для клавиатуры и USB.</summary>
    static IResult? ValidatePeripherals(BatchJob req)
    {
        if (MaintenanceJobs.KeyboardLight(req.Kind) && !MaintenanceJobs.KeyboardLightRequest(req))
            return Results.BadRequest(new { error = "Проверьте список станций и параметры подсветки клавиатуры." });
        if (MaintenanceJobs.KeyboardSupport(req.Kind) && !MaintenanceJobs.ConfirmedKeyboardSupport(req))
            return Results.BadRequest(new { error = "Подтвердите обслуживание клавиатур. Для установки Redragon нужно также подтвердить установку." });
        if (MaintenanceJobs.UsbReconnect(req.Kind) && !MaintenanceJobs.ConfirmedUsbReconnect(req))
            return Results.BadRequest(new { error = "Подтвердите переподключение USB. Дополнительные параметры не допускаются." });
        return null;
    }

    /// <summary>Проверяет обслуживание приложений, сетевых пакетов и компонентов операционной системы.</summary>
    static IResult? ValidateMaintenance(BatchJob req)
    {
        if (MaintenanceJobs.Servicing(req.Kind) && !req.ConfirmServicing)
            return Results.BadRequest(new { error = "Подтвердите окно системного обслуживания выбранных ПК." });
        if (req.Kind == MaintenanceJobs.Faceit && !req.ConfirmInstallation)
            return Results.BadRequest(new { error = "Подтвердите восстановление FACEIT AC." });
        if (req.Kind == RgbSdkProvisioning.Command && !req.ConfirmInstallation)
            return Results.BadRequest(new { error = "Подтвердите загрузку библиотек подсветки." });
        if (DesktopApps.Network(req.Kind) && !req.ConfirmNetwork || DesktopApps.Upgrade(req.Kind) && !req.ConfirmInstallation)
            return Results.BadRequest(new { error = "Подтвердите сетевое действие или обновление приложения." });
        if (Store.ManagedCommand(req.Kind) && !Store.ManagedRequest(req))
            return Results.BadRequest(new { error = req.Kind switch
            {
                RobloxLaunch.Command => "Подтвердите запуск и возможное восстановление Roblox Player без дополнительных параметров.",
                LangameLaunch.Command => "Подтвердите выдачу Counter-Strike 2 через LANGAME без дополнительных параметров.",
                _ => "Подтвердите закрытие приложения и уберите лишние параметры."
            } });
        if ((MaintenanceJobs.NetworkFix(req.Kind) || MaintenanceJobs.NetworkStop(req.Kind)) && !req.ConfirmNetwork)
            return Results.BadRequest(new { error = "Требуется явное подтверждение сетевой команды." });
        if (MaintenanceJobs.PackageStage(req.Kind) && !req.ConfirmInstallation)
            return Results.BadRequest(new { error = "Требуется подтверждение подготовки пакета Zapret." });
        if (LauncherWorkflow.FromKind(req.Kind) != null && !req.ConfirmInstallation)
            return Results.BadRequest(new { error = "Подтвердите обслуживание лаунчера на выбранных ПК." });
        return null;
    }

    /// <summary>Проверяет согласие, причину перезапуска и взаимоисключающие режимы.</summary>
    static IResult? ValidateRestart(BatchJob req)
    {
        if (req.UrgentRestart && req.SilentRestart)
            return Results.BadRequest();
        if ((req.UrgentRestart || req.SilentRestart) && (!MaintenanceJobs.Restart(req.Kind) ||
            string.IsNullOrWhiteSpace(req.RestartReason) || req.RestartReason.Length > MaxRestartReasonLength ||
            req.RestartReason.Any(char.IsControl)))
            return Results.BadRequest(new { error = $"Укажите причину срочной или тихой перезагрузки (1–{MaxRestartReasonLength} символов)." });
        if (MaintenanceJobs.Restart(req.Kind) && !req.ConfirmRestart)
            return Results.BadRequest(new { error = "Требуется явное подтверждение перезагрузки." });
        return null;
    }
}
