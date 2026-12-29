using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using System.Security.Cryptography;
using F5.Shared;

sealed partial class Store
{
    /// <summary>Запускает отсчёт ожидания результата с первой и единственной выдачи игровой команды.</summary>
    static bool OneShotGame(string kind) => kind == RobloxLaunch.Command || GameRecovery.Guide(kind) != null;

    /// <summary>Обновляет состояние станции и выдаёт подходящее задание её роли.</summary>
    /// <param name="id">ID предварительно авторизованной станции.</param>
    /// <param name="s">Необязательный снимок Agent.</param>
    /// <param name="service">Истина для Service, иначе Agent.</param>
    /// <param name="heartbeat">Необязательный отчёт возможностей и прогресса Service.</param>
    /// <param name="pause">Не выдавать новое задание при установленной паузе.</param>
    /// <param name="adminSession">Необязательный локальный PIN-сеанс Agent.</param>
    /// <param name="pinProtection">Поддержка защиты PIN.</param>
    /// <param name="stationTools">Поддержка локальных инструментов станции.</param>
    /// <param name="remoteCommands">Поддержка команд в интерактивном сеансе агента.</param>
    /// <param name="fromServerHost">Запрос поступил от локального узла сервера.</param>
    /// <param name="guestPermit">Идентификатор задания с действующим разрешением гостя.</param>
    /// <param name="serviceScmState">Необязательное локальное наблюдение SCM от Agent.</param>
    /// <returns>Доставляемое задание либо null. Доставка не означает успешное исполнение.</returns>
    public Job? Poll(
        string id,
        Snapshot? s,
        bool service,
        ServiceHeartbeat? heartbeat = null,
        bool pause = false,
        string? adminSession = null,
        bool pinProtection = false,
        bool stationTools = false,
        bool remoteCommands = false,
        bool fromServerHost = false,
        string? guestPermit = null,
        string? serviceScmState = null)
    {
        lock (gate)
        {
            var i = records.FindIndex(a => a.Id == id);
            if (i < 0)
                return null;
            var a = records[i];
            if(!service)GuestWarmupNormalContact(id,DateTimeOffset.UtcNow);
            a = Copy(ExpiredCopy(a));
            // Reconfirm the server role on authenticated Service contact, including older registrations.
            if (service)
            {
                var local = fromServerHost && ServerName(a.Snapshot?.Machine ?? a.Name);
                if (a.ServerHost != local)
                {
                    a = a with
                    {
                        ServerHost = local
                    };
                    Changed?.Invoke();
                }
            }

            // Legacy agents require a local grant. New agents isolate remote jobs from the admin UI.
            var sessionValid = !service && PinStatus(id, adminSession).SessionValid;
            // A legacy service reports just a bool. New services must agree with their explicit worker status.
            var automationReady = heartbeat is { AutomationReady: true, AutomationStatus: null or "ready" };
            var automationStatus = heartbeat?.AutomationStatus switch
            {
                null => null,
                "ready" when automationReady => "ready",
                "on-demand" or "starting" or "recording" or "occupied" or "missing" or "provider-failed" or "claimed" or
                    "studio" or "pending" or "stale" or "paused" or "unavailable" => heartbeat.AutomationStatus,
                _ => "unavailable"
            };
            if (s?.MinecraftVersions is {} versions) s = s with { MinecraftVersions = MinecraftVersions.Normalize(versions) };
            if (s?.ElfInstance != null && !ValidElfInstance(s.ElfInstance)) s = s with { ElfInstance = null };
            var interactiveReady = !service && (remoteCommands || sessionValid);
            if (!service && !remoteCommands && PinConfigured(a) && !sessionValid)
            {
                if (s != null)
                    s = s with
                    {
                        MaintenanceAllowed = false
                    };
                else if (a.Snapshot?.MaintenanceAllowed == true)
                    s = a.Snapshot with
                    {
                        MaintenanceAllowed = false
                    };
            }

            if ((!service && (a.PinProtection != pinProtection || a.StationTools != stationTools ||
                a.RemoteCommands != remoteCommands || a.ServiceScmState != ComponentPresence.KnownServiceScm(serviceScmState))) || (s != null && !SameSnapshot(a.Snapshot, s)) ||
                (service && (a.ServiceVersion != (heartbeat?.Version ?? "0.3.0") || a.AutomationReady != automationReady ||
                a.AutomationStatus != automationStatus || a.AppsStatus != DesktopApps.KnownStatus(heartbeat?.AppsStatus) ||
                a.LauncherOpenReady != (heartbeat?.LauncherOpenReady == true) ||
                a.DesktopAppsReady != (heartbeat?.DesktopAppsReady == true) ||
                a.FirmwareRestartReady != (heartbeat?.FirmwareRestartReady ?? false) ||
                a.FixesReady != (heartbeat?.FixesReady ?? false) || a.NetworkIssues != heartbeat?.NetworkIssues ||
                a.ApexNetworkReady != (heartbeat?.ApexNetworkReady ?? false) ||
                a.ZapretStageReady != (heartbeat?.ZapretStageReady ?? false) ||
                a.WarpFallbackReady != (heartbeat is { CombinedNetworkReady: true, ApexNetworkReady: true,
                WarpFallbackReady: true }) || a.WindowsHealthReady != (heartbeat?.WindowsHealthReady ?? false) ||
                a.WindowsServicingReady != (heartbeat?.WindowsServicingReady ?? false) ||
                a.StorageHealthReady != (heartbeat?.StorageHealthReady ?? false) ||
                a.BootHealthReady != (heartbeat?.BootHealthReady ?? false) ||
                a.GameNetworkReady != (heartbeat?.GameNetworkReady ?? false) ||
                a.BrowserRollbackReady != (heartbeat?.BrowserRollbackReady ?? false) ||
                a.Updater != (UpdaterObservation.Valid(heartbeat?.Updater) ? heartbeat!.Updater : null) ||
                a.AgentImageState != ComponentPresence.KnownAgentImage(heartbeat?.AgentImageState))))
                Changed?.Invoke();
            a = service ? a with
            {
                ServiceLastSeen = DateTimeOffset.UtcNow,
                ServiceVersion = heartbeat?.Version ?? "0.3.0",
                AutomationReady = automationReady,
                AutomationStatus = automationStatus,
                AppsStatus = DesktopApps.KnownStatus(heartbeat?.AppsStatus),
                LauncherOpenReady = heartbeat?.LauncherOpenReady == true,
                DesktopAppsReady = heartbeat?.DesktopAppsReady == true,
                FirmwareRestartReady = heartbeat?.FirmwareRestartReady ?? false,
                FixesReady = heartbeat?.FixesReady ?? false,
                NetworkIssues = heartbeat?.NetworkIssues,
                ApexNetworkReady = heartbeat?.ApexNetworkReady ?? false,
                ZapretStageReady = heartbeat?.ZapretStageReady ?? false,
                WarpFallbackReady = heartbeat is { CombinedNetworkReady: true, ApexNetworkReady: true,
                    WarpFallbackReady: true },
                WindowsHealthReady = heartbeat?.WindowsHealthReady ?? false,
                WindowsServicingReady = heartbeat?.WindowsServicingReady ?? false,
                StorageHealthReady = heartbeat?.StorageHealthReady ?? false,
                BootHealthReady = heartbeat?.BootHealthReady ?? false,
                GameNetworkReady = heartbeat?.GameNetworkReady ?? false,
                BrowserRollbackReady = heartbeat?.BrowserRollbackReady ?? false,
                RestartConsentReady = heartbeat?.RestartConsentReady ?? false,
                LauncherWorkflowReady = heartbeat?.LauncherWorkflowReady ?? false,
                BrowserModes = BrowserModes.Valid(heartbeat?.BrowserModes) ? heartbeat!.BrowserModes : null,
                Updater = UpdaterObservation.Valid(heartbeat?.Updater) ? heartbeat!.Updater : null,
                AgentImageState = ComponentPresence.KnownAgentImage(heartbeat?.AgentImageState)
            }

            : a with
            {
                LastSeen = DateTimeOffset.UtcNow,
                Snapshot = s ?? a.Snapshot,
                PinProtection = pinProtection,
                StationTools = stationTools,
                RemoteCommands = remoteCommands,
                ServiceScmState = ComponentPresence.KnownServiceScm(serviceScmState)
            };
            if (pause)
            {
                Save(a);
                return null;
            }

            a = DispatchPolicy(a, service);
            var n = a.Jobs.FindIndex(j => j.State == "delivered" && MaintenanceJobs.Privileged(j.Kind) == service);
            // После обновления старую доставку можно завершить или отменить, но нельзя повторить.
            if (n >= 0 && RetiredJob(a, a.Jobs[n]))
            {
                Save(a);
                return null;
            }
            if (service && n >= 0 && heartbeat?.JobId == a.Jobs[n].Id && heartbeat.Progress != null &&
                a.Jobs[n].Progress != heartbeat.Progress)
            {
                a.Jobs[n] = a.Jobs[n] with
                {
                    Progress = heartbeat.Progress
                };
                Changed?.Invoke();
            }

            Job? job = n >= 0 ? a.Jobs[n] : null;
            if (job != null && service && job.Kind == MaintenanceJobs.BrowserRollback &&
                heartbeat?.BrowserRollbackReady != true)
            {
                Save(a);
                return null;
            }

            if (job != null && service && MaintenanceJobs.GameNetwork(job.Kind) && heartbeat?.GameNetworkReady != true)
            {
                Save(a);
                return null;
            }

            if (job != null && service && MaintenanceJobs.BootHealth(job.Kind) && heartbeat?.BootHealthReady != true)
            {
                Save(a);
                return null;
            }

            if (job != null && service && MaintenanceJobs.StorageHealth(job.Kind) && heartbeat?.StorageHealthReady != true)
            {
                Save(a);
                return null;
            }

            if (job != null && service && MaintenanceJobs.Servicing(job.Kind) && heartbeat?.WindowsServicingReady != true)
            {
                Save(a);
                return null;
            }

            if (job != null && service && MaintenanceJobs.WindowsHealth(job.Kind) && heartbeat?.WindowsHealthReady != true)
            {
                Save(a);
                return null;
            }

            if (job != null && service && MaintenanceJobs.PackageStage(job.Kind) && heartbeat?.ZapretStageReady != true)
            {
                Save(a);
                return null;
            }

            if (job != null && service && MaintenanceJobs.Fix(job.Kind) && heartbeat?.FixesReady != true)
            {
                Save(a);
                return null;
            }

            if (job != null && service && job.Kind == CommandId.UpdateSteam &&
                !MaintenanceJobs.SupportsSteamUpdate(heartbeat?.Version))
            {
                Save(a);
                return null;
            }

            if (job != null && service && job.RestartConsent == "ask" && heartbeat?.RestartConsentReady != true)
            {
                Save(a);
                return null;
            }

            if (job != null && service && MaintenanceJobs.Restart(job.Kind) &&
                !MaintenanceJobs.SupportsRestart(heartbeat?.Version))
            {
                Save(a);
                return null;
            }

            if (job != null && service && job.Kind == CommandId.UpdateSoftwareScan &&
                !MaintenanceJobs.SupportsSoftwareRefresh(heartbeat?.Version))
            {
                Save(a);
                return null;
            }

            if (job != null && service && job.Kind.StartsWith("update-") &&
                !ReleaseVersion.ServiceCompatible(heartbeat?.Version))
            {
                Save(a);
                return null;
            }

            n = a.Jobs.FindIndex(j => j.State == "queued" && MaintenanceJobs.Privileged(j.Kind) == service);
            if (job == null && n >= 0 && a.Jobs[n].WaitForDesktop && HoldDesktopWait(a, n, service))
            {
                Save(a);
                return null;
            }

            if ((job ?? (n >= 0 ? a.Jobs[n] : null)) is { ConfirmNvidiaAppTerms: true } appTerms && (!service ||
                !MaintenanceJobs.AuthorizedNvidiaAppTerms(appTerms) || NvidiaAppTermsBlock(a) != null))
            {
                if (job == null)
                {
                    a.Jobs[n] = appTerms with
                    {
                        State = "declined",
                        Result = "Подтверждение NVIDIA App недоступно. Проверьте версии службы и агента и доступность ПК.",
                        Updated = DateTimeOffset.UtcNow
                    };
                    Changed?.Invoke();
                }

                Save(a);
                return null;
            }

            if (service && (job ?? (n >= 0 ? a.Jobs[n] : null)) is { MouseAfterGHub: not null } hub &&
                (!MouseContinuation.Authorized(hub) || a.ServiceVersion != ReleaseVersion.Current ||
                job == null && !MouseUpdateReady(a)))
            {
                // A downgraded Service would ignore the continuation and could start a full installer.
                if (job == null)
                {
                    a.Jobs[n] = hub with
                    {
                        State = "declined",
                        Result = "Условия для обновления G HUB изменились. Проверьте версии службы и агента и доступ к рабочему столу.",
                        Updated = DateTimeOffset.UtcNow
                    };
                    Changed?.Invoke();
                }

                Save(a);
                return null;
            }

            if (!service && (job ?? (n >= 0 ? a.Jobs[n] : null)) is { } keyboard &&
                MaintenanceJobs.KeyboardLight(keyboard.Kind) &&
                (!MaintenanceJobs.KeyboardLightOrigin(keyboard.Kind, keyboard.Origin) ||
                !MaintenanceJobs.Valid(keyboard.Kind, keyboard.Color) || LinuxStation(a) ||
                a.Snapshot?.AgentVersion != ReleaseVersion.Current || !PolicyRgbReady(a)))
            {
                if (job == null && n >= 0)
                    a.Jobs[n] = a.Jobs[n] with
                    {
                        State = "declined",
                        Result = "Для управления клавиатурой нужен актуальный агент Windows и разрешение на подсветку.",
                        Updated = DateTimeOffset.UtcNow
                    };
                Save(a);
                Changed?.Invoke();
                return null;
            }

            if (!service && (job ?? (n >= 0 ? a.Jobs[n] : null)) is { } openColor &&
                OpenRgbMachine.ColorJob(openColor.Kind) && (LinuxStation(a) || a.Snapshot?.Rgb?.PcLighting == null ||
                OpenRgbMachine.RequiresRam(openColor.Kind) && (openColor.Origin != F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin ||
                a.Snapshot.AgentVersion != ReleaseVersion.Current || a.Snapshot.Rgb.PcLighting.Package != "ready")))
            {
                if (job == null && n >= 0)
                    a.Jobs[n] = a.Jobs[n] with
                    {
                        State = "declined",
                        Result = "Агент не поддерживает переключение OpenRGB.",
                        Updated = DateTimeOffset.UtcNow
                    };
                Save(a);
                Changed?.Invoke();
                return null;
            }

            if (!service && MaintenanceJobs.MsiColor(job?.Kind ?? (n >= 0 ? a.Jobs[n].Kind : null)) && (LinuxStation(a) ||
                !BoardZonesAvailable(a)))
            {
                if (job == null && n >= 0)
                    a.Jobs[n] = a.Jobs[n] with
                    {
                        State = "declined",
                        Result = "Обновите агент для управления платой и памятью.",
                        Updated = DateTimeOffset.UtcNow
                    };
                Save(a);
                Changed?.Invoke();
                return null;
            }

            // An older Linux agent may reconnect while a colour change is pending.
            if (!service && LinuxStation(a) && !PolicyRgbReady(a) &&
                (job?.Kind ?? (n >= 0 ? a.Jobs[n].Kind : null)) is CommandId.RgbPc or CommandId.RgbMouse)
            {
                if (job == null && n >= 0)
                {
                    a.Jobs[n] = a.Jobs[n] with
                    {
                        State = "declined",
                        Result = "Агент Linux не поддерживает команды OpenRGB.",
                        Updated = DateTimeOffset.UtcNow
                    };
                    Save(a);
                    Changed?.Invoke();
                }
                else
                    Save(a);
                return null;
            }

            if (service && (job ?? (n >= 0 ? a.Jobs[n] : null)) is { } guestJob && GuestConnection.IsGuest(guestJob.Origin) &&
                (guestJob.Id != guestPermit || !GuestConnection.Valid(guestJob) ||
                guestJob.Origin == GuestConnection.ConsoleOrigin && (!CurrentConsoleAgent(a) || !a.FixesReady ||
                    !a.ApexNetworkReady || guestJob.Actor == "zapret-warp" && !a.WarpFallbackReady) ||
                a.ServiceVersion != ReleaseVersion.Current ||
                job == null && DateTimeOffset.UtcNow - guestJob.Created > TimeSpan.FromSeconds(15)))
            {
                if (job == null)
                {
                    a.Jobs[n] = guestJob with
                    {
                        State = "declined",
                        Result = "Гостевой доступ к сети больше не подтверждён.",
                        Updated = DateTimeOffset.UtcNow
                    };
                    Changed?.Invoke();
                }

                Save(a);
                return null;
            }

            // A station can change its public address between request and dispatch.
            // Do not redeliver a blocked command or relabel work that may be running.
            if (MaintenanceJobs.StartsZapret(job?.Kind ?? (n >= 0 ? a.Jobs[n].Kind : null)) && !ZapretAllowed(id))
            {
                if (job == null && n >= 0)
                {
                    a.Jobs[n] = a.Jobs[n] with
                    {
                        State = "declined",
                        Result = "Запуск Zapret отклонён. Для текущего внешнего IP не подтверждён регион Россия.",
                        Updated = DateTimeOffset.UtcNow
                    };
                    Save(a);
                    Changed?.Invoke();
                }
                else
                    Save(a);
                return null;
            }

            if (service && (job ?? (n >= 0 ? a.Jobs[n] : null)) is { } usb && (MaintenanceJobs.UsbReconnect(usb.Kind) ||
                MaintenanceJobs.KeyboardSupport(usb.Kind)) && (a.ServiceVersion != ReleaseVersion.Current ||
                LinuxStation(a) || usb.Origin != F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin ||
                usb.Kind == MaintenanceJobs.KeyboardInstall && job == null && !KeyboardReady(a, usb.KeyboardModel, usb.KeyboardInstance) || usb.Color != null ||
                usb.BrowserChanges != null || usb.RestartConsent != null || usb.RestartReason != null))
            {
                // A delivered job may already be executing. Withhold it without rewriting the result.
                if (job == null)
                {
                    a.Jobs[n] = usb with
                    {
                        State = "declined",
                        Result = "Для обслуживания устройства нужны подтверждение администратора и актуальная служба F5 для Windows.",
                        Updated = DateTimeOffset.UtcNow
                    };
                    Changed?.Invoke();
                }

                Save(a);
                return null;
            }

            if (service && a.ServiceVersion != ReleaseVersion.Current &&
                (job?.Kind ?? (n >= 0 ? a.Jobs[n].Kind : null)) == MaintenanceJobs.Faceit)
            {
                if (job == null && n >= 0)
                    a.Jobs[n] = a.Jobs[n] with
                    {
                        State = "declined",
                        Result = "Для FACEIT AC требуется актуальная служба F5.",
                        Updated = DateTimeOffset.UtcNow
                    };
                Save(a);
                Changed?.Invoke();
                return null;
            }

            if (service && a.ServiceVersion != ReleaseVersion.Current &&
                MaintenanceJobs.NetworkStop(job?.Kind ?? (n >= 0 ? a.Jobs[n].Kind : null)))
            {
                if (job == null && n >= 0)
                {
                    a.Jobs[n] = a.Jobs[n] with
                    {
                        State = "declined",
                        Result = "Для остановки требуется актуальная служба F5.",
                        Updated = DateTimeOffset.UtcNow
                    };
                    Save(a);
                    Changed?.Invoke();
                }
                else
                    Save(a);
                return null;
            }

            if (service && !RgbSdkProvisioning.Supported(a.ServiceVersion))
            {
                if (job?.Kind == RgbSdkProvisioning.Command)
                {
                    Save(a);
                    return null;
                }

                if (job == null && n >= 0 && a.Jobs[n].Kind == RgbSdkProvisioning.Command)
                {
                    a.Jobs[n] = a.Jobs[n] with
                    {
                        State = "declined",
                        Result = "Для загрузки SDK требуется Service 1.1.16.",
                        Updated = DateTimeOffset.UtcNow
                    };
                    Save(a);
                    Changed?.Invoke();
                    return null;
                }
            }

            // A delivered job can itself make the desktop busy. Never rewrite its result during a retry.
            if (service && (job ?? (n >= 0 ? a.Jobs[n] : null)) is { } managed && ManagedCommand(managed.Kind) &&
                (a.ServiceVersion != ReleaseVersion.Current || LinuxStation(a) ||
                !ManagedApplications.Allowed(managed) && !DesktopApps.Allowed(managed) ||
                job == null && ManagedBlock(a, managed.Kind) != null))
            {
                if (job == null)
                {
                    a.Jobs[n] = managed with
                    {
                        State = "declined",
                        Result = "Для управления приложением нужны актуальная служба F5 и доступный рабочий стол Windows.",
                        Updated = DateTimeOffset.UtcNow
                    };
                    Changed?.Invoke();
                }

                Save(a);
                return null;
            }

            if (job == null && n >= 0 && DesktopApps.Valid(a.Jobs[n].Kind) && (!AppReady(a, a.Jobs[n].Kind) ||
                !DesktopApps.Allowed(a.Jobs[n])))
            {
                a.Jobs[n] = a.Jobs[n] with
                {
                    State = "declined",
                    Result = "Станция больше не готова к запуску приложения.",
                    Updated = DateTimeOffset.UtcNow
                };
                Save(a);
                return null;
            }

            if (job == null && n >= 0 && service && MaintenanceJobs.NeedsAutomation(a.Jobs[n].Kind) &&
                a.Jobs[n].MouseAfterGHub == null && !CanAutomate(a))
            {
                a.Jobs[n] = a.Jobs[n] with
                {
                    State = "declined",
                    Result = "FlaUI Worker потерял готовность до передачи задания. Проверьте состояние на ПК и повторите запуск.",
                    Updated = DateTimeOffset.UtcNow
                };
                Save(a);
                Changed?.Invoke();
                return null;
            }

            if (job == null && n >= 0 && a.Jobs[n].Kind == BrowserModes.OverrideCommand &&
                !BrowserModes.CanOverride(a.BrowserModes, a.Jobs[n].BrowserChanges))
            {
                Save(a);
                return null;
            }

            if (job == null && n >= 0 && BrowserModes.Command(a.Jobs[n].Kind) &&
                !BrowserModes.ReadyForCommand(a.Jobs[n].Kind, a.BrowserModes))
            {
                Save(a);
                return null;
            }

            if (job == null && n >= 0 && (a.Jobs[n].Kind == CommandId.UpdateSteam ||
                LauncherWorkflow.FromKind(a.Jobs[n].Kind) != null && (!LauncherPilotAllowed(a, a.Jobs[n].Kind) ||
                a.Jobs[n].Origin != F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin)))
            {
                a.Jobs[n] = a.Jobs[n] with
                {
                    State = "declined",
                    Result = "Допуск пилота обслуживания лаунчера больше не подтверждён.",
                    Updated = DateTimeOffset.UtcNow
                };
                Save(a);
                Changed?.Invoke();
                return null;
            }

            // Ответ мог потеряться уже после запуска клиента. Повторно не выдаём даже
            // при перезапуске службы. Запрос отмены приходит отдельно в CancelJobId.
            if (job != null && OneShotGame(job.Kind))
            {
                Save(a);
                return null;
            }

            if (job == null && n >= 0 && GameRecovery.Guide(a.Jobs[n].Kind) != null && (!GameWindowValid(id, a.Jobs[n]) ||
                !UpdateAllowed(a, a.Jobs[n].Kind)))
            {
                a.Jobs[n] = a.Jobs[n] with
                {
                    State = "declined",
                    Result = "Окно обслуживания или свежее наблюдение игры больше не подтверждены. Требуется новое решение оператора.",
                    Updated = DateTimeOffset.UtcNow
                };
                Save(a);
                Changed?.Invoke();
                return null;
            }

            if (service && n >= 0 && a.Jobs[n].RestartConsent == "silent" && (heartbeat?.RestartConsentReady != true ||
                !Version.TryParse(heartbeat.Version, out var restartVersion) || restartVersion < new Version(1, 1, 7)))
            {
                a.Jobs[n] = a.Jobs[n] with
                {
                    State = "declined",
                    Result = "Для перезагрузки без уведомления требуется Service 1.1.7.",
                    Updated = DateTimeOffset.UtcNow
                };
                Save(a);
                Changed?.Invoke();
                return null;
            }

            if (job == null && n >= 0 && a.Jobs[n].RestartConsent == "ask" && heartbeat?.RestartConsentReady != true)
            {
                a.Jobs[n] = a.Jobs[n] with
                {
                    State = "declined",
                    Result = "Служба не поддерживает диалог согласования. Обновите службу или отдельно подтвердите срочную перезагрузку.",
                    Updated = DateTimeOffset.UtcNow
                };
                Save(a);
                Changed?.Invoke();
                return null;
            }

            if (job != null && job.Kind == CommandId.DeviceTestLocal && ((s ?? a.Snapshot)?.PeripheralHealthReady != true ||
                !interactiveReady))
            {
                Save(a);
                return null;
            }

            if (job != null && job.Kind == OpenRgbCommand.Kind &&
                (!OpenRgbCommand.Ready(a.Snapshot?.Rgb, job.Color, DateTimeOffset.UtcNow) ||
                !remoteCommands && (a.Snapshot?.MaintenanceAllowed != true || !sessionValid)))
            {
                Save(a);
                return null;
            }

            if (job != null && MaintenanceJobs.SignalRgb(job.Kind) && (!SignalReady(a.Snapshot) ||
                !remoteCommands && (a.Snapshot?.MaintenanceAllowed != true || !sessionValid)))
            {
                Save(a);
                return null;
            }

            if (job != null && GameRecovery.Guide(job.Kind) != null && ((s ?? a.Snapshot)?.GameRecoveryReady != true ||
                !interactiveReady))
            {
                Save(a);
                return null;
            }

            if (job != null && LauncherReview.Valid(job.Kind) &&
                !LauncherReview.SupportsKind(job.Kind, (s ?? a.Snapshot)?.AgentVersion))
            {
                Save(a);
                return null;
            }

            if (job != null && job.Kind == CommandId.AgentFullscreen &&
                !MaintenanceJobs.SupportsFullscreen((s ?? a.Snapshot)?.AgentVersion))
            {
                Save(a);
                return null;
            }

            if (job == null && n >= 0 && (a.Jobs[n].Kind != CommandId.DeviceTestLocal ||
                ((s ?? a.Snapshot)?.PeripheralHealthReady == true && interactiveReady)) &&
                (a.Jobs[n].Kind != CommandId.AgentFullscreen ||
                MaintenanceJobs.SupportsFullscreen((s ?? a.Snapshot)?.AgentVersion)) &&
                (a.Jobs[n].Kind != OpenRgbCommand.Kind ||
                (OpenRgbCommand.Ready(a.Snapshot?.Rgb, a.Jobs[n].Color, DateTimeOffset.UtcNow) && (remoteCommands ||
                a.Snapshot?.MaintenanceAllowed == true && sessionValid))) && (!MaintenanceJobs.SignalRgb(a.Jobs[n].Kind) ||
                (SignalReady(a.Snapshot) && (remoteCommands ||
                a.Snapshot?.MaintenanceAllowed == true && sessionValid))) && (GameRecovery.Guide(a.Jobs[n].Kind) == null ||
                ((s ?? a.Snapshot)?.GameRecoveryReady == true && interactiveReady)) &&
                (!LauncherReview.Valid(a.Jobs[n].Kind) ||
                LauncherReview.SupportsKind(a.Jobs[n].Kind, (s ?? a.Snapshot)?.AgentVersion)) && (!service ||
                !a.Jobs[n].Kind.StartsWith("update-") ||
                ReleaseVersion.ServiceCompatible(heartbeat?.Version)) && (a.Jobs[n].Kind != CommandId.UpdateSoftwareScan ||
                MaintenanceJobs.SupportsSoftwareRefresh(heartbeat?.Version)) && (!MaintenanceJobs.Fix(a.Jobs[n].Kind) ||
                heartbeat?.FixesReady == true) && (a.Jobs[n].Kind != MaintenanceJobs.BrowserRollback ||
                heartbeat?.BrowserRollbackReady == true) && (!MaintenanceJobs.GameNetwork(a.Jobs[n].Kind) ||
                heartbeat?.GameNetworkReady == true) && (!MaintenanceJobs.BootHealth(a.Jobs[n].Kind) ||
                heartbeat?.BootHealthReady == true) && (!MaintenanceJobs.StorageHealth(a.Jobs[n].Kind) ||
                heartbeat?.StorageHealthReady == true) && (!MaintenanceJobs.Servicing(a.Jobs[n].Kind) ||
                heartbeat?.WindowsServicingReady == true) && (!MaintenanceJobs.WindowsHealth(a.Jobs[n].Kind) ||
                heartbeat?.WindowsHealthReady == true) && (!MaintenanceJobs.ZapretNetworkFix(a.Jobs[n].Kind) ||
                heartbeat?.ApexNetworkReady == true) && (!MaintenanceJobs.WarpFix(a.Jobs[n].Kind) ||
                a.WarpFallbackReady) && (!MaintenanceJobs.PackageStage(a.Jobs[n].Kind) ||
                heartbeat?.ZapretStageReady == true) && (a.Jobs[n].Kind != CommandId.UpdateSteam ||
                MaintenanceJobs.SupportsSteamUpdate(heartbeat?.Version)) && (!MaintenanceJobs.Restart(a.Jobs[n].Kind) ||
                MaintenanceJobs.SupportsRestart(heartbeat?.Version)) && (a.Jobs[n].Kind != CommandId.RestartFirmware ||
                heartbeat?.FirmwareRestartReady == true))
            {
                job = a.Jobs[n] with
                {
                    State = "delivered",
                    Updated = DateTimeOffset.UtcNow,
                    GameDeliveredAt = OneShotGame(a.Jobs[n].Kind) ? DateTimeOffset.UtcNow : null
                };
                a.Jobs[n] = job;
                Changed?.Invoke();
            }

            Save(a);
            return job;
        }
    }
}
