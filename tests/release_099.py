"""Static check of release gating. Does NOT run the Windows service or compile C#."""
from pathlib import Path
import xml.etree.ElementTree as ET
import json
p=Path(__file__).resolve().parents[1]
v=ET.parse(p/'Directory.Build.props').findtext('./PropertyGroup/Version')
assert json.loads((p/'src/F5.Server/wwwroot/openapi.json').read_text())['info']['version']==v
for html in ('src/F5.Server/wwwroot/index.html', 'src/F5.Web/index.html'):
    assert f'data-release="{v}"' in (p/html).read_text(encoding='utf-8-sig'), f"Web release mismatch: {html}"
assert 'or "0.9.9" || ReleaseVersion.StableV1(v)' in (p/'src/F5.Agent/Setup/Upgrade.cs').read_text()
ci=(p/'.github/workflows/ci.yml').read_text()
order=['./scripts/Build.ps1 -SelfContained','./scripts/Smoke.ps1','./scripts/Test-WindowsService.ps1','./scripts/Package-Windows.ps1','./scripts/Test-WindowsInstaller.ps1','name: F5-DeviceOps-win-x64']
assert all(ci.index(a)<ci.index(b) for a,b in zip(order,order[1:]))
# The current release builds only the Windows kit. Web and Selenium runners
# can still use their own host operating systems.
for marker in ('  linux:\n','scripts/Package-Linux.py','linux-assets','F5-DeviceOps-linux-x64','linux-x64-Agent','linux-x64-Server'):
    assert marker not in ci, marker
assert 'F5.LinuxAgent' not in (p/'F5.DeviceOps.slnx').read_text()
release=(p/'.github/workflows/release-candidate.yml').read_text()
assert 'gh run download "$RUN_ID" --name F5-DeviceOps-win-x64' in release
assert "verify('windows',{os.environ['BASE']+'-Server.exe'})" in release
assert 'linux' not in release.lower()
assert release.index('sha256sum --strict -c SHA256SUMS.txt') < release.index('gh release create "$TAG" "$BASE-Server.exe" SHA256SUMS.txt')
assert '([$base+"-Server.exe","SHA256SUMS.txt"]|sort)' in release
t=(p/'scripts/Test-WindowsService.ps1').read_text()
for marker in ['github-hosted','Existing F5 installation','New-Service','Start-Service','Stop-Service','sc.exe delete','serviceOnline','127.0.0.1','-eq 200','-eq 401','-eq 403','F5DeviceOpsServer','Remove-Item Env:F5_ADMIN_KEY']:
    assert marker in t,marker
# Only the disposable standard-user IPC fixture may queue the harmless inventory job.
assert 'local-job' not in t
batch_lines=[line.strip() for line in t.splitlines() if 'jobs/batch' in line]
assert batch_lines==["$job=@(Admin 'jobs/batch' 'POST' @{agentIds=@($a.id);kind='inventory'})[0]"]
for marker in ["New-LocalUser", "Remove-LocalUser", "'Test is not a standard user'", "'Unexpected test job'", "'synthetic IPC test'", "'Agent job result not persisted'"]:
    assert marker.strip("'") in t,marker
entry=(p/'src/F5.Agent/EntryPoint.cs').read_text()
assert 'if(!first){if(!Tray)signal.Set();return 0;}' in entry and 'Dispatcher.UIThread.Post(window.Reveal)' in entry
assert 'HideOnFirstOpen' not in entry and 'OnExplicitShutdown' in entry
assert 'if(EntryPoint.Tray)station.StartInTray();elsedesktop.MainWindow=station;' in ''.join(entry.split())
ops = p / 'src/F5.Agent/Presentation/Admin/Operations'
for file, start, end in [
    ('LocalWindow.Automation.cs', 'void ShowAutomationProgress(', 'string? hubLaunchId;'),
    ('LocalWindow.Maintenance.cs', 'void RefreshActivity()', 'string ActivityStage()'),
]:
    progress = (ops / file).read_text().split(start, 1)[1].split(end, 1)[0]
    assert not any(action in progress for action in ('Reveal(', 'Activate(', '.Show(', 'MinimizeToTray(')), file
assert 'internal void Reveal()' in (p/'src/F5.Agent/Presentation/Admin/LocalWindow.cs').read_text()
print('PASS: release version alignment, CI gate, non-destructive Windows service/IPC test contract and single-instance reveal source contract')

# Explicit version compatibility; do not broaden to unreviewed future versions.
import re
compat=(p/'src/F5.Shared/Configuration/ReleaseVersion.cs').read_text()
match=re.search(r'StableV1\(string\? v\)\s*=>\s*v is\s+([^;]+);',compat)
assert match, 'Missing release compatibility table'
stable=re.findall(r'"([^"]+)"',match.group(1))
assert stable==['1.0.0','1.1.0','1.1.1','1.1.2','1.1.3','1.1.4','1.1.5','1.1.6','1.1.7','1.1.8','1.1.9','1.1.10','1.1.11','1.1.12','1.1.13','1.1.14','1.1.15','1.1.16','1.1.17','1.1.18','1.1.19','1.1.20','1.1.21','1.1.22','1.1.23','1.1.24','1.1.25','1.1.26','1.1.27','1.1.28','1.1.29','1.1.30','1.1.31','1.1.32','1.1.33','1.1.34','1.1.35','1.1.36','1.1.37','1.1.38','1.1.39','1.1.40','1.1.41','1.1.42','1.1.43','1.2.1','1.2.2','1.2.3','1.2.4','1.2.5','1.3.0','1.3.1','1.4.0','1.4.1','1.4.2','1.4.3','1.4.4','1.4.5','1.4.6','1.4.7','1.4.8','1.4.9','1.4.10']
assert v in stable, 'Review runtime API compatibility before changing release'
assert 'Package protocol 1 is independent of the runtime API capability whitelist.' in compat
legacy=(p/'src/F5.Server/wwwroot/app.js').read_text()
for helper in ('supportsDeviceTest','supportsSince','supports083'):
    line=next(line for line in legacy.splitlines() if line.startswith(('const '+helper+'=', 'function '+helper+'(')))
    assert 'stableVersions.has(v)' in line, helper
assert re.findall(r"'(1[.][^']+)'",next(line for line in legacy.splitlines() if line.startswith('const stableVersions=')))==stable
# Legacy source is retained for history only; must not be a publish asset or API contract.
assert 'Content Remove="wwwroot/telegram/**"' in (p/'src/F5.Server/F5.Server.csproj').read_text()
assert "Retired Telegram Web App assets in publish output" in (p/'scripts/Build.ps1').read_text()
assert 'TelegramInitData' not in json.loads((p/'src/F5.Server/wwwroot/openapi.json').read_text())['components']['securitySchemes']
assert not any(x.startswith('/api/v1/telegram') for x in json.loads((p/'src/F5.Server/wwwroot/openapi.json').read_text())['paths'])
updater=(p/'scripts/Test-WindowsUpdater.ps1').read_text()
assert f"$previous='{stable[-2]}';$target=$version" in updater and f"$version -ne '{v}'" in updater

# CI extracts silently. Interactive runs must wait for enrollment and only upgrade on a handoff.
bootstrap=(p/'installer/F5.Bootstrap.iss').read_text(encoding='utf-8-sig')
assert '[Run]' not in bootstrap and 'PrivilegesRequired=admin' in bootstrap
assert r'{autopf}\F5-DeviceOps-Service\settings.json' in bootstrap and '(not HasTicket) and (not InstalledStation)' in bootstrap
assert 'SW_HIDE, ewWaitUntilTerminated' in bootstrap and 'function GetCustomSetupExitCode' in bootstrap
assert 'UpgradeExistingStation = 110;' in bootstrap and r'{app}\install.log' in bootstrap
route=bootstrap.split('procedure CurStepChanged',1)[1]
flow=['(CurStep <> ssPostInstall) or WizardSilent','if HasTicket','--bootstrap-bundle "','StationExitCode <> UpgradeExistingStation then Exit;', '--station-upgrade']
assert all(route.index(a)<route.index(b) for a,b in zip(flow,flow[1:]))
print('PASS: interactive bootstrap routing, exit codes and silent extraction contract')
