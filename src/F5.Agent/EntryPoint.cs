using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Styling;
using FluentAvalonia.Styling;

namespace F5.AgentInternal;
internal static class EntryPoint {
    internal static bool Tray, Managed;
    internal static EventWaitHandle? RevealSignal;
    internal static Func<Avalonia.Controls.Window>? WindowFactory;
    internal static int RunWindow(Func<Avalonia.Controls.Window> factory){WindowFactory=()=>ProtectedAutomation.Observe(factory());return AppBuilder.Configure<AgentApplication>().UsePlatformDetect().StartWithClassicDesktopLifetime([], Avalonia.Controls.ShutdownMode.OnMainWindowClose);}
    [STAThread] public static int Main(string[] args){
        if(args is ["--service-console-probe",var consoleRoot,var consoleStamp,var consoleTarget])return Automation.ServiceConsoleGuard.Probe(consoleRoot,consoleStamp,consoleTarget);
        if(args is ["--agent-mode",var guardedMode,var guardChannel])return ProtectedAutomation.Run(guardedMode,guardChannel,Main);
        if(args is ["--studio-uia-worker",var studioParent,var studioStarted])return Automation.Program.StudioUiaWorker(studioParent,studioStarted);
        if(args is ["--studio-uia-self-test"]){Automation.Program.StudioWatchdogSelfTest().GetAwaiter().GetResult();return Automation.Program.RecordingSelfTest();}
        if(args is ["--installer-uia-worker",var installerParent,var installerStarted,var job,var channel])return Automation.Program.InstallerWorker(installerParent,installerStarted,job,channel);
        if(args is ["--installer-uia-self-test"]){Automation.Program.InstallerWatchdogSelfTest().GetAwaiter().GetResult();return 0;}
        if(args is ["--installer-msaa-self-test"])return Automation.Program.MsaaSelfTest();
        if(args is ["--guest-uia-worker",var parent,var started,var budget])return GuestUiaIsolation.Worker(parent,started,budget);
        if(args is ["--recorder-uia-worker",var recorderParent,var recorderStarted,var recorderBudget])return GuestUiaIsolation.Worker(recorderParent,recorderStarted,recorderBudget,recorder:true);
        if(args is ["--recovery-uia-worker",var recoveryParent,var recoveryStarted,var recoveryBudget])return GuestUiaIsolation.Worker(recoveryParent,recoveryStarted,recoveryBudget,recovery:true);
        if(args is ["--guest-uia-self-test"]){GuestUiaIsolation.SelfTestAsync().GetAwaiter().GetResult();return 0;}
        if(args is ["--guest-pointer-preview",var speed,var mouseOwner])return GuestDisplayPreview.Worker(speed,mouseOwner,pointer:true);
        if(args is ["--guest-display-preview",var request,var owner])return GuestDisplayPreview.Worker(request,owner);
        if(args is ["--download-self-test"]){DownloadMonitor.SelfTest().GetAwaiter().GetResult();return 0;}
        if(args is ["--inspector-self-test"]){
            InspectorQuery.SelfTest();
            GuestTimer.SelfTest();
            StationOverviewTests.Run();
            GameProfileTests.Run();
            ViewBindingTests.Run();
            return 0;
        }
        if(args is ["--desktop-layout-self-test"]){
            var stage="shared desktop layout";
            try{
                F5.Shared.DesktopLayout.SelfTest();
                DesktopRead.SelfTest();
                DesktopContentTransfer.CaptureSelfTest();
                stage="exact shortcut synchronization";DesktopContentTransfer.ExactSelfTest();
                stage="desktop folders";DesktopFolderStage.SelfTest();
                DesktopBackgroundCapture.SelfTest();
                DesktopPrograms.SelfTest();
                stage="window placement";Ui.LayoutSelfTest();
                // Geometry.Parse uses the platform render interface. Initialise Avalonia
                // without the desktop lifetime, so no Agent window or tray is created.
                stage="Avalonia platform initialization";
                AppBuilder.Configure<AgentApplication>().UsePlatformDetect().SetupWithoutStarting();
                stage="Lighting interaction";LocalWindow.LightingPermissionSelfTest();
                stage="Neon vector icons";NeonUi.SelfTest();
                Console.WriteLine("PASS: Neon vector icons");
                stage="Agent button themes";AgentButtonTheme.SelfTest();
                stage="guest club";GuestClubPage.SelfTest();
                return 0;
            }catch(Exception e){Console.Error.WriteLine($"FAIL: {stage}: {e}");return 1;}
        }
        if(args is ["--guest-ai-capabilities"]){GuestCapabilityInventory.Export(Console.Out);return 0;}
        if(args is ["--guest-ai-audit-fixtures"]){GuestAiAudit.Export(Console.Out);return 0;}
        if(args is ["--guest-ai-audit-run",var auditContext,var auditOutput])
            return GuestAiBenchmark.Run(auditContext,auditOutput,Console.Out).GetAwaiter().GetResult();
        if(args is ["--guest-profile-self-test"]){
            Automation.ServiceConsoleGuard.SelfTest();
                WindowsSessionBoundary.SelfTest();ProtectedAutomation.SelfTest();GuestCapabilityInventory.SelfTest();
            try{
                ActivityPresentationTests.Run();
                JobCancellationTests.Run();
                GuestSteamLan.SelfTest();GuestScenarioClient.SelfTest();Setup.GuestScenarioTrust.SelfTest();GuestScenarioRecorder.SelfTest();F5.Shared.GuestPresetExchange.SelfTest();return GuestProfile.SelfTest();
            }catch(Exception e){Console.Error.WriteLine(e);return 1;}
        }
        if(args is ["--standard-client-check"])return StandardAgent.VerifyChild();
        if(args is ["--migration-self-test"]){StandardAgent.SelfTest();AgentShutdownTests.Run();LocalWindow.RequestLifetimeSelfTest();F5.Shared.DirectorySwap.SelfTest();F5.Shared.UpdaterTransitionKit.SelfTest();F5.Shared.ConnectionRetry.SelfTest();Setup.SetupForm.MigrationMetadataSelfTest();ManagedEnrollment.SelfTest();F5.Shared.LocalTransport.SelfTestAsync().GetAwaiter().GetResult();F5.Shared.EventJournal.SelfTestAsync().GetAwaiter().GetResult();F5.Shared.DurableJobJournal.SelfTestAsync().GetAwaiter().GetResult();return 0;}
        if(args is ["--rgb-sdk-self-test"]){StartupInspection.SelfTest();GHubPreferences.SelfTest();GHubSettings.SelfTest();F5.Shared.RgbSdkProvisioning.SelfTest();Lighting.SdkContractSelfTest();OpenRgbSdk.SelfTest();return 0;}
        if(args is ["--scenario-self-test"]){StartupInspection.SelfTest();GHubPreferences.SelfTest();GHubSettings.SelfTest();Automation.Program.AppSelfTest();Cs2GsiCollector.SelfTest();DotaGsiCollector.SelfTest();FrameCollector.SelfTest();SteamGameVerification.SelfTest();LauncherGameVerification.SelfTest();RgbLocal.SelfTest();F5.Shared.BrowserModes.SelfTest();F5.Shared.RgbSdkProvisioning.SelfTest();Lighting.SdkContractSelfTest();OpenRgbSdk.SelfTest();RgbRecovery.SelfTest();return Automation.Program.RunMode(["--self-test"]);}
        if(args is ["--guest-scenario-recorder"])return GuestWindowExplorer.RecorderDesktop()?RunWindow(GuestScenarioRecorder.CreateWindow):3;
        if(args is ["--worker-job" or "--record-window",var demand]&&Guid.TryParseExact(demand,"N",out _))return Automation.Program.RunMode(args);
        if(args is ["--worker"])return Automation.Program.RunMode([]);
        if(args is ["--studio"])return Automation.Program.RunMode(["--studio"]);
        if(args is ["--local-operation",var kind,var requestId])return LocalAdmin.Run(kind,requestId).GetAwaiter().GetResult();
        if(args is ["--setup"] or ["--station-upgrade"]){
            // Managed station maintenance cannot be opened directly by a guest account.
            var installed=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"F5-DeviceOps-Service");
            var registered=Path.Combine(AgentDefaults.Files.UserFolder,AgentDefaults.Files.Settings);
            if(Directory.Exists(installed)||File.Exists(registered)){using var identity=System.Security.Principal.WindowsIdentity.GetCurrent();if(!new System.Security.Principal.WindowsPrincipal(identity).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator))return 3;}
            return Setup.Program.RunMode(args is ["--station-upgrade"]?args:[]);
        }
        if(args is ["--managed-install",_] or ["--managed-install-stdin"] or ["--managed-updater-replace",_,_,_,_] or ["--managed-updater-handoff"] or ["--managed-legacy-transition"])return Setup.Program.RunMode(args);
        if(args.Any(x=>x is not ("--tray" or "--managed")))return 2;
        if(StandardAgent.Relaunched(args))return 0;
        Tray=args.Contains("--tray");Managed=args.Contains("--managed");
        using var signal=new EventWaitHandle(false,EventResetMode.AutoReset,@"Local\F5DeviceOpsAgent.Reveal");
        using var mutex=new Mutex(true,"F5DeviceOpsAgent",out var first);
        if(!first){if(!Tray)signal.Set();return 0;}
        RevealSignal=signal;
        try{return AppBuilder.Configure<AgentApplication>().UsePlatformDetect().StartWithClassicDesktopLifetime(args, Avalonia.Controls.ShutdownMode.OnExplicitShutdown);}
        finally{RevealSignal=null;}
    }
}
/// <summary>Создаёт интерактивное окно по запросу либо подключает агента в фоне после входа и обновления.</summary>
public sealed class AgentApplication : Avalonia.Application
{
    RegisteredWaitHandle? revealWait;
    LocalWindow? station;

    /// <summary>Применяет тему ко всем окнам, включая отложенное первое открытие из трея.</summary>
    public override void Initialize()
    {
        RequestedThemeVariant = ThemeVariant.Dark;
        Styles.Add(new FluentAvaloniaTheme { CustomAccentColor = Avalonia.Media.Color.Parse("#BCAEFF") });
    }

    /// <summary>Отделяет запуск окна установщика или студии от жизненного цикла станции.</summary>
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            if (EntryPoint.WindowFactory is { } factory)
                desktop.MainWindow = factory();
            else
                StartStation(desktop);
        }
        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>Подписывает агент на явное открытие, не показывая окно даже на один кадр при запуске в трее.</summary>
    void StartStation(IClassicDesktopStyleApplicationLifetime desktop)
    {
        station = new LocalWindow(desktop);
        station.InitTray();
        if (EntryPoint.RevealSignal is { } signal)
        {
            revealWait = ThreadPool.RegisterWaitForSingleObject(signal, OnRevealRequested, station, Timeout.Infinite, false);
            desktop.Exit += (_, _) => revealWait?.Unregister(null);
        }

        // ClassicDesktopStyleApplicationLifetime automatically shows MainWindow on startup.
        // OnExplicitShutdown keeps the connection alive with no visible windows.
        if (EntryPoint.Tray)
            station.StartInTray();
        else
            desktop.MainWindow = station;
    }

    /// <summary>Обрабатывает повторный ручной запуск в UI-потоке основного экземпляра.</summary>
    static void OnRevealRequested(object? state, bool timedOut)
    {
        if (!timedOut && state is LocalWindow window)
            Avalonia.Threading.Dispatcher.UIThread.Post(window.Reveal);
    }
}
