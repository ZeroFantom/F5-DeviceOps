using Microsoft.Data.Sqlite;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using F5.Shared;

internal static partial class ServerDataSafety {
    internal static string DataDirectory(){
        var custom=Environment.GetEnvironmentVariable(F5.Shared.DeviceOpsDefaults.Variables.DataDir);
        if(custom!=null){
            if(LinuxServerPackage.Bundled&&!Path.IsPathFullyQualified(custom))
                throw new InvalidDataException("Для F5_DATA_DIR укажите абсолютный путь.");
            return Path.GetFullPath(custom);
        }
        // GetFolderPath can return an empty string on a fresh Linux account
        // before ~/.local/share exists. Never use the launch directory as data.
        var local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
            LinuxServerPackage.Bundled?Environment.SpecialFolderOption.DoNotVerify:Environment.SpecialFolderOption.None);
        if(LinuxServerPackage.Bundled&&!Path.IsPathFullyQualified(local))
            throw new InvalidDataException("Не найден домашний каталог F5. Укажите F5_DATA_DIR.");
        return Path.GetFullPath(Path.Combine(local,"F5-DeviceOps","server"));
    }
    const string LockName=".server-instance.lock",Backups=".backups",Marker=".backup-complete.json";
    const long MaxMarkerBytes=16*1024*1024;
    sealed record SnapshotFile(string Path,long Bytes,string Sha256);
    sealed record SnapshotManifest(string version,DateTimeOffset utc,SnapshotFile[] files,
        [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        string[]? emptyClubFolders=null);
    static SnapshotFile[] Inventory(string root,List<string> emptyClubFolders){
        var result=new List<SnapshotFile>();
        void Visit(string directory,bool top){
            CheckLink(directory);
            bool empty=true;
            foreach(var file in Directory.EnumerateFiles(directory)){
                empty=false;
                CheckLink(file);
                if(top&&(Path.GetFileName(file).Equals(LockName,StringComparison.OrdinalIgnoreCase)||
                    Path.GetFileName(file).Equals(Marker,StringComparison.OrdinalIgnoreCase)))continue;
                using var input=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read);
                var length=input.Length;var hash=Convert.ToHexString(SHA256.HashData(input));
                if(input.Length!=length)throw new IOException("Файл снимка изменился при проверке.");
                result.Add(new(Path.GetRelativePath(root,file).Replace('\\','/'),length,hash));
            }
            foreach(var child in Directory.EnumerateDirectories(directory)){empty=false;Visit(child,false);}
            // Files imply all their parent folders. Empty leaves (including a
            // trashed folder's payload) need a separate authenticated entry.
            if(empty&&!top){
                var relative=Path.GetRelativePath(root,directory).Replace(Path.DirectorySeparatorChar,'/');
                if(relative.StartsWith("club-files/",StringComparison.Ordinal))emptyClubFolders.Add(relative);
            }
        }
        Visit(root,true);
        emptyClubFolders.Sort(StringComparer.Ordinal);
        return result.OrderBy(x=>x.Path,StringComparer.Ordinal).ToArray();
    }
    /// <summary>Проверяет неизменённый офлайн-снимок перед использованием; старые снимки без описи не считаются проверенными.</summary>
    internal static DateTimeOffset VerifyBackup(string root){
        var marker=Path.Combine(root,Marker);
        if(!Directory.Exists(root)||!File.Exists(marker))throw new IOException("Нет подтверждённого снимка F5.");
        using var locked=Lock(root);
        return VerifyLocked(root).utc;
    }
    static SnapshotManifest VerifyLocked(string root){
        var marker=Path.Combine(root,Marker);CheckLink(marker);
        SnapshotManifest manifest;
        using(var input=new FileStream(marker,FileMode.Open,FileAccess.Read,FileShare.Read)){
            if(input.Length<1||input.Length>MaxMarkerBytes)throw new InvalidDataException("Недопустимый размер описи снимка.");
            manifest=JsonSerializer.Deserialize<SnapshotManifest>(input)??throw new InvalidDataException("Некорректная опись снимка.");
        }
        var folders=new List<string>();
        if(string.IsNullOrWhiteSpace(manifest.version)||manifest.utc==default||manifest.files==null||
            !manifest.files.Any(x=>x!=null&&x.Path==F5.Shared.DeviceOpsDefaults.Storage.DatabaseName)||
            !manifest.files.SequenceEqual(Inventory(root,folders))||
            manifest.emptyClubFolders!=null&&!manifest.emptyClubFolders.SequenceEqual(folders,StringComparer.Ordinal))
            throw new InvalidDataException("Целостность снимка не подтверждена: отсутствуют файлы или изменилось содержимое.");
        return manifest;
    }
    static void CheckAncestors(string path){
        for(string? current=Path.GetFullPath(path);current!=null;current=Path.GetDirectoryName(current))
            CheckLink(current);
    }
    static bool Within(string path,string parent){
        var relative=Path.GetRelativePath(parent,path);
        return relative=="."||(!Path.IsPathRooted(relative)&&relative!=".."&&!relative.StartsWith(".."+Path.DirectorySeparatorChar,StringComparison.Ordinal));
    }
    // Stage only a pre-existing, verified snapshot. Never replace a live data directory.
    // SHA-256 inventory is corruption detection, not a signature or authorization to trust a NAS.
    internal static void StageBackup(string source,string destination){
        source=Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));
        if(!Directory.Exists(source))throw new DirectoryNotFoundException();
        StageVerified(source,destination,stage=>{
            using var locked=Lock(source);
            var manifest=VerifyLocked(source);
            foreach(var entry in manifest.files){
                // Entries have already matched the independently enumerated inventory.
                var from=Path.Combine(source,entry.Path.Replace('/',Path.DirectorySeparatorChar));
                if(!Within(from,source))throw new InvalidDataException("Недопустимый путь снимка.");
                CheckAncestors(from);
                using var input=new FileStream(from,FileMode.Open,FileAccess.Read,FileShare.Read);
                using var output=CreateStagedFile(stage,entry.Path);
                input.CopyTo(output);output.Flush(true);
            }
            File.Copy(Path.Combine(source,Marker),Path.Combine(stage,Marker),false);
            return manifest;
        });
    }
    static FileStream CreateStagedFile(string stage,string relative){
        var target=Path.GetFullPath(Path.Combine(stage,relative.Replace('/',Path.DirectorySeparatorChar)));
        if(!Within(target,stage)||target==stage)throw new InvalidDataException("Недопустимый путь снимка.");
        var folder=Path.GetDirectoryName(target)!;
        Directory.CreateDirectory(folder);
        CheckAncestors(folder);
        return new FileStream(target,FileMode.CreateNew,FileAccess.Write,FileShare.None);
    }
    // Both formats share a single publication boundary. Nothing in the active directory is replaced.
    static void StageVerified(string source,string destination,Func<string,SnapshotManifest> populate){
        destination=Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
        var active=Path.TrimEndingDirectorySeparator(DataDirectory());
        if(Within(destination,source)||Within(source,destination)||Within(destination,active)||Within(active,destination))
            throw new InvalidDataException("Каталог восстановления должен быть отдельным от снимка и действующего каталога данных.");
        var parent=Path.GetDirectoryName(destination)??throw new InvalidDataException("Укажите отдельный локальный каталог восстановления.");
        if(!Directory.Exists(parent)||Directory.Exists(destination)||File.Exists(destination))
            throw new IOException("Родительский каталог должен существовать, а каталог восстановления — отсутствовать.");
        if(OperatingSystem.IsWindows()&&new DriveInfo(Path.GetPathRoot(destination)!).DriveType!=DriveType.Fixed)
            throw new InvalidDataException("Восстановление допускается только в локальный фиксированный диск.");
        CheckAncestors(source);CheckAncestors(parent);
        var stage=Path.Combine(parent,".f5-restore-"+Guid.NewGuid().ToString("N"));
        if(OperatingSystem.IsWindows()){
            using var identity=System.Security.Principal.WindowsIdentity.GetCurrent();
            var user=identity.User??throw new IOException("Не определена локальная учётная запись.");
            var acl=new System.Security.AccessControl.DirectorySecurity();
            acl.SetAccessRuleProtection(true,false);acl.SetOwner(user);
            foreach(var sid in new[]{user,new System.Security.Principal.SecurityIdentifier("S-1-5-18"),new System.Security.Principal.SecurityIdentifier("S-1-5-32-544")}.Distinct())
                acl.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(sid,System.Security.AccessControl.FileSystemRights.FullControl,
                    System.Security.AccessControl.InheritanceFlags.ContainerInherit|System.Security.AccessControl.InheritanceFlags.ObjectInherit,
                    System.Security.AccessControl.PropagationFlags.None,System.Security.AccessControl.AccessControlType.Allow));
            new DirectoryInfo(stage).Create(acl);
        }else Directory.CreateDirectory(stage,UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.UserExecute);
        try{
            var manifest=populate(stage);
            ValidateClubFolders(manifest);
            foreach(var relative in manifest.emptyClubFolders??[]){
                var path=Path.GetFullPath(Path.Combine(stage,relative.Replace('/',Path.DirectorySeparatorChar)));
                if(!Within(path,stage)||path==stage)throw new InvalidDataException("Недопустимый путь папки клуба.");
                Directory.CreateDirectory(path);
                CheckAncestors(path);
            }
            using(var stageLock=Lock(stage)){
                var copied=VerifyLocked(stage);
                if(copied.utc!=manifest.utc||copied.version!=manifest.version||!copied.files.SequenceEqual(manifest.files)||
                    !(copied.emptyClubFolders??[]).SequenceEqual(manifest.emptyClubFolders??[],StringComparer.Ordinal))
                    throw new InvalidDataException("Снимок изменился во время переноса.");
                // SQLite can create or change WAL/SHM sidecars even on a read-only connection.
                // Run the integrity check against an isolated copy, never the verified staging tree.
                CheckStagedDatabase(stage,manifest);
                VerifyLocked(stage);
            }
            File.Delete(Path.Combine(stage,LockName));
            Directory.Move(stage,destination); // no overwrite; only publish fully verified local directory
        }finally{
            // Never delete source or destination. Incomplete staging is private and not published.
            if(Directory.Exists(stage))try{Directory.Delete(stage,true);}catch(IOException){}catch(UnauthorizedAccessException){}
        }
    }
    static void CheckStagedDatabase(string stage,SnapshotManifest manifest){
        // This directory inherits the private staging ACL/mode. It is removed before publication.
        var scratch=Path.Combine(stage,".f5-sqlite-check-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        try{
            var databaseFiles=new[]{F5.Shared.DeviceOpsDefaults.Storage.DatabaseName,F5.Shared.DeviceOpsDefaults.Storage.DatabaseName+"-wal",F5.Shared.DeviceOpsDefaults.Storage.DatabaseName+"-shm",F5.Shared.DeviceOpsDefaults.Storage.DatabaseName+"-journal"};
            foreach(var entry in manifest.files.Where(x=>databaseFiles.Contains(x.Path,StringComparer.OrdinalIgnoreCase))){
                File.Copy(Path.Combine(stage,entry.Path),Path.Combine(scratch,entry.Path),false);
            }
            using var db=new SqliteConnection(new SqliteConnectionStringBuilder{
                DataSource=Path.Combine(scratch,F5.Shared.DeviceOpsDefaults.Storage.DatabaseName),Mode=SqliteOpenMode.ReadOnly,Pooling=false}.ToString());
            db.Open();using var check=db.CreateCommand();check.CommandText="PRAGMA quick_check";
            using var rows=check.ExecuteReader();
            if(!rows.Read()||rows.GetString(0)!="ok"||rows.Read())throw new InvalidDataException("SQLite снимка повреждена.");
        }finally{
            // Cleanup failure also blocks publication; the outer finally removes incomplete staging.
            Directory.Delete(scratch,true);
        }
    }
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
            if(top&&new[]{LockName,BootstrapBundles.SessionName,BootstrapBundles.SessionName+".tmp",".backup-complete.json",F5.Shared.DeviceOpsDefaults.Storage.DatabaseName,F5.Shared.DeviceOpsDefaults.Storage.DatabaseName+"-wal",F5.Shared.DeviceOpsDefaults.Storage.DatabaseName+"-shm",F5.Shared.DeviceOpsDefaults.Storage.DatabaseName+"-journal"}.Contains(name,StringComparer.OrdinalIgnoreCase))continue;
            var destination=Path.Combine(target,name);
            using var input=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read);
            using var output=new FileStream(destination,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            input.CopyTo(output);output.Flush(true);
        }
        foreach(var dir in Directory.EnumerateDirectories(source)){
            var name=Path.GetFileName(dir);if(top&&(name.Equals(Backups,StringComparison.OrdinalIgnoreCase)||name==LinuxServer.IdentityName))continue;
            CheckLink(dir);var dest=Path.Combine(target,name);Directory.CreateDirectory(dest);Copy(dir,dest,false);
        }
    }
    internal static string Backup(string root)=>BackupCore(root,null)!;
    /// <summary>Создаёт снимок только при отсутствии свежей проверенной копии. Старые копии не удаляются.</summary>
    internal static string? BackupIfDue(string root,int hours){
        if(hours is <1 or >720)throw new ArgumentOutOfRangeException(nameof(hours));
        return BackupCore(root,TimeSpan.FromHours(hours));
    }
    static string? BackupCore(string root,TimeSpan? interval){
        if(!Directory.Exists(root)||!File.Exists(Path.Combine(root,F5.Shared.DeviceOpsDefaults.Storage.DatabaseName)))throw new IOException("Не найдена существующая база F5. Запустите правильный профиль пользователя.");
        // Older versions do not own the data-directory lock. Refuse if any other F5.Server process is visible.
        var processes=Process.GetProcessesByName("F5.Server");try{if(processes.Any(x=>x.Id!=Environment.ProcessId))throw new IOException("Завершите все процессы F5 Server перед резервным копированием.");}finally{foreach(var process in processes)process.Dispose();}
        using var locked=Lock(root);CheckLink(root);
        var parent=Path.Combine(root,Backups);Directory.CreateDirectory(parent);CheckLink(parent);
        if(interval is TimeSpan period){
            var now=DateTimeOffset.UtcNow;
            // Only inspect names generated by BackupCore. Never traverse linked folders.
            foreach(var candidate in Directory.EnumerateDirectories(parent).OrderByDescending(x=>x,StringComparer.Ordinal)){
                var name=Path.GetFileName(candidate);
                if(name.Length!=48||name[15]!='-'||!Guid.TryParseExact(name[16..],"N",out _)||
                    !DateTimeOffset.TryParseExact(name[..15],"yyyyMMdd-HHmmss",System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.AssumeUniversal|System.Globalization.DateTimeStyles.AdjustToUniversal,out var created)||
                    created<now-period-TimeSpan.FromSeconds(1)||created>now)continue;
                try{
                    CheckLink(candidate);
                    var verified=VerifyBackup(candidate);
                    if(verified>=now-period&&verified<=now)return null;
                }catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException){
                    // An incomplete, damaged or inaccessible snapshot never suppresses a new copy.
                }
            }
        }
        var target=Path.Combine(parent,DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss",System.Globalization.CultureInfo.InvariantCulture)+"-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(target);
        // Keep incomplete backups marked incomplete. No originals are deleted or replaced.
        Copy(root,target,true);
        var database=Path.Combine(root,F5.Shared.DeviceOpsDefaults.Storage.DatabaseName);CheckLink(database);
        using(var from=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=database,Mode=SqliteOpenMode.ReadOnly,Pooling=false}.ToString()))
        using(var to=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=Path.Combine(target,F5.Shared.DeviceOpsDefaults.Storage.DatabaseName),Pooling=false}.ToString())){
            from.Open();to.Open();from.BackupDatabase(to);
            using var check=to.CreateCommand();check.CommandText="PRAGMA quick_check";
            using var rows=check.ExecuteReader();
            if(!rows.Read()||!string.Equals(rows.GetString(0),"ok",StringComparison.Ordinal)||rows.Read())
                throw new IOException("SQLite backup integrity check failed");
        }
        // Publish the completion marker only after the copy and integrity check succeeded.
        var folders=new List<string>();
        var inventory=Inventory(target,folders);
        var marker=Path.Combine(target,Marker);var temp=marker+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            using(var done=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                var manifest=new SnapshotManifest(ReleaseVersion.Current,DateTimeOffset.UtcNow,inventory,folders.ToArray());
                ValidateClubFolders(manifest);
                JsonSerializer.Serialize(done,manifest);
                if(done.Length>MaxMarkerBytes)throw new IOException("Опись снимка превышает допустимый размер.");
                done.Flush(true);
            }
            File.Move(temp,marker,false);
        }finally{try{File.Delete(temp);}catch{/* Preserve the original backup failure. */}}
        return target;
    }
}
