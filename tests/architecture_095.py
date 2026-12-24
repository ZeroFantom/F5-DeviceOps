"""Static source layout/packaging contract, not .NET compilation or IPC runtime test."""
from pathlib import Path
import xml.etree.ElementTree as ET
p=Path(__file__).resolve().parents[1]
projects={Path(x.attrib['Path']).parent.name for x in ET.parse(p/'F5.DeviceOps.slnx').getroot().findall('Project')}
assert projects=={'F5.Shared','F5.Server','F5.Agent','F5.Service','F5.Updater'},projects
for name in ['F5.ControlCenter','F5.Setup','F5.Automation']: assert not (p/'src'/name).exists()
for file in ['scripts/Build.ps1','scripts/Package-Windows.ps1']:
 s=(p/file).read_text();assert "@('Server','Agent','Service','Updater')" in s
s=(p/'src/F5.Server/Program.cs').read_text();assert 'AddWindowsService' not in s
agent=p/'src/F5.Agent'
window_files=sorted(agent.glob('LocalWindow*.cs'))
assert {x.name for x in window_files} >= {'LocalWindow.cs','LocalWindow.Pages.cs','LocalWindow.Inventory.cs','LocalWindow.Maintenance.cs','LocalWindow.Polling.cs','LocalWindow.Registration.cs','LocalWindow.Security.cs','LocalWindow.Transport.cs'}
s='\n'.join(x.read_text(encoding='utf-8-sig') for x in window_files)
assert 'NamedPipeClientStream' in s and 'new HttpClient' not in s and 'new JobSignal' not in s
assert 'NamedPipeClientStream' in (agent/'LocalWindow.Transport.cs').read_text(encoding='utf-8-sig')
assert 'NamedPipeClientStream' not in (agent/'LocalWindow.cs').read_text(encoding='utf-8-sig')
assert 'Ui.ActionButton(label,primary,wrap:true)' in (agent/'LocalWindow.cs').read_text(encoding='utf-8-sig')
assert 'Ui.LayoutSelfTest()' in (agent/'EntryPoint.cs').read_text(encoding='utf-8-sig')
assert 'NeonUi.SelfTest()' in (agent/'EntryPoint.cs').read_text(encoding='utf-8-sig')
dashboard=(agent/'LocalWindow.Dashboard.cs').read_text(encoding='utf-8-sig')
assert 'NeonUi.IconLabel(name' in dashboard and 'StationArt.Illustration' in dashboard
# Both roles share one header. A busy station must expire stale network data, too.
shell=(agent/'LocalWindow.cs').read_text(encoding='utf-8-sig')
network=(agent/'LocalWindow.Network.cs').read_text(encoding='utf-8-sig')
poll=(agent/'LocalWindow.Polling.cs').read_text(encoding='utf-8-sig')
assert 'head.Children.Add(networkStrip)' in shell and 'head.Children.Add(chrome)' in shell
assert 'UpdateNetworkBadges(data.NetworkBadges)' in poll and 'ExpireNetworkBadges();' in poll
assert all(x in network for x in ('PublicIp','CountryCode','Region','Zapret','Warp','Vpn'))
# Local confirmations and file selection belong to the same Agent shell.
for part in ('LocalWindow.Applications','LocalWindow.Playback','LocalWindow.Maintenance','TransferPanel.Picker'):
 code=(agent/(part+'.cs')).read_text(encoding='utf-8-sig')
 assert 'ShowInteractionAsync(' in code and 'new Window' not in code and '.ShowDialog' not in code,part
assert 'guest.TimerBadge' in shell and 'shutdown.Step("interactions",DismissAllInteractions)' in shell
assert 'shutdown.Commit(StopForShutdown)' in shell
assert 'New("Браузеры")' in (agent/'LocalWindow.Pages.cs').read_text(encoding='utf-8-sig')
launcher=(agent/'GuestLanWindow.cs').read_text(encoding='utf-8-sig')
assert 'GuestLanWindow : UserControl' in launcher and 'Content=BuildShell(' in launcher
assert 'GuestHost' in (agent/'LocalWindow.cs').read_text(encoding='utf-8-sig')
assert 'ИИ-помощник' in (agent/'GuestLanWindow.Navigation.cs').read_text(encoding='utf-8-sig')
assert 'usageChart.Record(usage)' in (agent/'LocalWindow.Polling.cs').read_text(encoding='utf-8-sig')
assert 'SubscribeRelay' in (p/'src/F5.Server/Realtime.cs').read_text()
service=p/'src/F5.Service'
assert 'relay:true' in (service/'Worker.cs').read_text()
assert 'AddHostedService<Worker>' in (service/'Program.cs').read_text()
assert 'sealed class Worker' not in (service/'Program.cs').read_text()
assert 'operation.lock' in (service/'Worker.cs').read_text()
assert 'new HttpRequestMessage' in (service/'ServiceTransport.cs').read_text()
for method in ['MonitorHardware','MonitorNetwork','RefreshSoftware','MonitorSoftware','FlushComponentLogs','RefreshSsh']:
 assert 'ServiceBackgroundTasks.'+method+'(' in (service/'Worker.cs').read_text()
 assert method+'(' in (service/'ServiceBackgroundTasks.cs').read_text()
assert 'kit\\agent\\F5.Agent.exe' in (p/'src/F5.Server/RemoteDeployment.cs').read_text()
updater=p/'src/F5.Updater'
assert 'static readonly string[] Parts=["agent","service"]' in (updater/'Package.cs').read_text()
entry=(updater/'Program.cs').read_text()
for selftest in ['Package.SelfTest()', 'Updater.RecoverySelfTest()', 'Updater.SelfVersionTest()']:
 assert selftest in entry
assert 'UpdaterTransitionKit.ExtractVerified(' in (updater/'Updater.SelfUpdate.cs').read_text()
assert 'await ConfirmRollback(' in (updater/'Updater.cs').read_text()
assert 'static void RestoreComponents(' in (updater/'Updater.Recovery.cs').read_text()
assert 'static void Service(bool start)' in (updater/'Updater.Windows.cs').read_text()
assert 'static void Atomic(' in (updater/'Updater.Files.cs').read_text()
assert 'WindowsPrincipal' in (p/'src/F5.Service/LocalAgentBridge.cs').read_text()
assert not list(p.rglob('*.bat'))
print('PASS: unified source/packaging contract (4 Windows runtime projects + shared library; standalone server; IPC relay; no BAT)')

# Desktop repair mode is explicit across both admin UIs and the agent dispatcher.
import json
repair_spec=json.loads((p/'src/F5.Server/wwwroot/openapi.json').read_text(encoding='utf-8-sig'))['paths']['/api/v1/admin/desktop/repair']['post']['requestBody']['content']['application/json']['schema']['properties']['quarantineMissing']
assert repair_spec['type']=='boolean' and repair_spec['default'] is True
for path in ('src/F5.Web/src/DesktopPanel.tsx','src/F5.Server/wwwroot/app.js'):
    source=(p/path).read_text(encoding='utf-8-sig')
    if path.endswith('.tsx'):
        assert 'quarantineMissing:repair&&quarantine' in source and '[quarantine,setQuarantine]=useState(false)' in source
    else:
        assert 'quarantineMissing:false' in source and 'quarantineMissing:true' in source
assert 'r.TaskKind()' in (p/'src/F5.Server/DesktopLayouts.cs').read_text(encoding='utf-8-sig')
assert 'quarantine:job.Kind=="repair"' in (agent/'LocalWindow.Maintenance.cs').read_text(encoding='utf-8-sig')
assert 'else if(quarantine&&confirmedAbsent)' in (agent/'DesktopShortcutRepair.cs').read_text(encoding='utf-8-sig')

# Current batch catalog parity: dedicated browser switches in React, explicit scopes in fallback.
import re
react=(p/'src/F5.Web/src/StationsPanel.tsx').read_text(encoding='utf-8-sig')
html=(p/'src/F5.Server/wwwroot/index.html').read_text(encoding='utf-8-sig')
entries=react.split('const commands=[',1)[1].split('] as const;',1)[0]
main_ids=re.findall(r"\['[^']+','([^']+)'\]",entries)
# Controller choice belongs to the Windows agent. Linux retains its own PC colour command.
rgb_windows={'rgb-msi-board','rgb-msi-dram','rgb-mouse','rgb-keyboard-persist'}
assert {kind for kind in main_ids if kind.startswith('rgb-')}==rgb_windows|{'rgb-pc','rgb-setup-ghub'}
assert "commandCards.filter(([,key])=>key!=='rgb-pc')" in react
assert 'Контроллер и зона' not in react
legacy_ids=re.findall(r'<option value="([^"]+)">',html.split('id="operation">',1)[1].split('</select>',1)[0])
scopes={f'browser-{scope}-{mode}' for scope in ('all','edge','yandex','firefox','chrome') for mode in ('force','normal')}
assert len(main_ids)==len(set(main_ids)) and len(legacy_ids)==len(set(legacy_ids))
# preparation-recheck uses its own single-station read-only endpoint.
assert 'preparation-recheck' in main_ids and '/hardware/preparation-recheck' in react
# Only the primary UI can send a per-browser override payload. The fallback retains the club-wide fix.
assert 'browser-overrides' in main_ids and 'fix-browser-privacy' not in main_ids
assert 'browserChanges:privacy?browserChanges:undefined' in react and 'privacy&&!browserChanges.length' in react
# Guest notifications use a separate endpoint, even if a station already has an active job.
notice=(p/'src/F5.Web/src/StationNotices.tsx').read_text(encoding='utf-8-sig')
assert '<StationNotices' in react and 'busyState={notice?undefined:commandState}' in react
assert '/guest-support/notice' in notice and 'durationSeconds:seconds' in notice and '/jobs/batch' not in notice
assert not {'toast','center'}.intersection(main_ids)
# Process close always uses a dedicated station-bound, live process list and confirmation.
assert 'process-close' in main_ids and '<ProcessesPanel' in react and 'process-close' not in legacy_ids
assert {'network-stop-zapret','network-stop-warp','network-stop-both'} <= set(main_ids)
assert 'fix-faceit-ac' in main_ids and 'fix-faceit-ac' not in legacy_ids and "single=processClose||kind==='fix-faceit-ac'" in react
usb_options=react.split('const usbOptions=[',1)[1].split('] as const;',1)[0]
usb_commands=set(re.findall(r"value:'([^']+)'",usb_options))
assert usb_commands=={'usb-reconnect-headset','usb-reconnect-keyboard','usb-reconnect-mouse'}
assert not usb_commands.intersection(legacy_ids)
assert 'usbReconnect' in react.split('single=processClose',1)[1].split(';',1)[0].split('||')
assert 'confirmServicing:usbReconnect||servicing.has(kind)' in react
catalog=(p/'src/F5.Shared/MaintenanceCommandCatalog.cs').read_text(encoding='utf-8-sig')
assert all(f'Service("{command}","servicing",1,2)' in catalog for command in usb_commands)
assert 'rgb-setup-ghub' in main_ids and "kind==='rgb-setup-ghub'" in react
# Chromium diagnostics require the current React station eligibility check.
diagnostics={'chrome-check','chrome-check-steam','chrome-check-discord','chrome-check-youtube'}
assert {name for name in main_ids if name.startswith('chrome-check')}==diagnostics
assert all('"'+name+'"' in (p/'src/F5.Shared/BrowserAutomation.cs').read_text() for name in diagnostics)
expected_fallback=(set(main_ids)-diagnostics-{'rgb-pc','rgb-setup-ghub','preparation-recheck','browser-overrides','process-close','fix-faceit-ac'})|scopes|{'fix-browser-privacy'}
assert set(legacy_ids)==expected_fallback, f'Batch catalog mismatch: {set(legacy_ids)^expected_fallback}'
assert 'update-steam' not in legacy_ids and {'device-test','inventory'} <= set(legacy_ids)

# The maintenance service must never wake the UWF provider, including read-only queries.
for folder in ('src/F5.Service','src/F5.Shared','src/F5.Updater','src/F5.Agent'):
    for source in (p/folder).rglob('*'):
        if source.suffix.lower() not in ('.cs','.ps1') or {'bin','obj'} & set(source.parts): continue
        assert not re.search(r'UWF_(?:Filter|Volume)|\buwfmgr(?:\.exe)?\b|standardcimv2[\\/]+embedded',source.read_text(encoding='utf-8-sig'),re.I), source
