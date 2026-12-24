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

    /// <summary>Проверяет запрос до постановки в очередь. Старый идентификатор Steam поддерживается для прежних клиентов.</summary>
    IResult PostJobsBatch(BatchJob req, HttpContext ctx)
    {
        var rejection = ValidateRequest(req, ctx)
            ?? ValidateApprovals(req, ctx)
            ?? ValidatePeripherals(req, ctx)
            ?? ValidateMaintenance(req, ctx);

        if (rejection != null)
            return rejection;
        if (req.Kind == CommandId.UpdateSteam)
            req = req with
            {
                Kind = "update-launcher-steam"
            };

        return ValidateLauncher(req, ctx)
            ?? ValidateRestart(req)
            ?? Results.Ok(store.Batch(req, AdminJobOrigin, access.AuditActor(ctx)));
    }

    /// <summary>Проверяет тип операции, допустимые параметры и идентификаторы до первого обращения к станции.</summary>
    static IResult? ValidateRequest(BatchJob req, HttpContext ctx)
    {
        if (req.Kind == MaintenanceJobs.PreparationRecheck)
            return Results.BadRequest(new { error = "Используйте отдельную проверку выбранной станции" });
        if (req.Kind == MaintenanceJobs.BrowserRollback)
            return Results.BadRequest(new { error = "Используйте отдельную операцию отката" });
        if ((MaintenanceJobs.MsiColor(req.Kind) || OpenRgbMachine.ColorJob(req.Kind)) && !AdminSessions.SameOrigin(ctx))
            return Results.Unauthorized();
        if (MaintenanceJobs.SignalRgb(req.Kind))
            return Results.BadRequest(new { error = "Используйте отдельную подтверждаемую операцию SignalRGB." });
        if (!MaintenanceJobs.Valid(req.Kind, req.Color) || req.AgentIds is null ||
            req.AgentIds.Length is < 1 or > MaxStationsPerBatch || req.AgentIds.Any(id => !Guid.TryParseExact(id, "N", out _)))
            return Results.BadRequest(new { error = $"Некорректная команда или список ПК (1–{MaxStationsPerBatch})." });
        if (req.Kind == BrowserModes.OverrideCommand ? !BrowserModes.ValidChanges(req.BrowserChanges) : req.BrowserChanges != null)
            return Results.BadRequest(new { error = "Некорректные режимы браузеров" });
        return null;
    }

    /// <summary>Проверяет подтверждения для установки драйверов и обновлений на рабочем столе.</summary>
    IResult? ValidateApprovals(BatchJob req, HttpContext ctx)
    {
        if (req.WaitForDesktop)
        {
            if (!AdminSessions.SameOrigin(ctx))
                return Results.Unauthorized();
            if (!MaintenanceJobs.ConfirmedDesktopWait(req))
                return Results.BadRequest(new { error = "Для ожидания завершения игры выберите один ПК и подтвердите обновление NVIDIA или G HUB без дополнительных действий." });
            if (ApplyingRelease(req.AgentIds[0]))
                return BusyStation();
        }

        if (req.ConfirmNvidiaAppTerms)
        {
            if (!AdminSessions.SameOrigin(ctx))
                return Results.Unauthorized();
            if (!MaintenanceJobs.ConfirmedNvidiaAppTerms(req))
                return Results.BadRequest(new { error = "Подтвердите установку и условия NVIDIA App для одного ПК без дополнительных параметров." });
            if (ApplyingRelease(req.AgentIds[0]))
                return BusyStation();
        }

        if (req.ConfirmNvidiaBundle)
        {
            if (!AdminSessions.SameOrigin(ctx))
                return Results.Unauthorized();
            if (req.Kind != CommandId.UpdateNvidiaDriver || !req.ConfirmInstallation)
                return Results.BadRequest(new { error = "Подтверждение комплекта NVIDIA требует команды установки драйвера и подтверждения установки." });
        }

        if (req.ConfirmGHubBeforeMouse)
        {
            if (!AdminSessions.SameOrigin(ctx))
                return Results.Unauthorized();
            if (req.Kind != CommandId.RgbMouse || !req.ConfirmInstallation)
                return Results.BadRequest(new { error = "Обновление установленного G HUB требует подтверждения в команде подсветки мыши." });
            if (req.AgentIds.Any(ApplyingRelease))
                return Results.Conflict(new { error = "На выбранном ПК применяется выпуск F5." });
        }

        return null;
    }

    /// <summary>Ограничивает число целей из каталога и проверяет отдельные разрешения для клавиатуры и USB.</summary>
    IResult? ValidatePeripherals(BatchJob req, HttpContext ctx)
    {
        var descriptor = MaintenanceCommandCatalog.Find(req.Kind)!;
        if (req.AgentIds.Length > descriptor.MaxTargets)
            return Results.BadRequest(new { error = "Превышено допустимое число ПК для команды." });
        if (MaintenanceJobs.KeyboardLight(req.Kind))
        {
            if (!AdminSessions.SameOrigin(ctx))
                return Results.Unauthorized();
            if (!MaintenanceJobs.KeyboardLightRequest(req))
                return Results.BadRequest(new { error = "Проверьте список станций и параметры подсветки клавиатуры." });
            if (req.AgentIds.Any(ApplyingRelease))
                return Results.Conflict(new { error = "На выбранном ПК применяется выпуск F5." });
        }

        if (MaintenanceJobs.KeyboardSupport(req.Kind))
        {
            if (!AdminSessions.SameOrigin(ctx))
                return Results.Unauthorized();
            if (!MaintenanceJobs.ConfirmedKeyboardSupport(req))
                return Results.BadRequest(new { error = "Подтвердите обслуживание клавиатуры на одном ПК. Для установки Redragon нужно также подтвердить установку." });
            if (ApplyingRelease(req.AgentIds[0]))
                return BusyStation();
        }

        if (MaintenanceJobs.UsbReconnect(req.Kind))
        {
            if (!AdminSessions.SameOrigin(ctx))
                return Results.Unauthorized();
            if (!MaintenanceJobs.ConfirmedUsbReconnect(req))
                return Results.BadRequest(new { error = "Подтвердите переподключение USB на одном ПК. Дополнительные параметры не допускаются." });
            if (ApplyingRelease(req.AgentIds[0]))
                return BusyStation();
        }

        return null;
    }

    /// <summary>Проверяет обслуживание приложений, сетевых пакетов и компонентов операционной системы.</summary>
    IResult? ValidateMaintenance(BatchJob req, HttpContext ctx)
    {
        if (MaintenanceJobs.Servicing(req.Kind) && (!req.ConfirmServicing || req.AgentIds.Length != 1))
            return Results.BadRequest(new { error = "Выберите один ПК и подтвердите окно системного обслуживания." });
        if (MaintenanceJobs.Servicing(req.Kind) && req.AgentIds.Any(ApplyingRelease))
            return Results.Conflict(new { error = "На ПК применяется релиз F5." });
        if (req.Kind == MaintenanceJobs.Faceit)
        {
            if (!AdminSessions.SameOrigin(ctx))
                return Results.Unauthorized();
            if (!req.ConfirmInstallation)
                return Results.BadRequest(new { error = "Подтвердите восстановление FACEIT AC." });
            if (ApplyingRelease(req.AgentIds[0]))
                return BusyStation();
        }

        if (req.Kind == RgbSdkProvisioning.Command)
        {
            if (!AdminSessions.SameOrigin(ctx))
                return Results.Unauthorized();
            if (!req.ConfirmInstallation)
                return Results.BadRequest(new { error = "Подтвердите загрузку библиотек подсветки." });
            if (ApplyingRelease(req.AgentIds[0]))
                return BusyStation();
        }

        if (DesktopApps.Valid(req.Kind))
        {
            if (!AdminSessions.SameOrigin(ctx))
                return Results.Unauthorized();
            if (DesktopApps.Network(req.Kind) && !req.ConfirmNetwork ||
                DesktopApps.Upgrade(req.Kind) && !req.ConfirmInstallation)
                return Results.BadRequest(new { error = "Подтвердите сетевое действие или обновление приложения." });
            if (ApplyingRelease(req.AgentIds[0]))
                return BusyStation();
        }

        if ((MaintenanceJobs.NetworkFix(req.Kind) || MaintenanceJobs.NetworkStop(req.Kind)) && !req.ConfirmNetwork)
            return Results.BadRequest(new { error = "Требуется явное подтверждение сетевой команды." });
        if ((MaintenanceJobs.NetworkFix(req.Kind) ||
            MaintenanceJobs.NetworkStop(req.Kind)) && req.AgentIds.Any(ApplyingRelease))
            return Results.Conflict(new { error = "На выбранном ПК применяется релиз F5." });
        if (MaintenanceJobs.PackageStage(req.Kind) && !req.ConfirmInstallation)
            return Results.BadRequest(new { error = "Требуется подтверждение подготовки пакета Zapret." });
        return null;
    }

    /// <summary>Допускает только явное подтверждение обслуживания одного игрового клиента.</summary>
    static IResult? ValidateLauncher(BatchJob req, HttpContext ctx)
    {
        if (LauncherWorkflow.FromKind(req.Kind) != null)
        {
            if (!AdminSessions.SameOrigin(ctx))
                return Results.Unauthorized();
            if (!req.ConfirmInstallation || req.AgentIds.Length != 1)
                return Results.BadRequest(new { error = "Пилот Launcher Manager: выберите один ПК и явно подтвердите обслуживание клиента." });
        }

        return null;
    }

    /// <summary>Проверяет причину перезапуска, взаимоисключающие режимы и локальные команды одной станции.</summary>
    IResult? ValidateRestart(BatchJob req)
    {
        if (req.UrgentRestart && req.SilentRestart)
            return Results.BadRequest();
        if ((req.UrgentRestart || req.SilentRestart) && (!MaintenanceJobs.Restart(req.Kind) || req.AgentIds.Length != 1 ||
            string.IsNullOrWhiteSpace(req.RestartReason) || req.RestartReason.Length > MaxRestartReasonLength ||
            req.RestartReason.Any(char.IsControl)))
            return Results.BadRequest(new { error = $"Срочная перезагрузка: выберите один ПК и укажите причину (1–{MaxRestartReasonLength} символов)." });
        if (MaintenanceJobs.Restart(req.Kind) && !req.ConfirmRestart)
            return Results.BadRequest(new { error = "Требуется явное подтверждение перезагрузки." });
        if (MaintenanceJobs.Restart(req.Kind) && req.AgentIds.Any(ApplyingRelease))
            return Results.Conflict(new { error = "На выбранном ПК применяется релиз F5." });
        if (req.Kind == CommandId.RestartFirmware && req.AgentIds.Length != 1)
            return Results.BadRequest(new { error = "Для входа в UEFI выберите ровно один ПК." });
        if (req.Kind == CommandId.DeviceTestLocal && req.AgentIds.Length != 1)
            return Results.BadRequest(new { error = "Для локальной диагностики периферии выберите ровно один ПК." });
        return null;
    }

    /// <summary>Во время замены файлов станции команды, требующие стабильной версии, конфликтуют с обновлением.</summary>
    bool ApplyingRelease(string id) => releases.Target(id)?.State == "applying";
    /// <summary>Сохраняет единый ответ для операций, рассчитанных на одну станцию.</summary>
    static IResult BusyStation() => Results.Conflict(new { error = "На ПК применяется выпуск F5." });
}
