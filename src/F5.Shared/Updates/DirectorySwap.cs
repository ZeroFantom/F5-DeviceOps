namespace F5.Shared;

// A rename-only transaction. Backups and staging must be on the same volume as live.
// A backup exists iff the original was moved. Recovery never removes an original
// unless its backup exists; replacement files are quarantined rather than deleted.
/// <summary>Переключает каталоги версии с возможностью возврата к предыдущей установке.</summary>
public static class DirectorySwap {
    /// <summary>Перемещает действующую установку в резервную папку, затем ставит подготовленную версию на её место.</summary>
    public static void Apply(string live,string staged,string backup) {
        if(!Directory.Exists(live)||!Directory.Exists(staged)||Directory.Exists(backup))throw new IOException("Invalid directory swap state");
        Directory.Move(live,backup);
        Directory.Move(staged,live);
    }
    /// <summary>Восстанавливает резервный каталог и изолирует неудачную установку.</summary>
    public static void Restore(string live,string backup,string quarantine) {
        if(!Directory.Exists(backup)) {
            if(!Directory.Exists(live))throw new IOException("Both live and backup are missing");
            return;
        }
        if(Directory.Exists(live)) {
            if(Directory.Exists(quarantine))throw new IOException("Quarantine already exists; inspect transaction");
            Directory.Move(live,quarantine);
        }
        Directory.Move(backup,live);
    }
    /// <summary>Проверяет успешную замену и восстановление после ошибки на временных каталогах.</summary>
    public static void SelfTest() {
        var root=Path.Combine(Path.GetTempPath(),"f5-swap-test-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        try {
            for(int phase=0;phase<4;phase++) {
                var dir=Path.Combine(root,phase.ToString());Directory.CreateDirectory(dir);
                var live=Path.Combine(dir,"live");var stage=Path.Combine(dir,"stage");var bak=Path.Combine(dir,"backup");var q=Path.Combine(dir,"quarantine");
                Directory.CreateDirectory(live);Directory.CreateDirectory(stage);File.WriteAllText(Path.Combine(live,"version"),"old");File.WriteAllText(Path.Combine(stage,"version"),"new");
                if(phase==1)Directory.Move(live,bak); // crash between the renames
                if(phase>=2)Apply(live,stage,bak);
                if(phase==3)Directory.Move(live,q); // crash during rollback
                Restore(live,bak,q);Restore(live,bak,q); // replay is safe
                if(File.ReadAllText(Path.Combine(live,"version"))!="old")throw new Exception("Original not restored");
            }
        }finally{Directory.Delete(root,true);}
    }
}
