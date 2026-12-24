using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Runtime.InteropServices;
using System.Reflection.PortableExecutable;

namespace F5.Shared;

/// <summary>Общий профиль SDK для Updater, Service и Agent. Установка только проверенной x64 DLL, без запуска ПО из архива.</summary>
public static class RgbSdkProvisioning {
    /// <summary>Идентификатор команды обновления SDK подсветки.</summary>
    public const string Command=CommandId.UpdateRgbSdk;
    /// <summary>Проверяет, поддерживает ли указанная версия станции подготовку SDK.</summary>
    public static bool Supported(string? version)=>ReleaseVersion.StableV1(version)&&Version.TryParse(version,out var v)&&v>=new Version(1,1,16);
    sealed record Package(string Key,string Version,string Name,string Url,string Entry,string ArchiveHash,string DllHash,string Host);
    static readonly Package[] Packages=[
        new("ghub","9.00","LogitechLedEnginesWrapper.dll","https://www.logitechg.com/sdk/LED_SDK_9.00.zip","LED/Lib/LogitechLedEnginesWrapper/x64/LogitechLedEnginesWrapper.dll","72bff162eea84915699d4e902153b60bd85755c68f8a2a845c6ae6e81c98204d","46a0773e5ae6ef5b24557f3051e18a62527c7b2c133360dfb21522cbfe9cbdd1","logitechg.com"),
    ];
    static readonly SemaphoreSlim Gate=new(1,1);
    static readonly HttpClient Http=new(new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false}){Timeout=TimeSpan.FromSeconds(45)};
    static RgbSdkProvisioning(){
        // Logitech rejects anonymous HttpClient requests (HTTP 403).
        Http.DefaultRequestHeaders.UserAgent.ParseAdd("F5-DeviceOps/"+ReleaseVersion.Current);
    }
    static string ProgramFiles=>Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
    static string MachineRoot=>Path.Combine(ProgramFiles,"F5-DeviceOps","sdk");
    static string UserRoot=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"F5-DeviceOps","sdk-cache");
    static bool Elevated(){
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException();
        using var identity=WindowsIdentity.GetCurrent();
        return identity.IsSystem||new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }
    static Package Spec(string name)=>Packages.Single(p=>p.Name==name);
    static bool Match(Stream stream,string hash)=>Convert.ToHexString(SHA256.HashData(stream)).Equals(hash,StringComparison.OrdinalIgnoreCase);
    static bool SafeUri(Uri uri,string host)=>uri.Scheme=="https"&&uri.IsDefaultPort&&uri.UserInfo.Length==0&&(uri.IdnHost==host||uri.IdnHost.EndsWith("."+host,StringComparison.OrdinalIgnoreCase));
    static string MachineFile(Package p)=>Path.Combine(MachineRoot,p.Name);
    static string UserFile(Package p)=>Path.Combine(UserRoot,p.DllHash,p.Name);
    // The old Agent also recognises this location. Only files claimed BEFORE publication
    // are managed. Existing loose DLLs and the explicit import directory remain untouched.
    static string Marker(string path)=>path+".f5-managed";
    static void CheckPath(string path){
        for(string? current=path;!string.IsNullOrEmpty(current);current=Path.GetDirectoryName(current)){
            try{
                if((File.GetAttributes(current)&FileAttributes.ReparsePoint)!=0)throw new IOException("Ссылка в пути SDK не разрешена.");
            }catch(FileNotFoundException){}catch(DirectoryNotFoundException){}
        }
    }
    static bool Unmanaged(string path){
        CheckPath(path);CheckPath(Marker(path));
        return File.Exists(path)&&!File.Exists(Marker(path));
    }
    /// <summary>Ищет локально установленную библиотеку, которой отдан приоритет перед автоматической загрузкой.</summary>
    public static string? ManualPath(string name){
        var p=Spec(name);
        if(string.IsNullOrEmpty(ProgramFiles))throw new IOException("Каталог Program Files недоступен.");
        var imported=Path.Combine(ProgramFiles,"F5-DeviceOps-RgbSdk",p.Name);
        CheckPath(imported);
        if(File.Exists(imported))return imported;
        if(Unmanaged(MachineFile(p)))return MachineFile(p);
        var app=Path.GetFullPath(AppContext.BaseDirectory);
        if(!app.StartsWith(ProgramFiles+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))return null;
        foreach(var dll in new[]{p.Name}){
            var path=Path.Combine(app,"x64",dll);
            CheckPath(path);
            if(File.Exists(path))return path;
        }
        return null;
    }
    static FileStream OpenVerified(Package p,string path){
        CheckPath(path);
        var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        try{if(stream.Length>64*1024*1024||!Match(stream,p.DllHash))throw new IOException("Контрольная сумма SDK не совпала.");return stream;}catch{stream.Dispose();throw;}
    }
    static bool Verified(Package p,string path){
        if(!File.Exists(path))return false;
        try{using var f=OpenVerified(p,path);return true;}catch(IOException){return false;}
    }
    static string? VerifiedPath(Package p,bool machineOnly){
        if(Verified(p,MachineFile(p)))return MachineFile(p);
        return !machineOnly&&Verified(p,UserFile(p))?UserFile(p):null;
    }
    static string Inspect(Package p){
        try{
            var path=ManualPath(p.Name);
            if(path!=null){
                using var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
                if(input.Length is <512 or >64*1024*1024)return "unavailable";
                using(var pe=new PEReader(input,PEStreamOptions.LeaveOpen)){
                    if(pe.PEHeaders.CoffHeader.Machine!=Machine.Amd64||(pe.PEHeaders.CoffHeader.Characteristics&Characteristics.Dll)==0)return "unavailable";
                }
                input.Position=0;
                return Match(input,p.DllHash)?"installed":"manual";
            }
            var machineOnly=Elevated();
            var active=VerifiedPath(p,machineOnly);
            if(active!=null)return active==MachineFile(p)?"installed":"cached";
            return File.Exists(MachineFile(p))||!machineOnly&&File.Exists(UserFile(p))?"damaged":"missing";
        }catch(Exception e) when(e is IOException or BadImageFormatException or UnauthorizedAccessException or System.Security.SecurityException){return "unavailable";}
    }
    /// <summary>Собирает состояние каждого пакета и сообщает об отсутствующих зависимостях штатных библиотек.</summary>
    public static RgbSdkReport[] Report()=>Packages.Select(p=>{
        var state=Inspect(p);
        // A custom DLL may use a different runtime. Never suggest the pinned prerequisite for it.
        return new RgbSdkReport(p.Key,p.Version,state,state is not ("manual" or "unavailable")&&RuntimeMissing(p.Key));
    }).ToArray();
    // The pinned Logitech wrapper imports the x64 Visual C++ 2013 runtime.
    // Report the missing prerequisite without loading native code in Service/Updater.
    /// <summary>Проверяет наличие требуемой библиотеке Logitech среды Visual C++ 2013 x64 в Windows.</summary>
    public static bool RuntimeMissing(string key)=>key=="ghub"&&OperatingSystem.IsWindows()&&
        !File.Exists(Path.Combine(Environment.SystemDirectory,"MSVCR120.dll"));
    /// <summary>Возвращает подсказку по установке отсутствующей среды выполнения либо пустую строку.</summary>
    public static string RuntimeHint(string key)=>RuntimeMissing(key)
        ?" В System32 нет MSVCR120.dll. Выберите «Подсветка → Загрузить SDK» в панели для установки Visual C++ 2013 x64.":string.Empty;
    /// <summary>Формирует для оператора сводку проверки библиотек Logitech LED и Mystic Light.</summary>
    public static string Summary()=>string.Join(" · ",Report().Select(r=>
        (r.Key=="ghub"?"Logitech LED":"Mystic Light")+" "+(r.State switch{
            "installed"=>r.Version+" в Program Files, SHA-256 совпадает"+RuntimeHint(r.Key),
            "manual"=>"локальная DLL отличается от профиля "+r.Version,
            "cached"=>r.Version+" в кэше, SHA-256 совпадает"+RuntimeHint(r.Key),
            "missing"=>r.Version+" ожидает загрузки",
            "damaged"=>"нужна повторная загрузка",
            _=>"DLL недоступна или несовместима, проверьте локальный импорт"
        })));
    /// <summary>Проверяет разрешение и обновляет выбранный SDK с сохранением приоритета ручной установки.</summary>
    public static async Task<string> Refresh(string key,Func<bool> permitted,CancellationToken ct){
        var p=Packages.Single(x=>x.Key==key);
        if(!permitted())throw new OperationCanceledException();
        if(ManualPath(p.Name)!=null)return Inspect(p) switch{
            "installed"=>"Локальная библиотека соответствует профилю "+p.Version+"."+RuntimeHint(p.Key),
            "manual"=>"Локальная DLL имеет приоритет. Автоматическая замена отключена.",
            _=>throw new IOException("Локальная DLL недоступна или несовместима. Проверьте разрядность и права чтения.")
        };
        await Ensure(p.Name,permitted,true,ct);
        return "Архив и x64 DLL сверены с профилем "+p.Version+". Цвет не изменялся."+RuntimeHint(p.Key);
    }
    /// <summary>Загружает проверенную библиотеку по полному пути, удерживая файл открытым на время загрузки.</summary>
    public static IntPtr Load(string name){
        var p=Spec(name);
        var path=VerifiedPath(p,Elevated())??throw new IOException("Загрузите проверенную библиотеку подсветки: "+p.Name);
        using var locked=OpenVerified(p,path);
        // Keep the verified file locked until mapping. Never search a user-writable directory for dependencies.
        return NativeLibrary.Load(path,typeof(RgbSdkProvisioning).Assembly,DllImportSearchPath.System32);
    }

    /// <summary>Проверяет обе библиотеки независимо. Ошибка поставщика не отменяет установку станции.</summary>
    public static async Task<JobResult> PrepareMachine(CancellationToken ct,Action<string>? progress=null,Func<Task<string>>? installRuntime=null){
        if(!Elevated())return new("failed","Для общей установки SDK нужен Updater или служба F5.");
        return await Prepare(ct,progress,async p=>{
            await Ensure(p.Name,null,cancellation:ct);
            return Inspect(p);
        },installRuntime);
    }
    static async Task<JobResult> Prepare(CancellationToken ct,Action<string>? progress,Func<Package,Task<string>> install,Func<Task<string>>? installRuntime=null){
        var notes=new List<string>();
        bool failed=false;
        foreach(var p in Packages){
            ct.ThrowIfCancellationRequested();
            string title="Logitech LED";
            progress?.Invoke("Проверка SDK · "+title);
            try{
                var state=await install(p);
                if(state is not ("installed" or "manual"))failed=true;
                string? runtime=null;
                if(state=="installed"&&installRuntime!=null&&RuntimeMissing(p.Key)){
                    progress?.Invoke("Проверка и установка Microsoft Visual C++ 2013 x64");
                    runtime=await installRuntime();
                }
                notes.Add(title+": "+(state switch{
                    "installed"=>p.Version+", SHA-256 совпадает."+(runtime!=null?" "+runtime:RuntimeHint(p.Key)),
                    "manual"=>"оставлена локальная DLL",
                    _=>"проверьте доступ и разрядность DLL"
                }));
            }catch(Exception ex) when(ex is not OutOfMemoryException&&!ct.IsCancellationRequested){
                failed=true;
                notes.Add(title+": "+(ex switch{
                    HttpRequestException e=>e.StatusCode is {} code?"HTTP "+(int)code:"сайт производителя недоступен",
                    OperationCanceledException=>"истекло время загрузки",
                    InvalidDataException=>"некорректный архив SDK",
                    IOException e when e.Message.StartsWith("SDK:",StringComparison.Ordinal)=>e.Message,
                    _=>"не удалось проверить или записать библиотеку ("+ex.GetType().Name+")"
                }));
            }
        }
        return new(failed?"failed":"completed",string.Join(" · ",notes));
    }
    /// <summary>Если подходящей локальной библиотеки нет, получает проверенный пакет и публикует DLL с учётом прав и отмены.</summary>
    public static async Task Ensure(string name,Func<bool>? permitted,bool refresh=false,CancellationToken cancellation=default){
        var p=Spec(name);
        var machine=Elevated();
        void Check(){cancellation.ThrowIfCancellationRequested();if(permitted?.Invoke()==false)throw new OperationCanceledException("Разрешение SDK отозвано.");}
        await Gate.WaitAsync(cancellation);
        try{
            Check();
            if(ManualPath(p.Name)!=null||!refresh&&VerifiedPath(p,machine)!=null)return;
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            timeout.CancelAfter(TimeSpan.FromSeconds(45));
            var bytes=await Download(p,Check,timeout.Token);
            Check();
            // The currently loaded Logitech DLL may be locked. A valid entry needs no rewrite.
            if(ManualPath(p.Name)!=null||VerifiedPath(p,machine)!=null)return;
            await Publish(p,machine?MachineFile(p):UserFile(p),machine,bytes,Check,timeout.Token);
        }finally{Gate.Release();}
    }
    static async Task Publish(Package p,string path,bool machine,byte[] bytes,Action check,CancellationToken ct){
        CheckPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        CheckPath(path);
        var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            using(var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){await file.WriteAsync(bytes,ct);file.Flush(true);}
            using(var validated=OpenVerified(p,temp)){}
            check();
            if(machine){
                if(Unmanaged(path))return;
                if(!File.Exists(Marker(path))){
                    using var claim=new FileStream(Marker(path),FileMode.CreateNew,FileAccess.Write,FileShare.None);
                }
            }
            if(Verified(p,path))return;
            check();File.Move(temp,path,true);
            using var verified=OpenVerified(p,path);
        }finally{if(File.Exists(temp))File.Delete(temp);}
    }
    static async Task<byte[]> Download(Package p,Action Check,CancellationToken ct){
        var uri=new Uri(p.Url);byte[]? archive=null;
        for(int hop=0;hop<4;hop++){
            Check();if(!SafeUri(uri,p.Host))throw new IOException("SDK: недопустимый адрес производителя.");
            using var response=await Http.GetAsync(uri,HttpCompletionOption.ResponseHeadersRead,ct);
            if((int)response.StatusCode is >=300 and <400){uri=new Uri(uri,response.Headers.Location??throw new IOException("SDK: редирект без адреса."));continue;}
            response.EnsureSuccessStatusCode();const int limit=16*1024*1024;
            if(response.Content.Headers.ContentLength>limit)throw new IOException("SDK: архив слишком большой.");
            using var src=await response.Content.ReadAsStreamAsync(ct);using var data=new MemoryStream();var buffer=new byte[65536];
            while(true){Check();var n=await src.ReadAsync(buffer,ct);if(n==0)break;if(data.Length+n>limit)throw new IOException("SDK: архив слишком большой.");data.Write(buffer,0,n);}
            archive=data.ToArray();break;
        }
        if(archive==null)throw new IOException("SDK: слишком много перенаправлений.");
        return await VerifyPackage(p.Name,archive,ct);
    }
    internal static async Task<byte[]> VerifyPackage(string name,byte[] archive,CancellationToken ct){
        var p=Spec(name);
        using var bytes=new MemoryStream(archive);if(!Match(bytes,p.ArchiveHash))throw new IOException("SDK: пакет производителя обновился или архив повреждён. Нужна проверка новой версии, автоматическая загрузка остановлена.");
        bytes.Position=0;using var zip=new ZipArchive(bytes,ZipArchiveMode.Read);
        var entry=zip.Entries.SingleOrDefault(e=>e.FullName==p.Entry)??throw new IOException("SDK: ожидаемая DLL отсутствует.");
        if(entry.Length is <512 or >64*1024*1024)throw new IOException("SDK: недопустимый размер DLL.");
        using var extracted=new MemoryStream();using(var src=entry.Open())await src.CopyToAsync(extracted,ct);
        extracted.Position=0;if(!Match(extracted,p.DllHash))throw new IOException("SDK: неверный SHA-256 DLL.");
        extracted.Position=0;using(var pe=new PEReader(extracted,PEStreamOptions.LeaveOpen)){
            if(pe.PEHeaders.CoffHeader.Machine!=Machine.Amd64||(pe.PEHeaders.CoffHeader.Characteristics&Characteristics.Dll)==0)throw new IOException("SDK: требуется x64 DLL.");
        }
        return extracted.ToArray();
    }
    static async Task StoreSelfTest(){
        var root=Directory.CreateTempSubdirectory("f5-rgb-").FullName;
        try{
            var payload=new byte[512];
            var fixture=Packages[0] with{DllHash=Convert.ToHexString(SHA256.HashData(payload))};
            string path=Path.Combine(root,"sdk",fixture.Name);
            Task Put(byte[] bytes,Action? check=null)=>Publish(fixture,path,true,bytes,check??(()=>{}),CancellationToken.None);
            await Put(payload);
            if(!Verified(fixture,path)||Unmanaged(path))throw new Exception("SDK publish failed");
            using(var held=OpenVerified(fixture,path))await Put(payload);
            try{await Put([1,2,3]);throw new Exception("Untrusted DLL accepted");}catch(IOException){}
            if(!Verified(fixture,path))throw new Exception("Last good DLL lost");
            File.WriteAllBytes(path,[4]);
            try{await Put(payload,()=>throw new OperationCanceledException());throw new Exception("Cancelled write accepted");}catch(OperationCanceledException){}
            if(Verified(fixture,path))throw new Exception("Corrupted DLL or cancelled publish accepted");
            await Put(payload);
            if(!Verified(fixture,path))throw new Exception("Managed SDK repair failed");
            File.Delete(Marker(path));
            File.WriteAllBytes(path,[9]);
            await Put(payload);
            if(!Unmanaged(path)||File.ReadAllBytes(path) is not [9]||Directory.GetFiles(root,"*.tmp",SearchOption.AllDirectories).Length!=0)
                throw new Exception("Manual SDK overwritten or temp leaked");
            var partial=await Prepare(CancellationToken.None,null,p=>p.Key=="ghub"?throw new HttpRequestException():Task.FromResult("installed"));
            if(partial.State!="failed"||!partial.Summary.Contains("Logitech LED: ")||Packages.Length!=1)throw new Exception("Logitech SDK download failure");
        }finally{Directory.Delete(root,true);}
    }
    /// <summary>Проверяет доверенные источники SDK, совместимость отчёта и отклонение повреждённых архивов.</summary>
    public static void SelfTest(){
        if(Http.DefaultRequestHeaders.UserAgent.ToString()!="F5-DeviceOps/"+ReleaseVersion.Current)throw new Exception("SDK request identity");
        StoreSelfTest().GetAwaiter().GetResult();
        if(!SafeUri(new Uri(Packages[0].Url),"logitechg.com")||SafeUri(new Uri("https://logitechg.com.example.org/a"),"logitechg.com")||SafeUri(new Uri("http://logitechg.com/a"),"logitechg.com"))throw new Exception("SDK source allowlist");
        if(!RgbControllers.Valid(new RgbWatch(DateTimeOffset.UtcNow,RgbControllers.Keys.Select(k=>new RgbProcess(k,"unknown")).ToArray(),Sdks:Packages.Select(p=>new RgbSdkReport(p.Key,p.Version,"missing")).ToArray()),DateTimeOffset.UtcNow))throw new Exception("SDK status");
        var report=new RgbSdkReport("ghub","9.00","cached",true);
        var json=System.Text.Json.JsonSerializer.Serialize(report);
        if(System.Text.Json.JsonSerializer.Deserialize<RgbSdkReport>(json)!=report||
            System.Text.Json.JsonSerializer.Serialize(report with{RuntimeMissing=false}).Contains("RuntimeMissing"))
            throw new Exception("SDK status compatibility");
        foreach(var p in Packages){
            try{VerifyPackage(p.Name,[0,1,2],CancellationToken.None).GetAwaiter().GetResult();throw new Exception("Invalid archive accepted");}
            catch(IOException){}
        }
        foreach(var p in Packages)if(p.ArchiveHash.Length!=64||p.DllHash.Length!=64||!p.ArchiveHash.All(Uri.IsHexDigit)||!p.DllHash.All(Uri.IsHexDigit))throw new Exception("SDK digest");
    }
}
