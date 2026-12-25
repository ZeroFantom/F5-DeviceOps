"""Static source layout/packaging contract, not .NET compilation or IPC runtime test."""
from pathlib import Path
import xml.etree.ElementTree as ET
p=Path(__file__).resolve().parents[1]
projects={Path(x.attrib['Path']).parent.name for x in ET.parse(p/'F5.DeviceOps.slnx').getroot().findall('Project')}
assert projects=={'F5.Shared','F5.Server','F5.Agent','F5.Service','F5.Updater'},projects
for name in ['F5.ControlCenter','F5.Setup','F5.Automation']: assert not (p/'src'/name).exists()
for file in ['scripts/Build.ps1','scripts/Package-Windows.ps1']:
 s=(p/file).read_text();assert "@('Server','Agent','Service','Updater')" in s
assert not any('AddWindowsService' in f.read_text() for f in (p/'src/F5.Server').rglob('*.cs') if not {'bin','obj'}.intersection(f.parts))
agent=p/'src/F5.Agent'
window_files=sorted(agent.rglob('LocalWindow*.cs'))
assert {x.name for x in window_files} >= {'LocalWindow.cs','LocalWindow.Pages.cs','LocalWindow.Inventory.cs','LocalWindow.Maintenance.cs','LocalWindow.Polling.cs','LocalWindow.Registration.cs','LocalWindow.Security.cs','LocalWindow.Transport.cs'}
s='\n'.join(x.read_text(encoding='utf-8-sig') for x in window_files)
assert 'NamedPipeClientStream' in s and 'new HttpClient' not in s and 'new JobSignal' not in s
assert 'NamedPipeClientStream' in (agent/'Presentation/Admin/Connection/LocalWindow.Transport.cs').read_text(encoding='utf-8-sig')
assert 'NamedPipeClientStream' not in (agent/'Presentation/Admin/LocalWindow.cs').read_text(encoding='utf-8-sig')
assert 'Ui.ActionButton(label,primary,wrap:true)' in (agent/'Presentation/Admin/LocalWindow.cs').read_text(encoding='utf-8-sig')
assert 'Ui.LayoutSelfTest()' in (agent/'EntryPoint.cs').read_text(encoding='utf-8-sig')
assert 'NeonUi.SelfTest()' in (agent/'EntryPoint.cs').read_text(encoding='utf-8-sig')
dashboard=(agent/'Presentation/Admin/LocalWindow.Dashboard.cs').read_text(encoding='utf-8-sig')
assert 'NeonUi.IconLabel(name' in dashboard and 'StationArt.Illustration' in dashboard
# Both roles share one header. A busy station must expire stale network data, too.
shell=(agent/'Presentation/Admin/LocalWindow.cs').read_text(encoding='utf-8-sig')
network=(agent/'Presentation/Admin/Operations/LocalWindow.Network.cs').read_text(encoding='utf-8-sig')
poll=(agent/'Presentation/Admin/Connection/LocalWindow.Polling.cs').read_text(encoding='utf-8-sig')
assert 'head.Children.Add(networkStrip)' in shell and 'head.Children.Add(chrome)' in shell
assert 'UpdateNetworkBadges(data.NetworkBadges)' in poll and 'ExpireNetworkBadges();' in poll
assert all(x in network for x in ('PublicIp','CountryCode','Region','Zapret','Warp','Vpn'))
# Local confirmations and file selection belong to the same Agent shell.
for part in ('LocalWindow.Applications','LocalWindow.Playback','LocalWindow.Maintenance','TransferPanel.Picker'):
 code=next(agent.rglob(part+'.cs')).read_text(encoding='utf-8-sig')
 assert 'ShowInteractionAsync(' in code and 'new Window' not in code and '.ShowDialog' not in code,part
assert 'guest.TimerBadge' in shell and 'shutdown.Step("interactions",DismissAllInteractions)' in shell
assert 'shutdown.Commit(StopForShutdown)' in shell
assert 'Browsers = "Браузеры"' in (p/'src/F5.Shared/Configuration/DeviceOpsDefaults.Agent.cs').read_text()
assert 'New(Pages.Browsers)' in (agent/'Presentation/Admin/LocalWindow.Pages.cs').read_text(encoding='utf-8-sig')
launcher=(agent/'Presentation/Guest/Rooms/GuestLanWindow.cs').read_text(encoding='utf-8-sig')
assert 'GuestLanWindow : UserControl' in launcher and 'Content=BuildShell(' in launcher
assert 'GuestHost' in (agent/'Presentation/Admin/LocalWindow.cs').read_text(encoding='utf-8-sig')
assert 'ИИ-помощник' in (agent/'Presentation/Guest/Rooms/GuestLanWindow.Navigation.cs').read_text(encoding='utf-8-sig')
assert 'usageChart.Record(usage)' in (agent/'Presentation/Admin/Connection/LocalWindow.Polling.cs').read_text(encoding='utf-8-sig')
assert 'SubscribeRelay' in (p/'src/F5.Server/Hubs/F5RealtimeHub.cs').read_text()
service=p/'src/F5.Service'
assert 'relay:true' in (service/'Runtime/Worker.cs').read_text()
assert 'AddHostedService<Worker>' in (service/'Program.cs').read_text()
assert 'sealed class Worker' not in (service/'Program.cs').read_text()
settings=(p/'src/F5.Shared/Configuration/DeviceOpsDefaults.Commands.cs').read_text()
assert 'OperationLock = "operation.lock"' in settings
assert 'StationFiles.OperationLock' in (service/'Runtime/Worker.cs').read_text()
assert 'new HttpRequestMessage' in (service/'Transport/ServiceTransport.cs').read_text()
for method in ['MonitorHardware','MonitorNetwork','RefreshSoftware','MonitorSoftware','FlushComponentLogs','RefreshSsh']:
 assert 'ServiceBackgroundTasks.'+method+'(' in (service/'Runtime/Worker.cs').read_text()
 assert method+'(' in (service/'Runtime/ServiceBackgroundTasks.cs').read_text()
assert 'kit\\agent\\F5.Agent.exe' in (p/'src/F5.Server/Services/Deployment/RemoteDeployment.cs').read_text()
updater=p/'src/F5.Updater'
assert 'static readonly string[] Parts=["agent","service"]' in (updater/'Packages/Package.cs').read_text()
entry=(updater/'Program.cs').read_text()
for selftest in ['Package.SelfTest()', 'Updater.RecoverySelfTest()', 'Updater.SelfVersionTest()']:
 assert selftest in entry
assert 'UpdaterTransitionKit.ExtractVerified(' in (updater/'SelfUpdate/Updater.SelfUpdate.cs').read_text()
assert 'await ConfirmRollback(' in (updater/'Runtime/Updater.cs').read_text()
assert 'static void RestoreComponents(' in (updater/'Recovery/Updater.Recovery.cs').read_text()
assert 'static void Service(bool start)' in (updater/'Platform/Updater.Windows.cs').read_text()
assert 'static void Atomic(' in (updater/'Platform/Updater.Files.cs').read_text()
assert 'WindowsPrincipal' in (p/'src/F5.Service/Transport/LocalAgentBridge.cs').read_text()
assert not list(p.rglob('*.bat'))
print('PASS: unified source/packaging contract (4 Windows runtime projects + shared library; standalone server; IPC relay; no BAT)')

# Desktop repair mode is explicit across both admin UIs and the agent dispatcher.
import json
repair_spec=json.loads((p/'src/F5.Server/wwwroot/openapi.json').read_text(encoding='utf-8-sig'))['paths']['/api/v1/admin/desktop/repair']['post']['requestBody']['content']['application/json']['schema']['properties']['quarantineMissing']
assert repair_spec['type']=='boolean' and repair_spec['default'] is True
for path in ('src/F5.Web/src/features/desktop/DesktopPanel.tsx','src/F5.Server/wwwroot/app.js'):
    source=(p/path).read_text(encoding='utf-8-sig')
    if path.endswith('.tsx'):
        source=''.join(source.split())
        assert 'quarantineMissing:repair&&quarantine' in source and '[quarantine,setQuarantine]=useState(false)' in source
    else:
        assert 'quarantineMissing:false' in source and 'quarantineMissing:true' in source
assert 'r.TaskKind()' in (p/'src/F5.Server/Services/RemoteDesktop/DesktopLayouts.cs').read_text(encoding='utf-8-sig')
assert 'quarantine:job.Kind=="repair"' in (agent/'Presentation/Admin/Operations/LocalWindow.Maintenance.cs').read_text(encoding='utf-8-sig')
assert 'else if(quarantine&&confirmedAbsent)' in (agent/'Desktop/DesktopShortcutRepair.cs').read_text(encoding='utf-8-sig')

# Current batch catalog parity: dedicated browser switches in React, explicit scopes in fallback.
import re
# Check tokens independently of line wrapping and indentation.
react_source=(p/'src/F5.Web/src/features/stations/StationsPanel.tsx').read_text(encoding='utf-8-sig')
command_names=dict(re.findall(r'public const string (\w+) = "([^"]+)";',settings))
def resolve_commands(source, js=False):
    pattern=r'\bcommandId\.(\w+)' if js else r'\bCommandId\.(\w+)'
    return re.sub(pattern, lambda m: repr(command_names[m[1]]) if js else json.dumps(command_names[m[1]]), source)
react=''.join(resolve_commands(react_source,True).split())
html=(p/'src/F5.Server/wwwroot/index.html').read_text(encoding='utf-8-sig')
catalog=''.join((p/'src/F5.Web/src/features/stations/commands/catalog.ts').read_text().split())
catalog=resolve_commands(catalog,True)
entries=catalog.split('constcommands=[',1)[1].split(']asconst;',1)[0]
main_ids=re.findall(r"\['[^']+','([^']+)'\]",entries)
# Controller choice belongs to the Windows agent. Linux retains its own PC colour command.
rgb_windows={'rgb-msi-board','rgb-msi-dram','rgb-mouse','rgb-keyboard-persist'}
extra_rgb={'rgb-setup-msi','rgb-keyboard','rgb-keyboard-restore','rgb-signal-on','rgb-signal-off','rgb-signal-brightness'}
assert {kind for kind in main_ids if kind.startswith('rgb-')}==rgb_windows|{'rgb-pc','rgb-setup-ghub'}|extra_rgb
assert "commandCards.filter(([,key])=>key!=='rgb-pc')" in react
assert 'Контроллер и зона' not in react_source
legacy_ids=re.findall(r'<option value="([^"]+)">',html.split('id="operation">',1)[1].split('</select>',1)[0])
scopes={f'browser-{scope}-{mode}' for scope in ('all','edge','yandex','firefox','chrome') for mode in ('force','normal')}
assert len(main_ids)==len(set(main_ids)) and len(legacy_ids)==len(set(legacy_ids))
# preparation-recheck uses its own single-station read-only endpoint.
assert 'preparation-recheck' in main_ids and 'hardware/preparation-recheck' in (p/'src/F5.Web/src/features/stations/commands/special.ts').read_text()
# Only the primary UI can send a per-browser override payload. The fallback retains the club-wide fix.
assert 'browser-overrides' in main_ids and 'fix-browser-privacy' in main_ids
assert 'browserChanges:privacy?browserChanges:undefined' in react and 'privacy&&!browserChanges.length' in react
# Guest notifications use a separate endpoint, even if a station already has an active job.
notice=''.join((p/'src/F5.Web/src/features/stations/commands/StationNotices.tsx').read_text(encoding='utf-8-sig').split())
assert '<StationNotices' in react and 'busyState={notice?undefined:commandState}' in react
assert '/guest-support/notice' in notice and 'durationSeconds:seconds' in notice and '/jobs/batch' not in notice
assert not {'toast','center'}.intersection(main_ids)
# Process close always uses a dedicated station-bound, live process list and confirmation.
assert 'process-close' in main_ids and '<ProcessesPanel' in react and 'process-close' not in legacy_ids
assert {'network-stop-zapret','network-stop-warp','network-stop-both'} <= set(main_ids)
assert 'fix-faceit-ac' in main_ids and 'fix-faceit-ac' not in legacy_ids and "max={!notice&&processClose?1:limits.stationBatch}" in react
usb_options=catalog.split('constusbOptions=[',1)[1].split(']asconst;',1)[0]
usb_commands=set(re.findall(r"value:'([^']+)'",usb_options))
assert usb_commands=={'usb-reconnect-headset','usb-reconnect-keyboard','usb-reconnect-mouse'}
assert not usb_commands.intersection(legacy_ids)
assert 'keyboardService.has(kind)||usbReconnect?{agentIds:ids,kind,confirmServicing:true' in react
assert 'confirmServicing:servicing.has(kind)' in react
catalog=(p/'src/F5.Shared/Commands/MaintenanceCommandCatalog.cs').read_text(encoding='utf-8-sig')
catalog=resolve_commands("".join(catalog.split()))
assert all(f'Service("{command}","servicing",minutes:2)' in catalog for command in usb_commands)
assert 'rgb-setup-ghub' in main_ids and "kind==='rgb-setup-ghub'" in react
# Chromium diagnostics require the current React station eligibility check.
diagnostics={'chrome-check','chrome-check-steam','chrome-check-discord','chrome-check-youtube'}
assert {name for name in main_ids if name.startswith('chrome-check')}==diagnostics
assert all('"'+name+'"' in resolve_commands((p/'src/F5.Shared/Commands/BrowserAutomation.cs').read_text()) for name in diagnostics)
expected_fallback=(set(main_ids)-diagnostics-extra_rgb-{'fix-browser-privacy-rollback','update-keyboard-check','update-keyboard-cache','update-keyboard-install','update-rgb-sdk','rgb-pc','rgb-setup-ghub','preparation-recheck','browser-overrides','process-close','fix-faceit-ac'})|scopes|{'fix-browser-privacy'}
assert set(legacy_ids)==expected_fallback, f'Batch catalog mismatch: {set(legacy_ids)^expected_fallback}'
assert 'update-steam' not in legacy_ids and {'device-test','inventory'} <= set(legacy_ids)

# The maintenance service must never wake the UWF provider, including read-only queries.
for folder in ('src/F5.Service','src/F5.Shared','src/F5.Updater','src/F5.Agent'):
    for source in (p/folder).rglob('*'):
        if source.suffix.lower() not in ('.cs','.ps1') or {'bin','obj'} & set(source.parts): continue
        assert not re.search(r'UWF_(?:Filter|Volume)|\buwfmgr(?:\.exe)?\b|standardcimv2[\\/]+embedded',source.read_text(encoding='utf-8-sig'),re.I), source
