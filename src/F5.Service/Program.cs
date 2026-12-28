using StationFiles = F5.Shared.DeviceOpsDefaults.Station;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using F5.Shared;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.WindowsServices;
using Microsoft.Extensions.Logging;

if(args is ["--restart-evidence-self-test"]){RestartEventCollector.SelfTest();Console.WriteLine("PASS: restart event parsing, boot boundaries, merge and queue");return;}
if(args is ["--station-policy-self-test"]){await F5.Network.NetworkSetup.SelfTest();DesktopLayout.SelfTest();BrowserPolicy.SelfTest();BrowserModes.SelfTest();LauncherWorkflow.SelfTest();return;}
if(args is ["--ssh-observation-self-test"]){StationAddressReports.SelfTest();return;}
if(args is ["--game-inventory-self-test"]){LauncherInventory.SelfTest();GameManifestReader.SelfTest();SoftwareInventory.GameInventorySelfTest();return;}
if(args is ["--automation-state-self-test"]){MsiLightingServices.SelfTest();InteractiveInstall.SelfTest();return;}
if(args is ["--network-package-self-test"]){StationProvisioning.SelfTest();OpenRgbPackage.SelfTest();CabinetKeepAlive.SelfTest();UpdateSshRepair.SelfTest();NetworkMonitor.AddressCheckSelfTest();InteractiveInstall.SelfTest();await F5.Network.NetworkSetup.SelfTest();BrowserPolicy.SelfTest();F5.Network.ZapretPackageStage.SelfTest();await AppDispatch.SelfTest();SshManagement.SelfTest();StationCompatibility.SelfTest();StationStateProbe.SelfTest();StationPreparation.SelfTest();StationAddressReports.SelfTest();WindowsHealth.SelfTest();WindowsServicing.SelfTest();StorageHealth.SelfTest();BootHealth.SelfTest();GameNetworkDiagnostic.SelfTest();BrowserPolicyRollback.SelfTest();NetworkMonitor.SelfTest();WebsitePolicyAgent.SelfTest();ResultRetry.SelfTest();ConnectionRetry.SelfTest();ServiceTransport.SelfTest();ServiceRecovery.SelfTest();SoftwareRefreshSchedule.SelfTest();JobSignal.SelfTest();await LocalTransport.SelfTestAsync();await GuestConsoleBridge.SelfTest();await EventJournal.SelfTestAsync();await ComponentEventSpool.SelfTestAsync();UpdaterEvidence.SelfTest();await DurableJobJournal.SelfTestAsync();await RestartOperation.SelfTestAsync();RestartEventCollector.SelfTest();PeripheralInventory.SelfTest();KeyboardSupport.SelfTest();RgbRuntime.SelfTest();FaceitRepair.SelfTest();SoftwareInventory.SelfTest();LauncherInventory.SelfTest();GameManifestReader.SelfTest();SoftwareInventory.GameInventorySelfTest();AntiCheatInventory.SelfTest();return;}
var builder=Host.CreateApplicationBuilder(args);
builder.Services.AddWindowsService(o=>o.ServiceName=StationFiles.ServiceName);
builder.Services.AddSingleton(new GuestInternetSessionWitness(TimeProvider.System));
// Только зарегистрированная служба Windows получает события смены сеанса.
// При запуске из консоли остаётся штатный lifetime без выдачи разрешений.
if (OperatingSystem.IsWindows() && WindowsServiceHelpers.IsWindowsService())
    builder.Services.AddSingleton<IHostLifetime, GuestInternetWitnessLifetime>();
builder.Services.AddHostedService<Worker>();
await builder.Build().RunAsync();
