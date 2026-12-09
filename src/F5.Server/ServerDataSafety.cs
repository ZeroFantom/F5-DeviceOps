using Microsoft.Data.Sqlite;
using System.Diagnostics;
using System.Text.Json;
using F5.Shared;

internal static class ServerDataSafety {
    internal static string DataDirectory()=>Path.GetFullPath(Environment.GetEnvironmentVariable("F5_DATA_DIR")??Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"F5-DeviceOps","server"));
    const string LockName=".server-instance.lock",Backups=".backups";
    static void CheckLink(string path){if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new IOException("Ссылки в каталоге данных не поддерживаются для резервной копии.");}
    internal static FileStream Lock(string root){
        Directory.CreateDirectory(root);CheckLink(root);
        var path=Path.Combine(root,LockName);if(File.Exists(path))CheckLink(path);
        try{return new FileStream(path,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);}
        catch(IOException e){throw new IOException("Каталог данных занят другим экземпляром F5 Server или резервным копированием.",e);}
    }
    static void Copy(string source,string target,bool top){
        CheckLink(source);
        foreach(var file in Directory.EnumerateFiles(source)){
            CheckLink(file);var name=Path.GetFileName(file);
            if(top&&new[]{LockName,".backup-complete.json","deviceops.sqlite3","deviceops.sqlite3-wal","deviceops.sqlite3-shm","deviceops.sqlite3-journal"}.Contains(name,StringComparer.OrdinalIgnoreCase))continue;
            File.Copy(file,Path.Combine(target,name),false);
        }
        foreach(var dir in Directory.EnumerateDirectories(source)){
            var name=Path.GetFileName(dir);if(top&&name.Equals(Backups,StringComparison.OrdinalIgnoreCase))continue;
            CheckLink(dir);var dest=Path.Combine(target,name);Directory.CreateDirectory(dest);Copy(dir,dest,false);
        }
    }
    internal static string Backup(string root){
        if(!Directory.Exists(root)||!File.Exists(Path.Combine(root,"deviceops.sqlite3")))throw new IOException("Не найдена существующая база F5. Запустите правильный профиль пользователя.");
        // Older versions do not own the data-directory lock. Refuse if any other F5.Server process is visible.
        var processes=Process.GetProcessesByName("F5.Server");try{if(processes.Any(x=>x.Id!=Environment.ProcessId))throw new IOException("Завершите все процессы F5 Server перед резервным копированием.");}finally{foreach(var process in processes)process.Dispose();}
        using var locked=Lock(root);CheckLink(root);
        var parent=Path.Combine(root,Backups);Directory.CreateDirectory(parent);CheckLink(parent);
        var target=Path.Combine(parent,DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(target);
        // Keep incomplete backups marked incomplete. No originals are deleted or replaced.
        Copy(root,target,true);
        var database=Path.Combine(root,"deviceops.sqlite3");CheckLink(database);
        using(var from=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=database,Mode=SqliteOpenMode.ReadOnly,Pooling=false}.ToString()))
        using(var to=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=Path.Combine(target,"deviceops.sqlite3"),Pooling=false}.ToString())){
            from.Open();to.Open();from.BackupDatabase(to);
            using var check=to.CreateCommand();check.CommandText="PRAGMA quick_check";
            using var rows=check.ExecuteReader();
            if(!rows.Read()||!string.Equals(rows.GetString(0),"ok",StringComparison.Ordinal)||rows.Read())
                throw new IOException("SQLite backup integrity check failed");
        }
        // Publish the completion marker only after the copy and integrity check succeeded.
        var marker=Path.Combine(target,".backup-complete.json");var temp=marker+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            using(var done=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                JsonSerializer.Serialize(done,new{version=ReleaseVersion.Current,utc=DateTimeOffset.UtcNow});done.Flush(true);
            }
            File.Move(temp,marker,false);
        }finally{try{File.Delete(temp);}catch{/* Preserve the original backup failure. */}}
        return target;
    }
}
