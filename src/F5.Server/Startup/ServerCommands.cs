using Microsoft.AspNetCore.DataProtection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Net;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Hosting;
using F5.Shared;
using F5.SharedStartup;

/// <summary>Обрабатывает служебные действия до открытия базы, публикации API и запуска фоновых задач.</summary>
internal static class ServerCommands
{
    /// <summary>Возвращает true, когда командная строка полностью обработана без запуска HTTP.</summary>
    internal static async Task<bool> TryRunAsync(string[] args)
    {
        if (args is ["--prepare-openssh-client"] or ["--prepare-openssh-client", "--interactive"])
        {
            Environment.ExitCode = await OpenSshClientSetup.Run(args.Length == 2);
            return true;
        }

        if (args is ["--linux-server-self-test"])
        {
            await LinuxServer.SelfTest();
            return true;
        }

        if (args is ["--langame-vpn-self-test"])
        {
            await LangameVpnSwitch.SelfTest();
            return true;
        }

        if (args is ["--network-traffic-self-test"])
        {
            NetworkTrafficStore.SelfTest();
            return true;
        }

        if (args is ["--station-pool-self-test"])
        {
            GuestInferencePool.SelfTest();
            DeviceUseTests.Run();
            return true;
        }

        if (args is ["--game-trust-self-test"])
        {
            Store.GameTrustSelfTest();
            return true;
        }

        if (args is ["--peripheral-presence-self-test"])
        {
            PeripheralPresenceStore.SelfTest();
            AudioStatusStore.SelfTest();
            return true;
        }

        if (args is ["--startup-diagnostics-self-test"])
        {
            StartupDiagnostics.SelfTest();
            return true;
        }

        if (args is ["--operation-history-self-test"])
        {
            OperationTracker.SelfTest();
            return true;
        }

        if (args is ["--admin-key-self-test"])
        {
            await ServerAdminKey.SelfTest();
            return true;
        }

        if (args is ["--station-diagnostics-self-test"])
        {
            StationDiagnostics.SelfTest();
            StationRecommendations.SelfTest();
            LiveProcesses.SelfTest();
            return true;
        }

        if (args is ["--diagnostic-store-self-test"])
        {
            await DiagnosticStore.SelfTestAsync();
            DependencyDiagnostics.SelfTest();
            return true;
        }

        if (args is ["--worker-diagnostics-self-test"])
        {
            await WorkerDiagnostics.SelfTestAsync();
            return true;
        }

        if (args is ["--api-diagnostics-self-test"])
        {
            await ApiDiagnostics.SelfTestAsync();
            return true;
        }

        if (args is ["--scenario-mcp"])
        {
            await ScenarioMcp.Run(Console.In, Console.Out);
            return true;
        }

        if (args is ["--peripheral-mcp"])
        {
            await ScenarioMcp.Run(Console.In, Console.Out, peripheral: true);
            return true;
        }

        if (args.Length > 0 &&
            args[0] is "--guest-scenario-public-key" or "--guest-scenario-sign" or "--guest-scenario-verify" or
            "--guest-graph-sign" or "--guest-graph-verify")
        {
            Environment.ExitCode = GuestScenarioTool.Run(args);
            return true;
        }

        if (args is ["--software-status-self-test"])
        {
            NetworkPackages.SelfTest();
            await LangameVpnSwitch.SelfTest();
            GameDiagnostics.SelfTest();GameInventoryCatalog.SelfTest();
            GameRepairCatalog.SelfTest();
            LauncherMaintenance.SelfTest();
            LauncherWorkflow.SelfTest();
            Store.LauncherWorkflowSelfTest();
            Store.BatchSelfTest();
            Store.NvidiaAppTermsSelfTest();
            Store.DesktopWaitSelfTest();
            Store.MouseUpdateSelfTest();
            GameRecoveryEvidence.SelfTest();
            Store.GameRecoveryReviewSelfTest();
            Store.TargetGameUpdateSelfTest();
            GameUpdatePlanner.SelfTest();
            GameUpdateReservations.SelfTest();
            ClubStorage.GameBackupSelfTest();
            RgbRecommendation.SelfTest();
            Environment.ExitCode = SoftwareStatus.SelfTest() ? 0 : 1;
            return true;
        }

        if (args is ["--updater-release-self-test"])
        {
            UpdaterSelfRelease.SelfTest();
            return true;
        }

        if(args is ["--seat-preferences-self-test"]){
            SeatPreferences.SelfTest();
            MonitorSources.SelfTest();
            return true;
        }

        if (args is ["--ssh-freshness-self-test"])
        {
            StationSshTrust.SelfTest();
            return true;
        }

        if (args is ["--release-persistence-self-test"]){ReleasePersistenceGate.SelfTest();LegacyTransitionAuthorizations.SelfTest();LegacyTransitionLedger.SelfTest();LegacyPreparationRefresh.SelfTest();return true;}
        if (args is ["--ssh-deployment-self-test"])
        {
            Releases.SelfTest();
            LanIdentity.SelfTest();
            NasLocalDns.SelfTest();
            ClubStorage.TrashSelfTest();
            ClubStorage.InitializationProbeSelfTest();
            await ClubStorage.LocalStorageSelfTest();
            SshDeployment.InitializationIdentitySelfTest();
            await InitializationTls.SelfTest();
            LanPeripheralIdentity.SelfTest();
            LanLabels.SelfTest();
            LanVendor.SelfTest();
            SshDeployment.SelfTest();
            StationSshTrust.SelfTest();
            RemoteDeployment.SelfTest();
            OpenSshClientSetup.SelfTest();
            ServerInitialization.SelfTest();
            InitializationSession.SelfTest();
            InitializationOwner.SelfTest();
            await InitializationEndpoints.SelfTest();
            BootstrapBundles.SelfTest();
            await BootstrapLocalTest.Run();
            StationRecoveryLedger.SelfTest();
            Store.ClubPinSelfTest();
            LocalTls.SelfTest();
            HealthAssessment.SelfTest();
            AdminAiContext.SelfTest();
            AdminAiTools.SelfTest();
            AdminAiStation.SelfTest();
            AdminAiPerformance.SelfTest();
            AdminAiModel.SelfTest();
            AdminAiPolicy.SelfTest();
            LocalAiMemory.SelfTest();
            ComponentInventory.SelfTest();
            EquipmentHistory.PersistenceTest();
            AutomaticPassport.SelfTest();
            FleetInventory.SelfTest();
            SeatPreferences.SelfTest();
            MonitorSources.SelfTest();
            PeripheralConfirmation.SelfTest();
            EquipmentRuntime.SelfTest();
            MaintenanceTrends.SelfTest();
            FleetMaintenance.SelfTest();
            ConfigurationProfiles.SelfTest();
            ClubMap.SelfTest();
            HardwareStore.EquipmentSummaryTest();
            GuestInferencePool.SelfTest();
            DeviceUseTests.Run();
            AiTuning.SelfTest();
            Store.GuestWarmupSelfTest();
            AiPerformance.PersistenceTest();
            AiDownloadSlots.PersistenceTest();
            ModelCacheCatalog.SelfTest().GetAwaiter().GetResult();
            ModelCacheJobs.PersistenceTest();
            ClubRgbProfiles.PersistenceTest();
            DesktopLayouts.DispatchSelfTest();
            StationGroups.SelfTest();
            WebsitePolicies.SelfTest();
            await DownloadPolicies.SelfTest();
            NetworkTrafficStore.SelfTest();
            AltHistory.SelfTest();
            RouterTrafficLimits.SelfTest();
            ClubAnalytics.SelfTest();
            StationCompatibility.SelfTest();
            ClubCompatibilityMonitor.SelfTest();
            ClubCompatibilityPolicy.SelfTest();
            ReleasePersistenceGate.SelfTest();LegacyTransitionAuthorizations.SelfTest();LegacyTransitionLedger.SelfTest();LegacyPreparationRefresh.SelfTest();
            OperationTracker.SelfTest();
            GuestTickets.SelfTest();
            AdminAccounts.SelfTest();
            SignedGuestScenarios.SelfTest();
            GuestScenarioGraph.SelfTest();
            SignedGuestScenarioGraphs.SelfTest();
            GuestGraphLibrary.SelfTest();
            GuestScenarioDraftStore.SelfTest();
            GuestGraphDraftStore.SelfTest();
            GuestScenarioLibrary.SelfTest();
            ServerScenarioTrust.SelfTest();
            GuestFeedback.SelfTest();
            GuestLanGames.SelfTest();
            GuestGamePresets.SelfTest();
            GuestLanRooms.SelfTest();
            GuestGamingTransfers.SelfTest();
            PeripheralAssets.SelfTest();
            PeripheralPresenceStore.SelfTest();
            AudioStatusStore.SelfTest();
            PowerControl.SelfTest();
            GuestAccounts.SelfTest();
            GuestFriends.SelfTest();
            await FaceitLinks.SelfTest();
            return true;
        }

        if (args is ["--telegram-self-test"])
        {
            TelegramWidgets.SelfTest();
            TelegramClub.MenuSelfTest();
            InitializationTelegram.SelfTest();
            StaffInvitations.SelfTest();
            HealthAlerts.PersistenceTest();
            EquipmentAlerts.PersistenceTest();
            GuestTicketAlerts.PersistenceTest();
            if (!TelegramClub.SelfTest())
            {
                Environment.ExitCode = 1;
                return true;
            }

            await TelegramClub.AccountsSelfTest();
            return true;
        }

        if (args is ["--configure-guest-scenario-trust"])
        {
            Environment.ExitCode = ServerScenarioTrust.Run();
            return true;
        }

        if (args is ["--backup-data"] or ["--backup-data", "--interactive"])
        {
            try
            {
                Console.WriteLine("Резервная копия: " + ServerDataSafety.Backup(ServerDataSafety.DataDirectory()));
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("Резервная копия не создана: " + e.Message);
                Environment.ExitCode = 1;
            }

            if (args.Length == 2 && !Console.IsInputRedirected)
            {
                Console.WriteLine("Нажмите Enter, чтобы закрыть окно.");
                Console.ReadLine();
            }

            return true;
        }

        if (args is ["--export-encrypted-backup", var exportSource, var exportArchive])
        {
            byte[]? backupKey = null;
            try
            {
                backupKey = ServerDataSafety.ReadBackupKey();
                ServerDataSafety.ExportEncryptedBackup(exportSource, exportArchive, backupKey);
                Console.WriteLine("Зашифрованный снимок экспортирован и проверен.");
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("Экспорт отклонён: " + e.GetType().Name);
                Environment.ExitCode = 1;
            }
            finally
            {
                if (backupKey != null)
                    CryptographicOperations.ZeroMemory(backupKey);
            }

            return true;
        }

        if (args is ["--verify-encrypted-backup", var verifyArchive])
        {
            byte[]? backupKey = null;
            try
            {
                backupKey = ServerDataSafety.ReadBackupKey();
                ServerDataSafety.VerifyEncryptedBackup(verifyArchive, backupKey);
                Console.WriteLine("Подлинность относительно ключа и целостность архива подтверждены.");
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("Архив не подтверждён: " + e.GetType().Name);
                Environment.ExitCode = 1;
            }
            finally
            {
                if (backupKey != null)
                    CryptographicOperations.ZeroMemory(backupKey);
            }

            return true;
        }

        if (args is ["--stage-encrypted-backup", var encryptedSource, var encryptedDestination])
        {
            byte[]? backupKey = null;
            try
            {
                backupKey = ServerDataSafety.ReadBackupKey();
                ServerDataSafety.StageEncryptedBackup(encryptedSource, encryptedDestination, backupKey);
                Console.WriteLine("Архив расшифрован и проверен в отдельном каталоге. Сервер не запущен. Перед восстановлением сверьте клуб и актуальность регистраций.");
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("Подготовка зашифрованного снимка отклонена. " + e.GetType().Name);
                Environment.ExitCode = 1;
            }
            finally
            {
                if (backupKey != null)
                    CryptographicOperations.ZeroMemory(backupKey);
            }

            return true;
        }

        if (args is ["--stage-backup", var stageSource, var stageDestination])
        {
            try
            {
                ServerDataSafety.StageBackup(stageSource, stageDestination);
                Console.WriteLine("Проверенный снимок подготовлен в отдельном каталоге. Сервер не запущен, действующая база не изменена.");
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("Подготовка снимка отклонена: " + e.GetType().Name);
                Environment.ExitCode = 1;
            }

            return true;
        }

        if (args is ["--verify-backup"])
        {
            try
            {
                ServerDataSafety.VerifyBackup(ServerDataSafety.DataDirectory());
                Console.WriteLine("Целостность резервной копии подтверждена.");
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("Снимок не подтверждён: " + e.GetType().Name);
                Environment.ExitCode = 1;
            }

            return true;
        }

        if (args is ["--backup-if-due", var hoursText])
        {
            try
            {
                if (!int.TryParse(hoursText, System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out var hours) || hours is < 1 or > 720)
                    throw new ArgumentException("Интервал: 1–720 часов.");
                var backup = ServerDataSafety.BackupIfDue(ServerDataSafety.DataDirectory(), hours);
                Console.WriteLine(backup == null ? "Свежая проверенная резервная копия уже существует." : "Резервная копия: " + backup);
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("Плановое копирование не выполнено: " + e.Message);
                Environment.ExitCode = 1;
            }

            return true;
        }

        // Never fall through to a live server when an offline command has missing or extra arguments.
        if (args.Length > 0 &&
            args[0] is "--stage-backup" or "--stage-encrypted-backup" or "--export-encrypted-backup" or
            "--verify-encrypted-backup" or "--verify-backup" or "--backup-data" or "--backup-if-due")
        {
            Console.Error.WriteLine("Неверные аргументы команды резервного копирования. Сервер не запущен.");
            Environment.ExitCode = 1;
            return true;
        }

#if F5_LINUX_UNIFIED
        if (args is not ( [] or ["--urls", _ ] or ["--configured-https"]))
        {
            LinuxRun.InvalidOptions();
            return true;
        }

#endif
        return false;
    }
}
