"""Static source contract, not .NET compilation or Windows runtime."""
from pathlib import Path
p=Path(__file__).resolve().parents[1]
a=p/'src/F5.Agent'
cs='\n'.join(f.read_text() for f in a.rglob('*.cs'))
project=(a/'F5.Agent.csproj').read_text()
assert 'UseWindowsForms' not in project and 'DesktopTheme.cs' not in project
assert 'System.Windows.Forms' not in cs and 'MessageBox.Show' not in cs
assert 'Avalonia.Desktop' in project and 'F5.Agent.f5.ico' in project
assert all(x in cs for x in ['SetupForm : F5Dialog','WorkerWindow : F5Dialog','StudioWindow : F5Dialog','WindowFactory','RunWindow','StorageProvider','ManagedInstall','ScenarioSelfTest'])
assert 'await Ui.Confirm(owner' in (a/'Automation/Studio/Scenarios.cs').read_text()
assert 'await ChooseButton(owner' in (a/'Automation/Studio/Scenarios.cs').read_text()
assert 'MigrationCheck' in cs and 'automation-bin' in (a/'Setup/Migration.cs').read_text()
import xml.etree.ElementTree as ET
assert tuple(map(int, ET.parse(p/'Directory.Build.props').findtext('./PropertyGroup/Version').split('.'))) >= (0,9,6)
print('PASS: Avalonia source contract; setup/automation/editor modes, no direct WinForms, migration diagnostics')
# Partial layout: keep the consent boundary in the dispatcher, not the executor.
for group in ['Model','Support','Chat','Scenarios','Actions','Notifications']:
    assert len(list(a.rglob('GuestExperience.'+group+'.cs')))==1
for group in ['Intent','Execution','Tests']:
    assert len(list(a.rglob('GuestMcp.'+group+'.cs')))==1
dispatcher=(a/'Guest/Tools/GuestMcp.cs').read_text(encoding='utf-8-sig')
executor=(a/'Guest/Tools/GuestMcp.Execution.cs').read_text(encoding='utf-8-sig')
assert 'approved.Name!=name' in dispatcher and '!allowed()' in dispatcher
assert 'await Execute(approved,ct,allowed)' in dispatcher
# Guest execution uses the session-owned regional lease, including while consent is pending.
assert 'async Task<GuestActionResult> Execute(' in executor
assert 'readonly ZapretLease zapret;' in (a/'Guest/Tools/GuestMcp.Region.cs').read_text(encoding='utf-8-sig')
assert 'RegionDenied' in executor
assert 'async Task<JsonElement> Dispatch(' not in executor
