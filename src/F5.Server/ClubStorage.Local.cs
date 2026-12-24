using F5.Shared;
using Microsoft.AspNetCore.DataProtection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

sealed partial class ClubStorage {
    static string ClubKey(string club)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(ClubName(club).ToUpperInvariant())));
    static string Slug(string club)=>ClubKey(club)[..16];
    string ConfigPath(string club)=>Path.Combine(Dir,ClubKey(club)+".json");

    // Only an absent profile selects the default. Access errors, invalid records and
    // unreachable shares must never route a club's writes to a different directory.
    bool HasProfile(string club){
        var path=ConfigPath(club);
        try{
            CheckNotLink(Dir);
            if((File.GetAttributes(Dir)&FileAttributes.Directory)==0)
                throw new InvalidDataException("Каталог настроек хранилища недоступен.");
            CheckNotLink(path);
            return true;
        }
        catch(FileNotFoundException){return false;}
        catch(DirectoryNotFoundException){return false;}
    }
    Saved LocalProfile(string club){
        var root=Path.Combine(dataDir,"club-files",Slug(club));
        return new(ClubName(club),root,"","",DateTimeOffset.UnixEpoch){Local=true};
    }
    Saved Read(string club){
        lock(gate){
            if(!HasProfile(club))return LocalProfile(club);
            var cfg=JsonSerializer.Deserialize<Saved>(File.ReadAllText(ConfigPath(club)));
            if(cfg==null||!string.Equals(cfg.Club,ClubName(club),StringComparison.OrdinalIgnoreCase)||
                string.IsNullOrWhiteSpace(cfg.User)||string.IsNullOrWhiteSpace(cfg.Secret)||Root(cfg.Root)!=cfg.Root)
                throw new InvalidDataException("Проверьте сохранённую настройку NAS.");
            return cfg;
        }
    }
    internal object[] List(string? club){
        if(club==null)return [];
        var cfg=Read(club);
        return [new{club,root=cfg.Local?"Диск сервера · club-files/"+Slug(club):cfg.Root,cfg.User,cfg.Updated,cfg.Local}];
    }
    internal static bool LocalRevision(string? revision)=>revision?.StartsWith("local-v1-",StringComparison.Ordinal)==true;
    public string? Revision(string club){
        lock(gate){
            try{
                if(!HasProfile(club))return "local-v1-"+ClubKey(club);
                // Keep the existing NAS revision format for receipts and integrity baselines.
                return File.GetLastWriteTimeUtc(ConfigPath(club)).Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }catch(Exception e) when(e is IOException or InvalidDataException or UnauthorizedAccessException){return null;}
        }
    }
    internal string? NasRevision(string club)=>Revision(club) is {} r&&!LocalRevision(r)?r:null;

    static string PrepareDirectories(Saved cfg,CancellationToken ct,Action<string,int?>? progress=null){
        var prefix="F5-DeviceOps/clubs/"+Slug(cfg.Club);
        string[] dirs=["F5-DeviceOps","F5-DeviceOps/clubs",prefix,prefix+"/packages",prefix+"/models",
            prefix+"/scenarios",prefix+"/deployment",prefix+"/shared",prefix+"/exports"];
        for(int i=0;i<dirs.Length;i++){
            ct.ThrowIfCancellationRequested();
            var parts=dirs[i].Split('/');
            var parent=Resolve(cfg,string.Join('/',parts[..^1]));
            var target=Path.Combine(parent,parts[^1]);
            if(!Directory.Exists(target))Directory.CreateDirectory(target);
            CheckNotLink(target);
            progress?.Invoke("Каталог: "+dirs[i],20+(i+1)*65/dirs.Length);
        }
        return Resolve(cfg,dirs[^1]);
    }
    void EnsureLocalRoot(Saved cfg,bool create){
        if(OperatingSystem.IsWindows()&&Path.GetFullPath(dataDir).StartsWith(@"\\",StringComparison.Ordinal))
            throw new InvalidDataException("Для локального хранилища нужен каталог данных на диске сервера.");
        CheckNotLink(dataDir);
        foreach(var dir in new[]{Path.Combine(dataDir,"club-files"),cfg.Root}){
            if(create)Directory.CreateDirectory(dir);
            CheckNotLink(dir);
        }
    }
    async Task<T> RunLocal<T>(Saved cfg,Func<Saved,Task<T>> action,CancellationToken ct){
        try{
            EnsureLocalRoot(cfg,true);
            PrepareDirectories(cfg,ct);
            return await action(cfg);
        }catch(UnauthorizedAccessException){throw new InvalidDataException("Нет доступа к папке клуба. Проверьте права F5 Server.");}
        catch(IOException){throw new InvalidDataException("Не удалось выполнить операцию на диске сервера. Проверьте путь, занятость файла и свободное место.");}
    }
    // Gate the final switch across all admin sessions, including an in-flight
    // file transfer or cache population on another computer.
    int activeOperations;
    void RequireIdle(){
        if(activeOperations!=0)throw new InvalidDataException("Подождите завершения операций с файлами и повторите переключение.");
    }
    async Task<T> With<T>(string club,Func<Saved,Task<T>> action,CancellationToken ct){
        Saved cfg;
        lock(gate){cfg=Read(club);activeOperations++;}
        try{return await Run(cfg,cfg.Local?"":protector.Unprotect(cfg.Secret),action,ct);}
        finally{lock(gate){activeOperations--;}}
    }
    public async Task Forget(string club,CancellationToken ct){
        await configWrites.WaitAsync(ct);
        try{
            // Probe the destination before dropping credentials. Never remove either set of files.
            await Run(LocalProfile(club),"",cfg=>ProbeStorage(cfg,ct),ct);
            lock(gate){
                ct.ThrowIfCancellationRequested();
                RequireIdle();
                if(HasProfile(club))File.Delete(ConfigPath(club));
            }
        }finally{configWrites.Release();}
    }
    static async Task<bool> ProbeStorage(Saved cfg,CancellationToken ct){
        var root=Resolve(cfg,"");
        using(var e=Directory.EnumerateFileSystemEntries(root).GetEnumerator())e.MoveNext();
        var folder=Resolve(cfg,"F5-DeviceOps/clubs/"+Slug(cfg.Club)+"/exports");
        ProbeReadWrite(Path.Combine(folder,".f5-upload-"+Guid.NewGuid().ToString("N")+".part"),ct);
        await PrepareGuestStorage(cfg,ct);
        return true;
    }

    // An empty local cache must not disable the agent's regular download path.
    // SendModel checks the license and full SHA-256 before serving each file.
    internal bool UseModelCache(string club){
        try{
            var cfg=Read(club);
            if(!cfg.Local)return true;
            EnsureLocalRoot(cfg,false);
            var folder=ModelFolder(cfg,false);
            var license=Path.Combine(folder,"LICENSE");
            CheckNotLink(license);
            if(new FileInfo(license).Length is <=0 or >AiModelFiles.MaxLicense||!AiModelFiles.LicenseValid(File.ReadAllBytes(license)))return false;
            foreach(var part in ModelCacheCatalog.Parts){
                var path=Path.Combine(folder,part.Name);
                CheckNotLink(path);
                if(new FileInfo(path).Length is <=4 or >ModelCacheCatalog.MaxPart)return false;
            }
            return true;
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidDataException or JsonException){return false;}
    }
}
