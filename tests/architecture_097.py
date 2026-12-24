"""Static source contract; Windows transaction execution is tested separately in CI."""
from pathlib import Path
p=Path(__file__).resolve().parents[1]
a=(p/'src/F5.Agent/Setup/Upgrade.cs').read_text()
s=(p/'src/F5.Shared/Updates/DirectorySwap.cs').read_text()
assert 'WriteMigration(MigrationMarker,p)' in a and a.index('WriteMigration(MigrationMarker,p)')<a.index('SetTask(UpdaterTask,updaterEnabled==null?null:false)')<a.index('DirectorySwap.Apply')
assert 'DirectorySwap.Restore' in a and 'WaitVersion(p.Previous)' in a and 'WaitVersion(p.Target)' in a
assert 'File.Delete(MigrationMarker)' in a and 'RequireExternalKit()' in a
assert 'if(!Directory.Exists(backup))' in s and 'Directory.Move(live,quarantine)' in s and 'Directory.Move(backup,live)' in s
assert 'Restore(live,bak,q);Restore(live,bak,q)' in s
assert 'migration.json' in (p/'src/F5.Updater/Runtime/Updater.cs').read_text()
assert 'req.MaintenancePaused||' in ''.join((p/'src/F5.Server/Endpoints/Service/HeartbeatEndpoints.cs').read_text().split())
assert 'active==null&&!migrationPaused&&data.Job is {} j' in (p/'src/F5.Service/Runtime/Worker.cs').read_text()
assert '--migration-self-test' in (p/'.github/workflows/ci.yml').read_text()
# A service can report Stopped while its process still owns the executable.
steps=['gate=await WaitForOperationLock()', 'await pause.Wait(Report)', 'SetTask(AgentTask,false)',
       'await StopStationService()', 'await WaitForClientFiles()', 'DirectorySwap.Apply(']
upgrade=a[a.index("static async Task<bool> Upgrade("):]
assert all(upgrade.index(x)<upgrade.index(y) for x,y in zip(steps,steps[1:]))
assert 'StationAgent.Stop(' in a and 'await StationFileRelease.SelfTestAsync()' in (p/'src/F5.Updater/Program.cs').read_text()
forward=(p/'src/F5.Updater/Runtime/Updater.cs').read_text()
assert forward.index('Service(false);')<forward.index('await WaitForStationFiles();')<forward.index('Directory.Move(p.Live,')
rollback=(p/'src/F5.Updater/Recovery/Updater.Recovery.cs').read_text()
assert rollback.index('Service(false);')<rollback.index('await WaitForStationFiles();')<rollback.index('RestoreComponents(Parts,')
manual=a[a.index('async Task RecoverMigration()'):a.index('static async Task RestoreMigrationLocked(')]
assert manual.index('await RestoreMigrationLocked(p,Say);')<manual.index('if(p.AgentEnabled==true&&!p.AgentAbsent)TryStartManagedAgent();')
print('PASS: migration source contract; journal, backups, rollback, maintenance pause, CI self-test')
