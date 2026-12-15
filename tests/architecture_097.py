"""Static source contract; Windows transaction execution is tested separately in CI."""
from pathlib import Path
p=Path(__file__).resolve().parents[1]
a=(p/'src/F5.Agent/Setup/Upgrade.cs').read_text()
s=(p/'src/F5.Shared/DirectorySwap.cs').read_text()
assert 'WriteMigration(MigrationMarker,p)' in a and a.index('WriteMigration(MigrationMarker,p)')<a.index('SetTask(UpdaterTask,updaterEnabled==null?null:false)')<a.index('DirectorySwap.Apply')
assert 'DirectorySwap.Restore' in a and 'WaitVersion(p.Previous)' in a and 'WaitVersion(p.Target)' in a
assert 'File.Delete(MigrationMarker)' in a and 'RequireExternalKit()' in a
assert 'if(!Directory.Exists(backup))' in s and 'Directory.Move(live,quarantine)' in s and 'Directory.Move(backup,live)' in s
assert 'Restore(live,bak,q);Restore(live,bak,q)' in s
assert 'migration.json' in (p/'src/F5.Updater/Updater.cs').read_text()
assert 'req.MaintenancePaused||' in (p/'src/F5.Server/Program.cs').read_text()
assert 'active==null&&!migrationPaused&&data.Job is {} j' in (p/'src/F5.Service/Worker.cs').read_text()
assert '--migration-self-test' in (p/'.github/workflows/ci.yml').read_text()
print('PASS: migration source contract; journal, backups, rollback, maintenance pause, CI self-test')
