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
assert {x.name for x in window_files} >= {'LocalWindow.cs','LocalWindow.Inventory.cs','LocalWindow.Maintenance.cs','LocalWindow.Polling.cs','LocalWindow.Registration.cs','LocalWindow.Security.cs','LocalWindow.Transport.cs'}
s='\n'.join(x.read_text(encoding='utf-8-sig') for x in window_files)
assert 'NamedPipeClientStream' in s and 'new HttpClient' not in s and 'new JobSignal' not in s
assert 'NamedPipeClientStream' in (agent/'LocalWindow.Transport.cs').read_text(encoding='utf-8-sig')
assert 'NamedPipeClientStream' not in (agent/'LocalWindow.cs').read_text(encoding='utf-8-sig')
assert 'SubscribeRelay' in (p/'src/F5.Server/Realtime.cs').read_text()
assert 'relay:true' in (p/'src/F5.Service/Program.cs').read_text()
assert 'kit\\agent\\F5.Agent.exe' in (p/'src/F5.Server/RemoteDeployment.cs').read_text()
assert 'static readonly string[] Parts=["agent","service"]' in (p/'src/F5.Updater/Program.cs').read_text()
assert 'WindowsPrincipal' in (p/'src/F5.Service/LocalAgentBridge.cs').read_text()
assert not list(p.rglob('*.bat'))
print('PASS: unified source/packaging contract (4 runtime projects + shared library; standalone server; IPC relay; no BAT)')
