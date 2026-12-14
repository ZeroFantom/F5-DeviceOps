using F5.Shared;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Win32.SafeHandles;
using Microsoft.AspNetCore.Http.Features;

// SMB access is confined to the configured share and performed with per-operation outbound credentials.
sealed class ClubStorage(string dataDir, IDataProtectionProvider protection,DependencyDiagnostics? diagnostics=null) {
    public const long MaxUpload = 2L * 1024 * 1024 * 1024;
    public const long MaxBrowserDownload = 512L * 1024 * 1024;
    const int MaxEntries = 2000;
    internal const string DefaultRoot=@"\\truenas\SMBAdmin";
    internal const string DefaultUser="f5admin";
    const string DefaultPasswordVariable="F5_NAS_PASSWORD";
    readonly SemaphoreSlim configWrites=new(1,1);
    static string? DefaultPassword()=>Environment.GetEnvironmentVariable(DefaultPasswordVariable);
    // Explicit administrator configuration only; never discover or redirect credentials to a guessed NAS.
    static string ConfiguredDefaultRoot()=>Root(Environment.GetEnvironmentVariable("F5_NAS_ROOT") is { Length: >0 } value?value:DefaultRoot);
    internal static object DefaultProfile()=>new{root=ConfiguredDefaultRoot(),user=DefaultUser,serverPasswordAvailable=!string.IsNullOrEmpty(DefaultPassword())};
    readonly IDataProtector protector = protection.CreateProtector("F5.ClubStorage.v1");
    readonly SemaphoreSlim io = new(3);
    readonly NasRecoveryGate recovery=new();
    readonly SemaphoreSlim fileWrites=new(1,1);
    const string TrashName="F5TRASH";
    const int MaxTrash=2000;
    public record TrashEntry(string Id,string Path,bool Directory,long? Bytes,DateTimeOffset DeletedAt);
    public record TrashList(TrashEntry[] Entries,bool Truncated,int Skipped);
    public record TrashAction(string Id,string Action,bool Confirmed);
    static string? TrashRoot(Saved cfg,bool create){
        CheckNotLink(cfg.Root);
        var root=Path.Combine(cfg.Root,TrashName);
        if(create)Directory.CreateDirectory(root);
        try{CheckNotLink(root);}catch(FileNotFoundException) when(!create){return null;}catch(DirectoryNotFoundException) when(!create){return null;}
        var club=Path.Combine(root,Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(cfg.Club.ToUpperInvariant()))));
        if(create)Directory.CreateDirectory(club);
        try{CheckNotLink(club);}catch(FileNotFoundException) when(!create){return null;}catch(DirectoryNotFoundException) when(!create){return null;}
        return club;
    }
    static string TrashItem(string root,string id){
        if(!Guid.TryParseExact(id,"N",out var guid)||guid.ToString("N")!=id)throw new InvalidDataException("Некорректный ID корзины.");
        var item=Path.Combine(root,id);CheckNotLink(item);return item;
    }
    static TrashEntry ReadTrashEntry(string item,string id){
        var manifest=Path.Combine(item,"entry.json");CheckNotLink(manifest);
        using var stream=new FileStream(manifest,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(stream.Length is <1 or >8192)throw new InvalidDataException("Некорректная запись корзины.");
        var entry=JsonSerializer.Deserialize<TrashEntry>(stream)??throw new InvalidDataException("Некорректная запись корзины.");
        if(entry.Id!=id||entry.DeletedAt==default)throw new InvalidDataException("Некорректная запись корзины.");
        MutableParts(entry.Path);
        var payload=Path.Combine(item,"payload");CheckNotLink(payload);
        if(((File.GetAttributes(payload)&FileAttributes.Directory)!=0)!=entry.Directory)throw new InvalidDataException("Тип объекта корзины изменился.");
        return entry;
    }
    static void TrashSource(Saved cfg,string relative,string source,bool directory,CancellationToken ct){
        var root=TrashRoot(cfg,true)!;
        if(Directory.EnumerateFileSystemEntries(root).Take(MaxTrash).Count()>=MaxTrash)throw new InvalidDataException("Корзина заполнена. Восстановите или окончательно удалите ненужные объекты.");
        var id=Guid.NewGuid().ToString("N");var item=Path.Combine(root,id);CheckDestination(item);Directory.CreateDirectory(item);CheckNotLink(item);
        var manifest=Path.Combine(item,"entry.json");
        var entry=new TrashEntry(id,relative,directory,directory?null:new FileInfo(source).Length,DateTimeOffset.UtcNow);
        // Persist original path before moving. Never erase metadata on an uncertain SMB error.
        using(var stream=new FileStream(manifest,FileMode.CreateNew,FileAccess.Write,FileShare.None)){JsonSerializer.Serialize(stream,entry);stream.Flush(true);}
        ct.ThrowIfCancellationRequested();CheckNotLink(source);CheckNotLink(item);
        var payload=Path.Combine(item,"payload");
        if(directory)Directory.Move(source,payload);else File.Move(source,payload,false);
    }
    static TrashList ListTrashCore(Saved cfg,CancellationToken ct){
        var root=TrashRoot(cfg,false);if(root==null)return new([],false,0);
        var entries=new List<TrashEntry>();int count=0,skipped=0;bool truncated=false;
        foreach(var p in Directory.EnumerateFileSystemEntries(root)){
            ct.ThrowIfCancellationRequested();if(count++>=MaxTrash){truncated=true;break;}
            var id=Path.GetFileName(p);
            try{entries.Add(ReadTrashEntry(TrashItem(root,id),id));}
            catch(Exception e) when(e is IOException or InvalidDataException or JsonException or UnauthorizedAccessException){skipped++;}
        }
        return new(entries.OrderByDescending(x=>x.DeletedAt).ToArray(),truncated,skipped);
    }
    static bool ChangeTrashCore(Saved cfg,TrashAction req,CancellationToken ct){
        if(!req.Confirmed||req.Action is not ("restore" or "purge"))throw new InvalidDataException("Подтвердите действие с корзиной.");
        var root=TrashRoot(cfg,false)??throw new InvalidDataException("Корзина пуста.");
        var item=TrashItem(root,req.Id);var entry=ReadTrashEntry(item,req.Id);var payload=Path.Combine(item,"payload");
        ct.ThrowIfCancellationRequested();CheckNotLink(payload);
        if(req.Action=="restore"){
            var parts=MutableParts(entry.Path);var parent=Resolve(cfg,string.Join('/',parts[..^1]));var target=Path.Combine(parent,parts[^1]);
            CheckDestination(target);CheckNotLink(parent);
            if(entry.Directory)Directory.Move(payload,target);else File.Move(payload,target,false);
        }else if(entry.Directory){
            if(Directory.EnumerateFileSystemEntries(payload).Any())throw new InvalidDataException("Нельзя окончательно удалить непустую папку.");
            Directory.Delete(payload,false);
        }else File.Delete(payload);
        try{File.Delete(Path.Combine(item,"entry.json"));Directory.Delete(item,false);}catch(IOException){}catch(UnauthorizedAccessException){}
        return true;
    }
    async Task<T> FileWrite<T>(Func<Task<T>> run,CancellationToken ct){
        if(!await fileWrites.WaitAsync(0,ct))throw new InvalidDataException("Выполняется другое изменение файлов. Повторите позднее.");
        try{return await run();}finally{fileWrites.Release();}
    }
    public Task<TrashList> Trash(string club,CancellationToken ct)=>FileWrite(()=>With(club,cfg=>Task.FromResult(ListTrashCore(cfg,ct)),ct),ct);
    public Task<bool> ChangeTrash(string club,TrashAction req,CancellationToken ct)=>FileWrite(()=>With(club,cfg=>Task.FromResult(ChangeTrashCore(cfg,req,ct)),ct),ct);
    internal static void TrashSelfTest(){
        NasRecoveryGate.SelfTest();
        var root=Path.Combine(Path.GetTempPath(),"f5-trash-test-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        try{
            var cfg=new Saved("Test",root,"","",DateTimeOffset.UtcNow);
            var file=Path.Combine(root,"test.txt");File.WriteAllText(file,"preserve");
            var preview=PreviewCore(cfg,"test.txt",default).GetAwaiter().GetResult();
            if(preview.Kind!="text"||preview.Content!="preserve")throw new Exception("Text preview failed");
            File.WriteAllBytes(Path.Combine(root,"binary.txt"),[0,255,1]);
            try{PreviewCore(cfg,"binary.txt",default).GetAwaiter().GetResult();throw new Exception("Binary preview accepted");}catch(InvalidDataException){}
            var req=new FileAction("test.txt","delete",null,File.GetLastWriteTimeUtc(file),false,true);
            ApplyFileAction(cfg,req,default,(_,_)=>{}).GetAwaiter().GetResult();
            var item=ListTrashCore(cfg,default).Entries.Single();
            if(File.Exists(file)||item.Path!="test.txt")throw new InvalidOperationException("Trash move failed");
            if(ListTrashCore(cfg with{Club="Other"},default).Entries.Length!=0)throw new InvalidOperationException("Trash club isolation failed");
            File.WriteAllText(file,"collision");
            try{ChangeTrashCore(cfg,new(item.Id,"restore",true),default);throw new Exception("Restore overwrote file");}catch(InvalidDataException){}
            if(File.ReadAllText(file)!="collision"||ListTrashCore(cfg,default).Entries.Length!=1)throw new Exception("Restore collision changed data");
            File.Delete(file);ChangeTrashCore(cfg,new(item.Id,"restore",true),default);
            if(File.ReadAllText(file)!="preserve"||ListTrashCore(cfg,default).Entries.Length!=0)throw new Exception("Restore failed");
            TrashSource(cfg,"test.txt",file,false,default);item=ListTrashCore(cfg,default).Entries.Single();
            try{ChangeTrashCore(cfg,new(item.Id,"purge",false),default);throw new Exception("Unconfirmed purge accepted");}catch(InvalidDataException){}
            ChangeTrashCore(cfg,new(item.Id,"purge",true),default);
            if(File.Exists(file)||ListTrashCore(cfg,default).Entries.Length!=0)throw new Exception("Purge failed");
            foreach(var path in new[]{"F5TRASH","f5trash/a","../outside","F5-DeviceOps/test",""}){
                try{MutableParts(path);throw new Exception("Protected path accepted");}catch(InvalidDataException){}
            }
            File.WriteAllText(file,"direct deletion");
            var direct=new FileAction("test.txt","delete-permanent",null,File.GetLastWriteTimeUtc(file),false,true);
            try{ApplyFileAction(cfg,direct,default,(_,_)=>{}).GetAwaiter().GetResult();throw new Exception("Unconfirmed direct delete accepted");}catch(InvalidDataException){}
            if(!File.Exists(file))throw new Exception("Unconfirmed direct deletion changed data");
            ApplyFileAction(cfg,direct with{PermanentConfirmed=true},default,(_,_)=>{}).GetAwaiter().GetResult();
            if(File.Exists(file)||ListTrashCore(cfg,default).Entries.Length!=0)throw new Exception("Direct delete failed");
            // A disabled or obstructed F5 trash directory may never cause implicit permanent deletion.
            var blocked=Path.Combine(root,"blocked");Directory.CreateDirectory(blocked);
            var blockedCfg=cfg with{Root=blocked};
            File.WriteAllText(Path.Combine(blocked,"F5TRASH"),"not a directory");
            var retained=Path.Combine(blocked,"retain.txt");File.WriteAllText(retained,"keep");
            var regular=new FileAction("retain.txt","delete",null,File.GetLastWriteTimeUtc(retained),false,true);
            try{ApplyFileAction(blockedCfg,regular,default,(_,_)=>{}).GetAwaiter().GetResult();throw new Exception("Unexpected trash success");}catch(IOException){}catch(UnauthorizedAccessException){}
            if(File.ReadAllText(retained)!="keep")throw new Exception("Failed trash operation deleted source");
            ApplyFileAction(blockedCfg,regular with{Action="delete-permanent",PermanentConfirmed=true},default,(_,_)=>{}).GetAwaiter().GetResult();
            if(File.Exists(retained))throw new Exception("Explicit direct deletion with unavailable trash failed");
            Console.WriteLine("PASS: SMB trash, restore collision, club isolation, confirmation, protected paths and explicit direct deletion");
        }finally{Directory.Delete(root,true);}
    }
    readonly object gate = new();
    string Dir => Path.Combine(dataDir,"club-storage");
    record Saved(string Club,string Root,string User,string Secret,DateTimeOffset Updated);
    public record Config(string Club,string Root,string User,string Password);
    public record Entry(string Name,bool Directory,long? Bytes,DateTimeOffset Modified);
    public record Folder(string Path,Entry[] Entries,bool Truncated);
    public record CreateFolder(string Path,string Name);
    public record FileAction(string Path,string Action,string? Destination,DateTimeOffset ExpectedModified,bool Directory,bool Confirmed,bool PermanentConfirmed=false);
    public record FilePreview(string Kind,string Content,long Bytes);
    static readonly HashSet<string> PreviewTextExtensions=new(StringComparer.OrdinalIgnoreCase){".txt",".log",".json",".csv",".ini",".cfg",".xml",".md",".yaml",".yml"};
    static async Task<FilePreview> PreviewCore(Saved cfg,string relative,CancellationToken ct){
        MutableParts(relative);
        var path=Resolve(cfg,relative);var extension=Path.GetExtension(path);
        bool png=extension.Equals(".png",StringComparison.OrdinalIgnoreCase);
        if(!png&&!PreviewTextExtensions.Contains(extension))throw new InvalidDataException("Предпросмотр поддерживает только текстовые файлы и PNG.");
        await using var f=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,4096,true);
        var limit=png?2*1024*1024:64*1024;
        if(f.Length>limit)throw new InvalidDataException(png?"Лимит PNG: 2 МиБ.":"Лимит текста: 64 КиБ.");
        var bytes=new byte[(int)f.Length];await f.ReadExactlyAsync(bytes,ct);
        if(png){
            if(bytes.Length<33||!bytes.AsSpan(0,8).SequenceEqual(new byte[]{137,80,78,71,13,10,26,10})||
                System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(8,4))!=13||
                !bytes.AsSpan(12,4).SequenceEqual("IHDR"u8))throw new InvalidDataException("Некорректный PNG.");
            var width=System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(16,4));
            var height=System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(20,4));
            if(width is 0 or >4096||height is 0 or >4096||(ulong)width*height>8_000_000)throw new InvalidDataException("Изображение слишком велико.");
            return new("png",Convert.ToBase64String(bytes),bytes.Length);
        }
        try{
            var value=new UTF8Encoding(false,true).GetString(bytes).TrimStart('\uFEFF');
            if(value.Any(c=>char.IsControl(c)&&c is not ('\r' or '\n' or '\t')))throw new InvalidDataException("Файл содержит двоичные данные.");
            return new("text",value,bytes.Length);
        }catch(DecoderFallbackException){throw new InvalidDataException("Поддерживается текст в UTF-8.");}
    }
    public Task<FilePreview> Preview(string club,string path,CancellationToken ct)=>With(club,cfg=>PreviewCore(cfg,path,ct),ct);
    static string[] MutableParts(string? path,bool rootAllowed=false){
        var parts=Parts(path);
        if((parts.Length==0&&!rootAllowed)||(parts.Length>0&&parts[0].Equals("F5-DeviceOps",StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("Корень и служебный каталог F5 защищены от этой операции.");
        return parts;
    }
    static void CheckDestination(string p){
        try{_ = File.GetAttributes(p);throw new InvalidDataException("Объект назначения уже существует. Перезапись запрещена.");}
        catch(FileNotFoundException){}catch(DirectoryNotFoundException){}
    }
    static async Task<bool> ApplyFileAction(Saved cfg,FileAction req,CancellationToken ct,Action<string,int?> progress){
        if(!req.Confirmed||req.Action is not ("rename" or "move" or "copy" or "delete" or "delete-permanent")||
            (req.Action=="delete-permanent")!=req.PermanentConfirmed)
            throw new InvalidDataException("Подтвердите допустимое действие. Удаление без корзины требует отдельного подтверждения.");
        var parts=MutableParts(req.Path);
        var source=Resolve(cfg,req.Path);var attributes=File.GetAttributes(source);
        var directory=(attributes&FileAttributes.Directory)!=0;
        var modified=directory?Directory.GetLastWriteTimeUtc(source):File.GetLastWriteTimeUtc(source);
        // Browser dates are millisecond precision; reject changed objects instead of blindly using a stale listing.
        if(directory!=req.Directory||new DateTimeOffset(modified,TimeSpan.Zero).ToUnixTimeMilliseconds()!=req.ExpectedModified.ToUnixTimeMilliseconds())
            throw new InvalidDataException("Объект изменился. Обновите каталог и повторите действие.");
        ct.ThrowIfCancellationRequested();
        if(req.Action is "delete" or "delete-permanent"){
            if(req.Destination!=null)throw new InvalidDataException("Для удаления не нужен путь назначения.");
            CheckNotLink(source);
            if(directory&&Directory.EnumerateFileSystemEntries(source).Any())throw new InvalidDataException("Удалять можно только пустые папки.");
            if(req.Action=="delete-permanent"){
                // Explicit direct deletion only. Never fall back to this on a trash error.
                progress("Удаление без корзины F5",null);
                ct.ThrowIfCancellationRequested();CheckNotLink(source);
                if(directory)Directory.Delete(source,false);else File.Delete(source);
            }else{
                progress("Перемещение в корзину",null);
                TrashSource(cfg,req.Path,source,directory,ct);
            }
            return true;
        }
        var dest=MutableParts(req.Destination);
        if(directory&&req.Action=="copy")throw new InvalidDataException("Копирование папок пока не поддерживается.");
        if(req.Action=="rename"&&!parts[..^1].SequenceEqual(dest[..^1],StringComparer.OrdinalIgnoreCase))
            throw new InvalidDataException("Для перемещения выберите соответствующую операцию.");
        if(parts.SequenceEqual(dest,StringComparer.OrdinalIgnoreCase)||directory&&dest.Length>parts.Length&&dest[..parts.Length].SequenceEqual(parts,StringComparer.OrdinalIgnoreCase))
            throw new InvalidDataException("Нельзя перемещать объект в себя или копировать поверх себя.");
        var parent=Resolve(cfg,string.Join('/',dest[..^1]));
        if(!Directory.Exists(parent))throw new InvalidDataException("Папка назначения не найдена.");
        var target=Path.Combine(parent,dest[^1]);CheckDestination(target);
        if(req.Action=="copy"){
            await using var input=new FileStream(source,FileMode.Open,FileAccess.Read,FileShare.Read,128*1024,true);
            if(input.Length>MaxUpload)throw new InvalidDataException("Лимит копирования: 2 ГиБ.");
            var temp=Path.Combine(parent,".f5-upload-"+Guid.NewGuid().ToString("N")+".part");
            try{await using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None,128*1024,true)){
                await Copy(input,output,input.Length,progress,ct);await output.FlushAsync(ct);
            }ct.ThrowIfCancellationRequested();CheckNotLink(parent);File.Move(temp,target,false);}
            finally{try{File.Delete(temp);}catch{}}
        }else{
            progress(req.Action=="rename"?"Переименование":"Перемещение",null);CheckNotLink(source);CheckNotLink(parent);
            if(directory)Directory.Move(source,target);else File.Move(source,target,false);
        }
        return true;
    }
    public Task<bool> Modify(string club,FileAction req,CancellationToken ct,Action<string,int?> progress)=>FileWrite(()=>With(club,cfg=>ApplyFileAction(cfg,req,ct,progress),ct),ct);
    static string ClubName(string? club) { if(string.IsNullOrWhiteSpace(club)||club.Trim().Length>80||club.Any(char.IsControl))throw new InvalidDataException("Укажите название клуба (1–80 символов).");return club.Trim(); }
    string ConfigPath(string club)=>Path.Combine(Dir,Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(ClubName(club).ToUpperInvariant())))+".json");
    // Only expose fixed messages and numeric Win32 codes, never exception details or credentials.
    internal static string? SmbFailure(int code)=>code switch{
        53 or 67 or 1231 or 1232 or 11001 or 11002 => "SMB: сетевой путь недоступен. Проверьте DNS имени NAS, TCP 445 и маршруты VPN/Fixnet; проверьте автоматическое обнаружение NAS в настройках хранилища.",
        64 or 121 or 1460 => "SMB: соединение прервано или истекло время ожидания. Проверьте маршрут и доступность TCP 445 при включённом VPN.",
        5 or 65 or 86 or 1326 or 1909 => "SMB: доступ запрещён или учётные данные отклонены. Проверьте права и пароль.",
        1219 => "SMB: конфликт сетевых подключений с разными учётными данными.",
        _ => null
    };
    static int SmbCode(Exception error)=>error is Win32Exception native?native.NativeErrorCode:
        (error.HResult & unchecked((int)0xffff0000))==unchecked((int)0x80070000)?error.HResult & 0xffff:0;
    static void WindowsOnly(){if(!OperatingSystem.IsWindows())throw new InvalidDataException("SMB через учётные данные поддерживается сервером F5 на Windows.");}
    static string Segment(string s){if(s.Length is <1 or >255||s is "." or ".."||s.Equals(TrashName,StringComparison.OrdinalIgnoreCase)||s.StartsWith(".f5-upload-",StringComparison.OrdinalIgnoreCase)||s.EndsWith('.')||s.EndsWith(' ')||s.Any(c=>char.IsControl(c)||"<>:\"/\\|?*".Contains(c))||Regex.IsMatch(s,@"\A(?:CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³])(?:\.|\z)",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))throw new InvalidDataException("Недопустимое имя файла или папки.");return s;}
    static string Root(string? value){if(value==null||!value.StartsWith(@"\\")||value.Length>260)throw new InvalidDataException(@"Укажите UNC-путь: \\server\share.");var parts=value.TrimEnd('\\')[2..].Split('\\');if(parts.Length!=2||!Regex.IsMatch(parts[0],@"\A[A-Za-z0-9][A-Za-z0-9.-]{0,252}\z")||parts[0].EndsWith('.')||parts[0].Contains("..")||parts[1].EndsWith('$'))throw new InvalidDataException("Разрешён только корень именованного SMB-ресурса (без административных ресурсов).");return @"\\"+parts[0]+"\\"+Segment(parts[1]);}
    static string[] Parts(string? relative){if(string.IsNullOrEmpty(relative))return [];if(relative.Length>1000)throw new InvalidDataException("Слишком длинный путь.");var parts=relative.Split('/');if(parts.Length>20)throw new InvalidDataException("Слишком глубокий путь.");return parts.Select(Segment).ToArray();}
    static void CheckNotLink(string path){if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("Переход по ссылкам и точкам повторной обработки запрещён.");}
    static string Resolve(Saved cfg,string? relative){var p=cfg.Root;CheckNotLink(p);foreach(var part in Parts(relative)){p=Path.Combine(p,part);CheckNotLink(p);}return p;}
    Saved Read(string club){lock(gate){var p=ConfigPath(club);if(!File.Exists(p))throw new InvalidDataException("Настройте сетевой ресурс этого клуба.");return JsonSerializer.Deserialize<Saved>(File.ReadAllText(p))??throw new InvalidDataException("Настройка повреждена.");}}
    public object[] List(){lock(gate){if(!Directory.Exists(Dir))return [];return Directory.EnumerateFiles(Dir,"*.json").Select(p=>{try{return JsonSerializer.Deserialize<Saved>(File.ReadAllText(p));}catch{return null;}}).Where(s=>s!=null).Select(s=>(object)new {s!.Club,s.Root,s.User,s.Updated}).ToArray();}}
    [DllImport("advapi32.dll",EntryPoint="LogonUserW",CharSet=CharSet.Unicode,SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)]
    static extern bool LogonUser(string user,string? domain,string password,int logonType,int provider,out SafeAccessTokenHandle token);
    async Task<T> Run<T>(Saved cfg,string password,Func<Saved,Task<T>> action,CancellationToken ct){WindowsOnly();if(!await io.WaitAsync(0,ct))throw new InvalidDataException("Хранилище занято: не более трёх операций одновременно.");
        NasRecoveryGate.Attempt? attempt=null;
        try{
        ct.ThrowIfCancellationRequested();
        // Updated identifies the saved configuration, not the current DNS answer.
        var key=cfg.Club.ToUpperInvariant()+"|"+cfg.Updated.UtcTicks.ToString(System.Globalization.CultureInfo.InvariantCulture);
        attempt=recovery.Enter(key,Environment.TickCount64);
        var user=cfg.User;string? domain=null;var sep=user.IndexOf('\\');if(sep>=0){domain=user[..sep];user=user[(sep+1)..];}else if(!user.Contains('@'))domain=cfg.Root.Split('\\')[2];
        // Keep the original account domain even when the effective UNC uses the resolved IPv4.
        var host=cfg.Root.Split('\\')[2];
        var localIp=await NasLocalDns.Resolve(host,ct);
        var effective=localIp==null?cfg:cfg with{Root=@"\\"+localIp+"\\"+cfg.Root.Split('\\')[3]};
        if(!LogonUser(user,domain,password,9,3,out var token)){token?.Dispose();throw new Win32Exception(Marshal.GetLastWin32Error());}
        using(token){
            // Synchronous SMB metadata calls must not execute on the HTTP request continuation.
            // Keep the semaphore and impersonation alive until the real operation finishes.
            var result=await Task.Run(()=>{
                if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException();
                return WindowsIdentity.RunImpersonatedAsync(token,()=>action(effective));
            },CancellationToken.None);
            recovery.Complete(attempt.Value,Environment.TickCount64,true,0);attempt=null;
            return result;
        }
    }catch(Exception e){
        if(attempt is {} current){
            var code=SmbCode(e);recovery.Complete(current,Environment.TickCount64,false,code);attempt=null;
            // Do not log paths, credentials, raw exception messages or request cancellations.
            if(!ct.IsCancellationRequested){
                if(NasRecoveryGate.NetworkFailure(code))diagnostics?.Report(DependencyDiagnostics.Failure.NasNetwork,e);
                else if(code==1219)diagnostics?.Report(DependencyDiagnostics.Failure.NasConflict,e);
                else if(code is 5 or 65 or 86 or 1326 or 1909||e is UnauthorizedAccessException)diagnostics?.Report(DependencyDiagnostics.Failure.NasAccess,e);
            }
        }
        throw;
    }finally{io.Release();}}
    Task<T> With<T>(string club,Func<Saved,Task<T>> action,CancellationToken ct){WindowsOnly();var cfg=Read(club);return Run(cfg,protector.Unprotect(cfg.Secret),action,ct);}
    public async Task Save(Config req,CancellationToken ct,Action<string,int?> progress){
        await configWrites.WaitAsync(ct);
        try{await SaveCore(req,ct,progress);}finally{configWrites.Release();}
    }
    public async Task SaveDefault(string club,CancellationToken ct,Action<string,int?> progress){
        await configWrites.WaitAsync(ct);
        try{
            if(File.Exists(ConfigPath(club)))throw new InvalidDataException("Хранилище уже настроено. Сохранённые реквизиты не заменены.");
            var password=DefaultPassword();
            if(string.IsNullOrEmpty(password))throw new InvalidDataException("Пароль NAS не задан на сервере. Введите его при первичной настройке.");
            await SaveCore(new Config(club,ConfiguredDefaultRoot(),DefaultUser,password),ct,progress);
        }finally{configWrites.Release();}
    }
    internal static string? ConfigurationError(string? root,string? user,string? password){
        try{_=Root(root);}catch(InvalidDataException e){return e.Message;}
        if(string.IsNullOrWhiteSpace(user))return "Введите логин SMB.";
        if(user.Length>256||user.Any(char.IsControl)||user.Count(c=>c=='\\')>1||user.StartsWith('\\')||user.EndsWith('\\'))return "Некорректный логин SMB. Используйте имя пользователя или ДОМЕН\\пользователь (до 256 символов).";
        if(string.IsNullOrEmpty(password))return "Введите пароль SMB.";
        if(password.Length>512)return "Пароль SMB должен содержать не более 512 символов.";
        return null;
    }
    async Task SaveCore(Config req,CancellationToken ct,Action<string,int?> progress){WindowsOnly();var club=ClubName(req.Club);if(ConfigurationError(req.Root,req.User,req.Password) is {} error)throw new InvalidDataException(error);var root=Root(req.Root);var cfg=new Saved(club,root,req.User.Trim(),protector.Protect(req.Password),DateTimeOffset.UtcNow);
        // NEW_CREDENTIALS alone does not validate the credentials. Test actual directory access before saving.
        progress("Проверка учётных данных и доступа к SMB",10);
        await Run(cfg,req.Password,effective=>{
            var path=Resolve(effective,"");using(var e=Directory.EnumerateFileSystemEntries(path).GetEnumerator())e.MoveNext();
            // Club namespace is deterministic and collision-resistant, even if several clubs share one NAS.
            var slug=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(club.ToUpperInvariant())))[..16];
            var dirs=new[]{"F5-DeviceOps","F5-DeviceOps/clubs","F5-DeviceOps/clubs/"+slug,"F5-DeviceOps/clubs/"+slug+"/packages","F5-DeviceOps/clubs/"+slug+"/models","F5-DeviceOps/clubs/"+slug+"/scenarios","F5-DeviceOps/clubs/"+slug+"/deployment","F5-DeviceOps/clubs/"+slug+"/shared","F5-DeviceOps/clubs/"+slug+"/exports"};
            for(int i=0;i<dirs.Length;i++){ct.ThrowIfCancellationRequested();var d=dirs[i];var parts=d.Split('/');var parent=Resolve(effective,string.Join('/',parts[..^1]));var target=Path.Combine(parent,parts[^1]);if(Directory.Exists(target))CheckNotLink(target);else{Directory.CreateDirectory(target);CheckNotLink(target);}progress("Каталог: "+d,20+(i+1)*65/dirs.Length);}
            // Confirm write access with a unique, temporary probe; never overwrite existing files.
            var probe=Path.Combine(Resolve(effective,dirs[^1]),".f5-upload-"+Guid.NewGuid().ToString("N")+".part");
            ProbeReadWrite(probe,ct);
            progress("Права записи подтверждены",90);return Task.FromResult(true);
        },ct);
        progress("Сохранение защищённой конфигурации",95);
        lock(gate){Directory.CreateDirectory(Dir);var path=ConfigPath(club);var tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";try{File.WriteAllText(tmp,JsonSerializer.Serialize(cfg));File.Move(tmp,path,true);}finally{File.Delete(tmp);}}
    }
    // Read back a random marker and delete only the unique file created by this invocation.
    // A failed CreateNew must not delete an existing file.
    static void ProbeReadWrite(string probe,CancellationToken ct){
        var marker=RandomNumberGenerator.GetBytes(32);bool created=false;
        try{
            ct.ThrowIfCancellationRequested();
            using(var f=new FileStream(probe,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                created=true;f.Write(marker);f.Flush(true);
            }
            ct.ThrowIfCancellationRequested();
            using(var f=new FileStream(probe,FileMode.Open,FileAccess.Read,FileShare.Read)){
                if(f.Length!=marker.Length)throw new IOException("NAS probe length mismatch");
                var read=new byte[marker.Length];f.ReadExactly(read);
                if(!CryptographicOperations.FixedTimeEquals(marker,read))throw new IOException("NAS probe content mismatch");
            }
        }finally{if(created)File.Delete(probe);}
    }
    /// <summary>Повторно проверяет сохранённый NAS без замены учётных данных.
    /// Возвращает ревизию только после реального чтения, записи, чтения маркера и удаления.</summary>
    internal async Task<string> VerifyForInitialization(string club,CancellationToken ct){
        await configWrites.WaitAsync(ct);
        try{
            var expected=Revision(club)??throw new InvalidDataException("Сначала настройте NAS клуба.");
            await With(club,effective=>{
                var root=Resolve(effective,"");
                using(var e=Directory.EnumerateFileSystemEntries(root).GetEnumerator())e.MoveNext();
                var slug=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(club.ToUpperInvariant())))[..16];
                var folder=Resolve(effective,"F5-DeviceOps/clubs/"+slug+"/exports");
                ProbeReadWrite(Path.Combine(folder,".f5-upload-"+Guid.NewGuid().ToString("N")+".part"),ct);
                return Task.FromResult(true);
            },ct);
            if(Revision(club)!=expected)throw new InvalidDataException("Конфигурация NAS изменилась во время проверки.");
            return expected;
        }finally{configWrites.Release();}
    }
    internal static void InitializationProbeSelfTest(){
        var root=Path.Combine(Path.GetTempPath(),"f5-nas-probe-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        try{
            var probe=Path.Combine(root,"probe");
            ProbeReadWrite(probe,CancellationToken.None);
            if(File.Exists(probe))throw new Exception("NAS probe not removed");
            File.WriteAllText(probe,"existing");
            bool collision=false;try{ProbeReadWrite(probe,CancellationToken.None);}catch(IOException){collision=true;}
            if(!collision||File.ReadAllText(probe)!="existing")throw new Exception("Existing NAS file modified");
            using var cancel=new CancellationTokenSource();cancel.Cancel();
            bool cancelled=false;try{ProbeReadWrite(Path.Combine(root,"cancelled"),cancel.Token);}catch(OperationCanceledException){cancelled=true;}
            if(!cancelled||File.Exists(Path.Combine(root,"cancelled")))throw new Exception("Cancelled probe created file");
            Console.WriteLine("PASS: NAS initialization read/write probe, collision and cleanup");
        }finally{Directory.Delete(root,true);}
    }
    string PackageFolder(Saved cfg){
        var slug=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(cfg.Club.ToUpperInvariant())))[..16];
        return Resolve(cfg,"F5-DeviceOps/clubs/"+slug+"/packages");
    }
    public string? Revision(string club){try{var p=ConfigPath(club);return File.Exists(p)?File.GetLastWriteTimeUtc(p).Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture):null;}catch{return null;}}
    // Open local files outside impersonation; only the NAS leg uses SMB credentials.
    public Task<bool> RestorePackage(string club,string sha,long size,Stream local,CancellationToken ct)=>With(club,async cfg=>{
        if(!F5.Shared.CentralAssets.HashValid(sha)||size<=0||size>F5.Shared.CentralAssets.MaxPackage)throw new InvalidDataException("Invalid package metadata");
        var p=Path.Combine(PackageFolder(cfg),sha.ToUpperInvariant()+".exe");if(!File.Exists(p))return false;CheckNotLink(p);
        await using var f=new FileStream(p,FileMode.Open,FileAccess.Read,FileShare.Read,128*1024,true);if(f.Length!=size)return false;
        await Copy(f,local,size,(_,_)=>{},ct);return true;
    },ct);
    public Task<bool> MirrorPackage(string club,string sha,long size,Stream local,CancellationToken ct)=>With(club,async cfg=>{
        if(!F5.Shared.CentralAssets.HashValid(sha)||size<=0||size>F5.Shared.CentralAssets.MaxPackage)throw new InvalidDataException("Invalid package metadata");
        var folder=PackageFolder(cfg);var p=Path.Combine(folder,sha.ToUpperInvariant()+".exe");
        if(File.Exists(p)){CheckNotLink(p);return false;} // A pre-existing NAS file is never accepted as a trusted receipt.
        const long quota=12L*1024*1024*1024;long total=0;
        foreach(var f in new DirectoryInfo(folder).EnumerateFiles()){ct.ThrowIfCancellationRequested();if((f.Attributes&FileAttributes.ReparsePoint)!=0)continue;total+=f.Length;if(total>quota-size)throw new IOException("NAS package quota");}
        var tmp=Path.Combine(folder,".f5-upload-"+Guid.NewGuid().ToString("N")+".part");
        try{await using(var f=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None,128*1024,true)){await Copy(local,f,size,(_,_)=>{},ct);await f.FlushAsync(ct);}File.Move(tmp,p,false);return true;}finally{try{File.Delete(tmp);}catch{}}
    },ct);
    internal sealed record GameBackupView(string Game,string AppId,string Build,string RelativePath,string State,int Files,int Directories,long Bytes,DateTimeOffset At,bool Complete);
    internal static string? GameBackupApp(string? game)=>game switch{"pubg"=>"578080","phasmophobia"=>"739630",_=>null};
    static string BackupRelative(string club,string game,string build){
        var app=GameBackupApp(game);
        if(app==null||!GameManifestIdentity.SteamNumber(build))throw new InvalidDataException("Требуется поддерживаемая игра Steam и точная локальная сборка.");
        var slug=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(ClubName(club).ToUpperInvariant())))[..16];
        return "F5-DeviceOps/clubs/"+slug+"/game-backups/steam/"+app+"/"+build;
    }
    static GameBackupView InspectBackupCore(Saved cfg,string game,string build,bool prepare,CancellationToken ct){
        var relative=BackupRelative(cfg.Club,game,build);var app=GameBackupApp(game)!;
        GameBackupView Result(string state,int files=0,int dirs=0,long bytes=0,bool complete=true)=>new(game,app,build,relative,state,files,dirs,bytes,DateTimeOffset.UtcNow,complete);
        var parts=Parts(relative);
        var path=Resolve(cfg,string.Join('/',parts[..3]));
        foreach(var part in parts[3..]){
            ct.ThrowIfCancellationRequested();CheckNotLink(path);var child=Path.Combine(path,part);
            try{CheckNotLink(child);}
            catch(FileNotFoundException){if(!prepare)return Result("missing");Directory.CreateDirectory(child);CheckNotLink(child);}
            catch(DirectoryNotFoundException){if(!prepare)return Result("missing");Directory.CreateDirectory(child);CheckNotLink(child);}
            if((File.GetAttributes(child)&FileAttributes.Directory)==0)throw new InvalidDataException("Ожидается каталог резервной копии.");
            path=child;
        }
        // A bounded metadata walk only: no content reads, hashes, copying, execution or inference of completeness.
        int files=0,dirs=0,visited=0;long bytes=0;bool complete=true;
        var pending=new Stack<(string Path,int Depth)>();pending.Push((path,0));
        while(pending.Count>0&&complete){
            ct.ThrowIfCancellationRequested();var current=pending.Pop();CheckNotLink(current.Path);
            foreach(var entry in new DirectoryInfo(current.Path).EnumerateFileSystemInfos()){
                ct.ThrowIfCancellationRequested();
                if(++visited>4096){complete=false;break;}
                if((entry.Attributes&FileAttributes.ReparsePoint)!=0){complete=false;break;}
                if(entry is DirectoryInfo){
                    dirs++;
                    if(current.Depth>=8){complete=false;break;}
                    pending.Push((entry.FullName,current.Depth+1));
                }else if(entry is FileInfo f){
                    files++;var length=f.Length;if(length<0||long.MaxValue-bytes<length){complete=false;break;}bytes+=length;
                }else{complete=false;break;}
            }
        }
        return Result(!complete?"inspection-incomplete":files==0?"empty":"present-unverified",files,dirs,bytes,complete);
    }
    internal Task<GameBackupView> GameBackup(string club,string game,string build,bool prepare,CancellationToken ct)=>
        prepare?FileWrite(()=>With(club,cfg=>Task.FromResult(InspectBackupCore(cfg,game,build,true,ct)),ct),ct):
            With(club,cfg=>Task.FromResult(InspectBackupCore(cfg,game,build,false,ct)),ct);

    // A read-only inventory of backup bytes, not proof of a Steam build or a trusted publisher.
    internal sealed record BackupHashEntry(string Path,long Bytes,string Sha256);
    internal sealed record BackupHashManifest(string Game,string Build,string RelativePath,DateTimeOffset At,BackupHashEntry[] Files,long Bytes);
    const long MaxBackupHashBytes=256L*1024*1024*1024;
    static BackupHashManifest HashBackupCore(Saved cfg,string game,string build,CancellationToken ct){
        var relative=BackupRelative(cfg.Club,game,build);
        var root=Resolve(cfg,relative);
        var pending=new Stack<(string Path,int Depth)>();pending.Push((root,0));
        var entries=new List<BackupHashEntry>();
        var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var buffer=new byte[128*1024];
        int visited=0;long total=0;
        while(pending.Count>0){
            ct.ThrowIfCancellationRequested();
            var current=pending.Pop();CheckNotLink(current.Path);
            foreach(var entry in new DirectoryInfo(current.Path).EnumerateFileSystemInfos()){
                ct.ThrowIfCancellationRequested();
                if(++visited>4096||(entry.Attributes&FileAttributes.ReparsePoint)!=0)
                    throw new InvalidDataException("Опись превышает лимит или содержит ссылку.");
                var name=Path.GetRelativePath(root,entry.FullName).Replace(Path.DirectorySeparatorChar,'/');
                if(!paths.Add(name))throw new InvalidDataException("Неоднозначный путь в описи.");
                if(entry is DirectoryInfo){
                    if(current.Depth>=8)throw new InvalidDataException("Опись превышает глубину.");
                    pending.Push((entry.FullName,current.Depth+1));continue;
                }
                if(entry is not FileInfo f)throw new InvalidDataException("Неизвестный тип объекта.");
                CheckNotLink(f.FullName);f.Refresh();
                var expected=f.Length;var modified=f.LastWriteTimeUtc;
                if(expected<0||expected>MaxBackupHashBytes-total)throw new InvalidDataException("Превышен лимит объёма описи.");
                using var stream=new FileStream(f.FullName,FileMode.Open,FileAccess.Read,FileShare.Read,buffer.Length);
                using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                long readTotal=0;
                while(true){
                    ct.ThrowIfCancellationRequested();
                    int n=stream.Read(buffer,0,buffer.Length);
                    if(n==0)break;
                    if(n>expected-readTotal)throw new InvalidDataException("Файл изменился при чтении.");
                    hash.AppendData(buffer,0,n);readTotal+=n;
                }
                f.Refresh();CheckNotLink(f.FullName);
                if(readTotal!=expected||f.Length!=expected||f.LastWriteTimeUtc!=modified)
                    throw new InvalidDataException("Файл изменился при чтении.");
                entries.Add(new(name,expected,Convert.ToHexString(hash.GetHashAndReset())));
                total+=expected;
            }
        }
        ct.ThrowIfCancellationRequested();
        if(entries.Count==0)throw new InvalidDataException("Нельзя подтвердить пустую копию.");
        return new(game,build,relative,DateTimeOffset.UtcNow,entries.OrderBy(x=>x.Path,StringComparer.Ordinal).ToArray(),total);
    }
    internal Task<BackupHashManifest> HashGameBackup(string club,string game,string build,CancellationToken ct)=>
        FileWrite(()=>With(club,cfg=>Task.FromResult(HashBackupCore(cfg,game,build,ct)),ct),ct);
    // Compare against a separately retained trusted manifest; never treat a newly computed hash as verification.
    internal static bool BackupManifestMatches(BackupHashManifest expected,BackupHashManifest observed)=>
        expected.Game==observed.Game&&expected.Build==observed.Build&&expected.RelativePath==observed.RelativePath&&
        expected.Files.Length>0&&expected.Bytes==observed.Bytes&&expected.Files.SequenceEqual(observed.Files);


    internal sealed record BackupIntegrityCheck(DateTimeOffset At,string State,int Files,long Bytes);
    internal sealed record BackupIntegrityStatus(string State,DateTimeOffset? BaselineAt,int? Files,long? Bytes,BackupIntegrityCheck[] History);
    sealed record BackupIntegrityRecord(string Revision,BackupHashManifest Baseline,BackupIntegrityCheck[] History);
    string IntegrityPath(string club,string game,string build){
        var key=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(BackupRelative(club,game,build))));
        return Path.Combine(dataDir,"game-backup-integrity",key+".json");
    }
    const int MaxIntegrityRecordBytes=16*1024*1024;
    static BackupIntegrityRecord? LoadIntegrity(string path){
        if(!File.Exists(path))return null;
        CheckNotLink(path);
        using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
        if(stream.Length<=0||stream.Length>MaxIntegrityRecordBytes)throw new InvalidDataException("Опись повреждена или превышает лимит.");
        try{
            var value=JsonSerializer.Deserialize<BackupIntegrityRecord>(stream);
            if(value?.Baseline?.Files is not {Length:>0 and <=4096}||value.History==null||value.History.Length>20||
                string.IsNullOrEmpty(value.Revision))throw new InvalidDataException("Опись повреждена.");
            return value;
        }catch(JsonException){throw new InvalidDataException("Опись повреждена.");}
    }
    static void SaveIntegrity(string path,BackupIntegrityRecord value,bool replace,CancellationToken ct){
        var bytes=JsonSerializer.SerializeToUtf8Bytes(value);
        if(bytes.Length>MaxIntegrityRecordBytes)throw new InvalidDataException("Опись превышает лимит.");
        var parent=Path.GetDirectoryName(path)!;Directory.CreateDirectory(parent);CheckNotLink(parent);
        var temp=Path.Combine(parent,Guid.NewGuid().ToString("N")+".tmp");
        try{
            using(var f=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){f.Write(bytes);f.Flush(true);}
            ct.ThrowIfCancellationRequested();
            File.Move(temp,path,replace);
        }finally{if(File.Exists(temp))File.Delete(temp);}
    }
    static BackupIntegrityStatus IntegrityStatus(BackupIntegrityRecord? value,string revision){
        if(value==null)return new("no-baseline",null,null,null,[]);
        var state=value.Revision!=revision?"configuration-changed":value.History.LastOrDefault()?.State??"baseline-recorded";
        return new(state,value.Baseline.At,value.Baseline.Files.Length,value.Baseline.Bytes,value.History);
    }
    internal async Task<BackupIntegrityStatus> GameBackupIntegrity(string club,string game,string build,string action,CancellationToken ct){
        if(!await configWrites.WaitAsync(0,ct))throw new InvalidDataException("Конфигурация NAS занята.");
        try{
            var revision=Revision(club)??throw new InvalidDataException("NAS не настроен.");
            var path=IntegrityPath(club,game,build);
            var saved=LoadIntegrity(path);
            if(action=="status")return IntegrityStatus(saved,revision);
            if(action!="capture"&&action!="verify")throw new InvalidDataException("Неизвестная операция.");
            if(action=="capture"&&saved!=null)throw new InvalidDataException("Эталон уже существует; замена запрещена.");
            if(action=="verify"&&(saved==null||saved.Revision!=revision))throw new InvalidDataException("Нет эталона для текущей конфигурации NAS.");
            var observed=await HashGameBackup(club,game,build,ct);
            ct.ThrowIfCancellationRequested();
            if(action=="capture"){
                saved=new(revision,observed,[]);
                SaveIntegrity(path,saved,false,ct);
            }else{
                var check=new BackupIntegrityCheck(observed.At,BackupManifestMatches(saved!.Baseline,observed)?"matches-baseline":"mismatch",observed.Files.Length,observed.Bytes);
                saved=saved with{History=saved.History.Append(check).TakeLast(20).ToArray()};
                SaveIntegrity(path,saved,true,ct);
            }
            return IntegrityStatus(saved,revision);
        }finally{configWrites.Release();}
    }

    internal static void GameBackupSelfTest(){
        var root=Path.Combine(Path.GetTempPath(),"f5-game-backup-"+Guid.NewGuid().ToString("N"));
        try{
            var cfg=new Saved("LAB",root,"","",DateTimeOffset.UtcNow);
            var relative=BackupRelative("LAB","phasmophobia","123");var parts=relative.Split('/');
            Directory.CreateDirectory(Path.Combine(root,Path.Combine(parts[..3])));
            if(InspectBackupCore(cfg,"phasmophobia","123",false,default).State!="missing"||Directory.Exists(Path.Combine(root,Path.Combine(parts))))throw new Exception("Backup inspection mutated storage");
            var prepared=InspectBackupCore(cfg,"phasmophobia","123",true,default);
            if(prepared.State!="empty"||prepared.RelativePath!=relative)throw new Exception("Backup directory preparation");
            var path=Path.Combine(root,Path.Combine(parts));Directory.CreateDirectory(Path.Combine(path,"part"));File.WriteAllBytes(Path.Combine(path,"part","fixture.bin"),[1,2,3]);
            var observed=InspectBackupCore(cfg,"phasmophobia","123",false,default);
            if(observed.State!="present-unverified"||observed.Files!=1||observed.Bytes!=3||observed.Directories!=1||!observed.Complete||
                InspectBackupCore(cfg,"phasmophobia","124",false,default).State!="missing"||BackupRelative("OTHER","phasmophobia","123")==relative)throw new Exception("Backup metadata scope");
            foreach(var (game,build) in new[]{("fortnite","123"),("phasmophobia","../outside"),("phasmophobia","0"),("phasmophobia","1:2")}){
                try{BackupRelative("LAB",game,build);throw new Exception("Invalid backup path accepted");}catch(InvalidDataException){}
            }

            var baseline=HashBackupCore(cfg,"phasmophobia","123",default);
            if(baseline.Files.Length!=1||baseline.Bytes!=3||baseline.Files[0].Path!="part/fixture.bin"||
                baseline.Files[0].Sha256!=Convert.ToHexString(SHA256.HashData(new byte[]{1,2,3}))||
                !BackupManifestMatches(baseline,HashBackupCore(cfg,"phasmophobia","123",default)))
                throw new Exception("Backup SHA256 inventory");

            var recordPath=Path.Combine(root,"integrity","baseline.json");
            var record=new BackupIntegrityRecord("r1",baseline,[]);
            SaveIntegrity(recordPath,record,false,default);
            var loaded=LoadIntegrity(recordPath)??throw new Exception("Missing stored baseline");
            if(!BackupManifestMatches(loaded.Baseline,baseline)||IntegrityStatus(loaded,"r1").State!="baseline-recorded"||
                IntegrityStatus(loaded,"r2").State!="configuration-changed")throw new Exception("Baseline persistence or revision");
            try{SaveIntegrity(recordPath,record,false,default);throw new Exception("Baseline replaced");}catch(IOException){}
            var history=new BackupIntegrityCheck(DateTimeOffset.UtcNow,"mismatch",1,3);
            SaveIntegrity(recordPath,loaded with{History=[history]},true,default);
            var updated=LoadIntegrity(recordPath)!;
            if(IntegrityStatus(updated,"r1").State!="mismatch"||!BackupManifestMatches(updated.Baseline,baseline))throw new Exception("History changed baseline");
            var fixture=Path.Combine(path,"part","fixture.bin");
            File.WriteAllBytes(fixture,[1,2,4]);
            if(BackupManifestMatches(baseline,HashBackupCore(cfg,"phasmophobia","123",default)))throw new Exception("Changed backup matched");
            File.WriteAllBytes(fixture,[1,2,3]);
            var extra=Path.Combine(path,"extra.bin");File.WriteAllBytes(extra,[5]);
            if(BackupManifestMatches(baseline,HashBackupCore(cfg,"phasmophobia","123",default)))throw new Exception("Extra file matched");
            File.Delete(extra);
            using(var canceled=new CancellationTokenSource()){
                canceled.Cancel();
                try{HashBackupCore(cfg,"phasmophobia","123",canceled.Token);throw new Exception("Cancellation ignored");}catch(OperationCanceledException){}
            }
            var deep=path;for(int i=0;i<9;i++){deep=Path.Combine(deep,"d");Directory.CreateDirectory(deep);}
            var partial=InspectBackupCore(cfg,"phasmophobia","123",false,default);
            if(partial.Complete||partial.State!="inspection-incomplete")throw new Exception("Unbounded backup walk");
            var collision=Path.Combine(root,Path.Combine(BackupRelative("LAB","phasmophobia","124").Split('/')));
            File.WriteAllText(collision,"preserve");
            try{InspectBackupCore(cfg,"phasmophobia","124",true,default);throw new Exception("Backup overwrote file");}catch(InvalidDataException){}
            if(File.ReadAllText(collision)!="preserve")throw new Exception("Backup collision changed data");
            Console.WriteLine("PASS: game backup scope, read-only inspection, explicit directory preparation and bounded metadata");
        }finally{if(Directory.Exists(root))Directory.Delete(root,true);}
    }
    // Dedicated immutable model directory; existing SMB configurations acquire it on first explicit verification.
    string ModelFolder(Saved cfg,bool create){
        var slug=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(cfg.Club.ToUpperInvariant())))[..16];
        var parent=Resolve(cfg,"F5-DeviceOps/clubs/"+slug);var folder=Path.Combine(parent,"models");
        if(create&&!Directory.Exists(folder))Directory.CreateDirectory(folder);
        CheckNotLink(folder);return folder;
    }
    internal Task<ModelCacheReport> VerifyModels(string club,CancellationToken ct)=>With(club,async cfg=>{
        var folder=ModelFolder(cfg,true);var result=new List<ModelCacheFile>();
        foreach(var part in ModelCacheCatalog.Parts){
            ct.ThrowIfCancellationRequested();var p=Path.Combine(folder,part.Name);
            if(!File.Exists(p)){result.Add(new(part.Name,part.Sha256,null,"missing"));continue;}
            CheckNotLink(p);await using var f=new FileStream(p,FileMode.Open,FileAccess.Read,FileShare.Read,128*1024,true);
            var valid=await ModelCacheCatalog.Verify(f,part,ct);result.Add(new(part.Name,part.Sha256,f.Length,valid?"verified":"invalid"));
        }
        return new ModelCacheReport(club,DateTimeOffset.UtcNow,result.ToArray());
    },ct);
    internal Task<ModelCacheReport> FillModels(string club,Action<string,int?> progress,CancellationToken ct)=>With(club,async cfg=>{
        var folder=ModelFolder(cfg,true);
        // Validate existing files before spending network bandwidth; never replace administrator files.
        foreach(var part in ModelCacheCatalog.Parts){var p=Path.Combine(folder,part.Name);if(!File.Exists(p))continue;CheckNotLink(p);await using var f=new FileStream(p,FileMode.Open,FileAccess.Read,FileShare.Read,128*1024,true);if(!await ModelCacheCatalog.Verify(f,part,ct))throw new InvalidDataException("Existing model part failed integrity; administrator review required");}
        progress("Проверка лицензии модели",1);
        var license=await ModelCacheSource.License(ct);var licensePath=Path.Combine(folder,"LICENSE");
        if(File.Exists(licensePath)){CheckNotLink(licensePath);await using var old=new FileStream(licensePath,FileMode.Open,FileAccess.Read,FileShare.Read,4096,true);if(old.Length!=license.Length)throw new InvalidDataException("Existing model license differs");var bytes=new byte[license.Length];await old.ReadExactlyAsync(bytes,ct);if(!bytes.AsSpan().SequenceEqual(license))throw new InvalidDataException("Existing model license differs");}
        else{var temp=Path.Combine(folder,".f5-upload-"+Guid.NewGuid().ToString("N")+".part");try{await using(var f=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None,4096,true)){await f.WriteAsync(license,ct);await f.FlushAsync(ct);}ct.ThrowIfCancellationRequested();File.Move(temp,licensePath,false);}finally{try{File.Delete(temp);}catch{}}}
        for(int i=0;i<ModelCacheCatalog.Parts.Length;i++){
            ct.ThrowIfCancellationRequested();var part=ModelCacheCatalog.Parts[i];var target=Path.Combine(folder,part.Name);if(File.Exists(target))continue;
            var temp=Path.Combine(folder,".f5-upload-model-"+part.Sha256+".part");int index=i;
            CheckNotLink(folder);if(File.Exists(temp))CheckNotLink(temp);
            bool invalid=false;
            try{await using(var f=new FileStream(temp,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None,128*1024,true)){
                if(f.Length>ModelCacheCatalog.MaxPart)f.SetLength(0);
                if(!await ModelCacheCatalog.Verify(f,part,ct)){
                    await ModelCacheSource.Download(part,f,(done,total)=>progress("Загрузка части "+(index+1)+"/2 · "+done/1048576+" МиБ",5+index*45+(int)(done*40/total)),ct);
                    await f.FlushAsync(ct);if(!await ModelCacheCatalog.Verify(f,part,ct)){invalid=true;throw new InvalidDataException("GGUF hash mismatch");}
                }
            }ct.ThrowIfCancellationRequested();CheckNotLink(folder);File.Move(temp,target,false);}
            finally{if(invalid)try{File.Delete(temp);}catch{}}
        }
        var result=new List<ModelCacheFile>();foreach(var part in ModelCacheCatalog.Parts){var path=Path.Combine(folder,part.Name);CheckNotLink(path);await using var f=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,128*1024,true);var valid=await ModelCacheCatalog.Verify(f,part,ct);result.Add(new(part.Name,part.Sha256,f.Length,valid?"verified":"invalid"));}
        return new ModelCacheReport(club,DateTimeOffset.UtcNow,result.ToArray());
    },ct);
    internal Task<bool> SendModel(string club,int index,HttpContext ctx,Func<bool> authorized,CancellationToken ct)=>With(club,async cfg=>{
        if(index==AiModelFiles.LicenseIndex){
            var path=Path.Combine(ModelFolder(cfg,false),"LICENSE");if(!File.Exists(path))return false;CheckNotLink(path);
            await using var license=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,4096,true);
            if(license.Length<=0||license.Length>AiModelFiles.MaxLicense||ctx.Request.Headers.ContainsKey("Range"))return false;
            var bytes=new byte[(int)license.Length];await license.ReadExactlyAsync(bytes,ct);if(!AiModelFiles.LicenseValid(bytes)||!authorized())return false;
            ctx.Response.ContentType="application/octet-stream";ctx.Response.ContentLength=bytes.Length;ctx.Response.Headers["X-F5-SHA256"]=Convert.ToHexString(SHA256.HashData(bytes));await ctx.Response.Body.WriteAsync(bytes,ct);return true;
        }
        var part=ModelCacheCatalog.Parts[index];var p=Path.Combine(ModelFolder(cfg,false),part.Name);
        if(!File.Exists(p))return false;
        CheckNotLink(p);await using var f=new FileStream(p,FileMode.Open,FileAccess.Read,FileShare.Read,128*1024,true);
        if(!await ModelCacheCatalog.Verify(f,part,ct)||!authorized())return false;
        long offset=0;
        if(ctx.Request.Headers.TryGetValue("Range",out var ranges)){
            if(ranges.Count!=1||!AiModelFiles.TryOffset(ranges.ToString(),f.Length,out offset)){ctx.Response.StatusCode=416;ctx.Response.Headers["Content-Range"]="bytes */"+f.Length;return true;}
            ctx.Response.StatusCode=206;ctx.Response.Headers["Content-Range"]=$"bytes {offset}-{f.Length-1}/{f.Length}";
        }
        f.Position=offset;ctx.Response.ContentType="application/octet-stream";ctx.Response.ContentLength=f.Length-offset;ctx.Response.Headers["X-F5-SHA256"]=part.Sha256;ctx.Response.Headers["Accept-Ranges"]="bytes";
        var buffer=new byte[128*1024];long left=f.Length-offset;var nextCheck=DateTimeOffset.UtcNow;
        while(left>0){ct.ThrowIfCancellationRequested();if(DateTimeOffset.UtcNow>=nextCheck){if(!authorized())throw new OperationCanceledException("Authorization revoked");nextCheck=DateTimeOffset.UtcNow.AddSeconds(5);}
            var n=await f.ReadAsync(buffer.AsMemory(0,(int)Math.Min(left,buffer.Length)),ct);if(n==0)throw new IOException("Incomplete GGUF");await ctx.Response.Body.WriteAsync(buffer.AsMemory(0,n),ct);left-=n;}
        return true;
    },ct);
    public async Task Forget(string club,CancellationToken ct){await configWrites.WaitAsync(ct);try{lock(gate){File.Delete(ConfigPath(club));}}finally{configWrites.Release();}}
    public Task<Folder> Browse(string club,string? relative,CancellationToken ct)=>With(club,cfg=>{var p=Resolve(cfg,relative);var rows=new List<Entry>();bool truncated=false;foreach(var entry in new DirectoryInfo(p).EnumerateFileSystemInfos()){ct.ThrowIfCancellationRequested();if((entry.Attributes&FileAttributes.ReparsePoint)!=0||entry.Name.Equals(TrashName,StringComparison.OrdinalIgnoreCase)||entry.Name.StartsWith(".f5-upload-",StringComparison.OrdinalIgnoreCase))continue;if(rows.Count==MaxEntries){truncated=true;break;}rows.Add(new(entry.Name,entry is DirectoryInfo,entry is FileInfo f?f.Length:null,entry.LastWriteTimeUtc));}return Task.FromResult(new Folder(relative??"",rows.OrderByDescending(x=>x.Directory).ThenBy(x=>x.Name,StringComparer.OrdinalIgnoreCase).ToArray(),truncated));},ct);
    public Task<bool> Mkdir(string club,CreateFolder req,CancellationToken ct)=>With(club,cfg=>{var p=Path.Combine(Resolve(cfg,req.Path),Segment(req.Name));if(File.Exists(p)||Directory.Exists(p))throw new InvalidDataException("Объект с таким именем уже существует.");Directory.CreateDirectory(p);return Task.FromResult(true);},ct);
    public Task<bool> Upload(string club,string? relative,string name,HttpRequest request,CancellationToken ct,Action<string,int?> progress)=>With(club,async cfg=>{if(request.ContentLength is not long length||length<0||length>MaxUpload)throw new InvalidDataException("Нужен известный размер файла, не более 2 ГиБ.");var folder=Resolve(cfg,relative);var target=Path.Combine(folder,Segment(name));if(File.Exists(target)||Directory.Exists(target))throw new InvalidDataException("Файл уже существует. Перезапись запрещена.");var temp=Path.Combine(folder,".f5-upload-"+Guid.NewGuid().ToString("N")+".part");try{await using(var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None,128*1024,true)){await Copy(request.Body,file,length,progress,ct);if(file.Length!=length)throw new InvalidDataException("Неполная загрузка.");await file.FlushAsync(ct);}File.Move(temp,target,false);return true;}finally{try{File.Delete(temp);}catch{}}},ct);
    public Task<bool> Download(string club,string relative,HttpContext ctx,Action<string,int?> progress)=>With(club,async cfg=>{var p=Resolve(cfg,relative);await using var f=new FileStream(p,FileMode.Open,FileAccess.Read,FileShare.Read,128*1024,true);if(f.Length>MaxBrowserDownload)throw new InvalidDataException("Лимит скачивания через браузер: 512 МиБ. Для больших файлов используйте SMB-клиент.");ctx.Response.ContentType="application/octet-stream";ctx.Response.ContentLength=f.Length;ctx.Response.Headers.ContentDisposition="attachment; filename*=UTF-8''"+Uri.EscapeDataString(Path.GetFileName(p));await Copy(f,ctx.Response.Body,f.Length,progress,ctx.RequestAborted);return true;},ctx.RequestAborted);
    static async Task Copy(Stream src,Stream dst,long total,Action<string,int?> progress,CancellationToken ct){var buffer=new byte[128*1024];long n=0;int last=-1;while(true){var read=await src.ReadAsync(buffer.AsMemory(),ct);if(read==0)break;n+=read;if(n>total)throw new IOException("Size mismatch");await dst.WriteAsync(buffer.AsMemory(0,read),ct);var pct=total==0?100:(int)(n*100/total);if(pct!=last){last=pct;progress($"Передано {n/1048576} / {total/1048576} МиБ",Math.Min(99,pct));}}if(n!=total)throw new IOException("Incomplete transfer");}
    public static void Map(RouteGroupBuilder admin,ClubStorage storage,OperationTracker tracker,Store store,LanDiscovery discovery){
        async Task<IResult> Track(HttpContext ctx,string kind,Func<Action<string,int?>,Task<IResult>> run){var id=ctx.Request.Headers["X-F5-Operation"].ToString();if(string.IsNullOrEmpty(id))id=Guid.NewGuid().ToString("N");if(!tracker.Start(id,kind))return Results.Conflict(new {error="Операция уже существует или лимит операций исчерпан."});bool ok=false;try{var r=await run((stage,pct)=>tracker.Update(id,stage,pct));ok=true;return r;}finally{tracker.End(id,ok);}}
        // Never log exception messages or request bodies: SMB errors can include sensitive identifiers.
        async Task<IResult> Safe(Func<Task<IResult>> run){try{return await run();}catch(NasRecoveryPending e){return Results.Json(new {error=e.Message},statusCode:503);}catch(InvalidDataException e){return Results.BadRequest(new {error=e.Message});}catch(UnauthorizedAccessException){return Results.Json(new {error="SMB: доступ запрещён. Проверьте права и учётные данные."},statusCode:403);}catch(Exception e){var code=SmbCode(e);var message=SmbFailure(code);return Results.Json(new {error=message??"SMB недоступен или операция не завершилась. Проверьте NAS, права, сеть и настройки.",win32Code=code==0?(int?)null:code},statusCode:code is 5 or 65 or 86 or 1326 or 1909?403:502);}}
        admin.MapGet("/storage",()=>Results.Ok(storage.List()));
        admin.MapGet("/storage/defaults",()=>Safe(()=>Task.FromResult<IResult>(Results.Ok(DefaultProfile()))));
        // Discovery hints never receive credentials or change the saved UNC.
        admin.MapGet("/storage/discovery",(string root,HttpContext ctx)=>Safe(async ()=>{
            var unc=Root(root);var parts=unc.Split('\\');var host=parts[2];
            var ip=await NasLocalDns.Resolve(host,ctx.RequestAborted);
            if(ip!=null)return Results.Ok(new {address=ip,candidates=Array.Empty<string>()});
            if(!LanIdentity.ValidName(host))return Results.Ok(new {address=(string?)null,candidates=Array.Empty<string>()});
            var candidates=discovery.NasCandidates(host).Where(NasLocalDns.IsLocal).ToArray();
            if(candidates.Length==0)candidates=await NasLocalDns.FindCandidates(host,ctx.RequestAborted);
            return Results.Ok(new {address=(string?)null,candidates});
        }));
        admin.MapPost("/storage/default",(Func<HttpContext,Task<IResult>>)((HttpContext ctx)=>Safe(()=>Track(ctx,"storage-init",async progress=>{
            await storage.SaveDefault(store.RequireClub(),ctx.RequestAborted,progress);return Results.NoContent();
        }))));
        admin.MapPost("/storage",(Config req,HttpContext ctx)=>Safe(()=>Track(ctx,"storage-init",async progress=>{await storage.Save(req with{Club=store.RequireClub(req.Club)},ctx.RequestAborted,progress);return Results.NoContent();})));
        admin.MapDelete("/storage",(string club,HttpContext ctx)=>Safe(async()=>{await storage.Forget(store.RequireClub(club),ctx.RequestAborted);return Results.NoContent();}));
        admin.MapGet("/storage/files",(string club,string? path,HttpContext ctx)=>Safe(()=>Track(ctx,"storage-browse",async progress=>{progress("Чтение каталога",null);return Results.Ok(await storage.Browse(store.RequireClub(club),path,ctx.RequestAborted));})));
        admin.MapGet("/storage/preview",(string club,string path,HttpContext ctx)=>Safe(async()=>Results.Ok(await storage.Preview(store.RequireClub(club),path,ctx.RequestAborted))));
        admin.MapGet("/storage/trash",(string club,HttpContext ctx)=>Safe(async()=>Results.Ok(await storage.Trash(store.RequireClub(club),ctx.RequestAborted))));
        admin.MapPost("/storage/trash-action",(string club,TrashAction req,HttpContext ctx)=>!AdminSessions.SameOrigin(ctx)?Task.FromResult(Results.Unauthorized()):Safe(()=>Track(ctx,"storage-trash-action",async progress=>{progress("Изменение корзины",null);await storage.ChangeTrash(store.RequireClub(club),req,ctx.RequestAborted);return Results.NoContent();})));
        admin.MapPost("/storage/file-action",(string club,FileAction req,HttpContext ctx)=>!AdminSessions.SameOrigin(ctx)?Task.FromResult(Results.Unauthorized()):Safe(()=>Track(ctx,"storage-file-action",async progress=>{await storage.Modify(store.RequireClub(club),req,ctx.RequestAborted,progress);return Results.NoContent();})));
        admin.MapPost("/storage/folder",(string club,CreateFolder req,HttpContext ctx)=>Safe(()=>Track(ctx,"storage-mkdir",async progress=>{progress("Создание каталога",null);await storage.Mkdir(store.RequireClub(club),req,ctx.RequestAborted);return Results.NoContent();})));
        admin.MapPost("/storage/upload",(string club,string? path,string name,HttpContext ctx)=>Safe(()=>Track(ctx,"storage-upload",async progress=>{var limit=ctx.Features.Get<IHttpMaxRequestBodySizeFeature>();if(limit is {IsReadOnly:false})limit.MaxRequestBodySize=MaxUpload;await storage.Upload(store.RequireClub(club),path,name,ctx.Request,ctx.RequestAborted,progress);return Results.NoContent();})));
        admin.MapGet("/storage/download",async (string club,string path,HttpContext ctx)=>{try{var id=ctx.Request.Headers["X-F5-Operation"].ToString();if(string.IsNullOrEmpty(id))id=Guid.NewGuid().ToString("N");if(!tracker.Start(id,"storage-download")){ctx.Response.StatusCode=409;return;}bool ok=false;try{await storage.Download(store.RequireClub(club),path,ctx,(stage,pct)=>tracker.Update(id,stage,pct));ok=true;}finally{tracker.End(id,ok);}}catch(Exception){if(ctx.Response.HasStarted){ctx.Abort();return;}ctx.Response.Clear();ctx.Response.StatusCode=502;await ctx.Response.WriteAsJsonAsync(new {error="Не удалось скачать файл (лимит 512 МиБ, права или сеть)."});}});
    }
}
