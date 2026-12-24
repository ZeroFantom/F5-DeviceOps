using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using F5.Shared;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32;

// No server-supplied executable URLs or arguments. Vendor discovery fails closed.
static partial class VendorUpdates {
    static readonly string[] NvidiaHosts = ["www.nvidia.com", "gfwsl.geforce.com", "us.download.nvidia.com", "international.download.nvidia.com", "download.nvidia.com"];
    static readonly string[] LogitechHosts = ["marketplace.logi.com"];
    static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect=false, UseCookies=false }) { Timeout=Timeout.InfiniteTimeSpan };
    record Adapter(string? Name,string PNPDeviceID,string? Service,int? ErrorCode,string? Provider,string? DriverVersion,bool? Signed);
    record Gpu(string Name,string PNPDeviceID,Version? Current);
    record Driver(string Model,string HardwareId,Version? Current,Version Latest,Uri Url);
    sealed class DriverRestartRequired():Exception("Windows требует перезагрузки для видеокарты (код 14). Перезагрузка выполняется только по отдельной подтверждённой команде. После неё повторите проверку NVIDIA.");
    static VendorUpdates(){Http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) F5DeviceOps/"+ReleaseVersion.Current);}
    static void CheckUri(Uri u,string[] hosts) {
        if(!u.IsAbsoluteUri||u.Scheme!="https"||!u.IsDefaultPort||u.UserInfo.Length!=0||u.Fragment.Length!=0||!hosts.Contains(u.IdnHost,StringComparer.OrdinalIgnoreCase))throw new InvalidDataException("Недопустимый адрес производителя.");
    }
    static async Task<Gpu> Detect(){
        var system=Path.Combine(Environment.SystemDirectory,"WindowsPowerShell","v1.0");
        var si=new ProcessStartInfo(Path.Combine(system,"powershell.exe")){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=System.Text.Encoding.UTF8};
        si.Environment["PSModulePath"]=Path.Combine(system,"Modules");
        // Code 14 or 28 can leave the GPU outside the Display class. Require a PCI
        // display-controller class ID in that case. Never use an unrelated driver.
        const string query="""
            $ErrorActionPreference='Stop'
            $ProgressPreference='SilentlyContinue'
            [Console]::OutputEncoding=[Text.Encoding]::UTF8
            $filter="Present=TRUE AND (PNPClass='Display' OR ((ConfigManagerErrorCode=14 OR ConfigManagerErrorCode=28) AND PNPDeviceID LIKE 'PCI\\VEN_10DE&DEV_%'))"
            $adapters=@(Get-CimInstance Win32_PnPEntity -Filter $filter -Property Name,PNPDeviceID,Service,ConfigManagerErrorCode,PNPClass,CompatibleID |
                Where-Object {$_.PNPDeviceID -like 'PCI\*' -and ($_.PNPClass -eq 'Display' -or $_.CompatibleID -like 'PCI\*CC_03*')})
            $drivers=@(Get-CimInstance Win32_PnPSignedDriver -Filter "DeviceClass='DISPLAY'" -Property DeviceID,DriverProviderName,DriverVersion,IsSigned)
            $rows=@(foreach($a in $adapters){
                $d=@($drivers | Where-Object {$_.DeviceID -eq $a.PNPDeviceID})
                if($d.Count -gt 1){throw 'Duplicate display driver records'}
                [pscustomobject]@{Name=$a.Name;PNPDeviceID=$a.PNPDeviceID;Service=$a.Service;ErrorCode=$a.ConfigManagerErrorCode;Provider=$d[0].DriverProviderName;DriverVersion=$d[0].DriverVersion;Signed=$d[0].IsSigned}
            })
            ConvertTo-Json -Compress -InputObject $rows
            """;
        foreach(var a in new[]{"-NoProfile","-NonInteractive","-Command",query})si.ArgumentList.Add(a);
        using var p=Process.Start(si)??throw new IOException("Не удалось определить GPU");var o=p.StandardOutput.ReadToEndAsync();var e=p.StandardError.ReadToEndAsync();using var ct=new CancellationTokenSource(TimeSpan.FromSeconds(30));try{await p.WaitForExitAsync(ct.Token);}catch(OperationCanceledException){p.Kill();throw new IOException("Тайм-аут CIM");}
        var output=await o;_ = await e;if(p.ExitCode!=0)throw new IOException("Ошибка CIM GPU");
        return Identify(JsonSerializer.Deserialize<Adapter[]>(output)??[]);
    }
    static Gpu Identify(Adapter[] adapters){
        if(adapters.Length==0)throw new InvalidOperationException("Windows не обнаружила видеокарту PCI. Дождитесь окончания поиска устройств и повторите проверку NVIDIA.");
        if(adapters.Length!=1)throw new InvalidOperationException($"Ожидалась одна видеокарта PCI, обнаружено {adapters.Length}. Автоподбор остановлен.");
        var a=adapters[0];
        var id=a.PNPDeviceID??"";
        var pci=Regex.Match(id,@"\APCI\\VEN_10DE&DEV_([0-9A-F]{4})(?:&SUBSYS_([0-9A-F]{8}))?(?:&REV_[0-9A-F]{2})?\\[A-Z0-9&._-]+\z",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        if(!pci.Success)throw new InvalidDataException("Не подтверждён PCI ID NVIDIA.");
        var name=a.Name?.Trim()??"";
        var model=Normalize(name);
        if(Regex.IsMatch(model,@"LAPTOP|NOTEBOOK|MOBILE|MAX[- ]?Q|\dM(?:\s|$)|^GEFORCE GO "))
            throw new InvalidDataException("Для мобильных видеокарт автоподбор недоступен.");
        var current=Installed(a);
        // Only this desktop board has been verified against its NVIDIA driver.
        // No model inference from a generic adapter name, Windows version or PCI vendor alone.
        const string supported="NVIDIA GeForce RTX 4070 Ti SUPER";
        bool knownBoard=pci.Groups[1].Value=="2689"&&pci.Groups[2].Value=="51001462";
        if(!model.StartsWith("GEFORCE ",StringComparison.Ordinal)){
            if(current!=null||!knownBoard)
                throw new InvalidDataException("Не удалось однозначно определить настольную GeForce по PCI ID. Автоподбор остановлен.");
            name=supported;
        }else if(knownBoard&&model!=Normalize(supported))
            throw new InvalidDataException("Модель GeForce не соответствует PCI ID видеокарты.");
        return new(name,id,current);
    }
    static Version? Installed(Adapter a){
        if(a.ErrorCode==14)throw new DriverRestartRequired();
        // A positive absence signal is distinct from incomplete or conflicting CIM data.
        if(a.ErrorCode==28&&string.IsNullOrWhiteSpace(a.Service)&&string.IsNullOrWhiteSpace(a.Provider)&&
           string.IsNullOrWhiteSpace(a.DriverVersion)&&a.Signed==null)return null;
        if(a.ErrorCode==0&&a.Signed==true&&string.Equals(a.Service,"BasicDisplay",StringComparison.OrdinalIgnoreCase)&&
           string.Equals(a.Provider,"Microsoft",StringComparison.OrdinalIgnoreCase))return null;
        static InvalidDataException Unverified(string reason)=>new(reason+" После обнаружения устройств повторите проверку NVIDIA.");
        if(a.ErrorCode==null)throw Unverified("Windows не сообщила состояние видеокарты.");
        if(a.ErrorCode!=0)throw Unverified($"Windows сообщает об ошибке видеокарты (код {a.ErrorCode}).");
        if(a.Signed==null)throw Unverified("Windows не вернула сведения о подписи драйвера видеокарты.");
        if(a.Signed!=true)throw Unverified("Windows не подтвердила цифровую подпись драйвера видеокарты.");
        if(string.IsNullOrWhiteSpace(a.Service))throw Unverified("Windows не указала службу драйвера видеокарты.");
        if(!string.Equals(a.Service,"nvlddmkm",StringComparison.OrdinalIgnoreCase))
            throw Unverified("Служба драйвера видеокарты отличается от nvlddmkm.");
        if(string.IsNullOrWhiteSpace(a.Provider))throw Unverified("Windows не указала поставщика драйвера видеокарты.");
        if(!(string.Equals(a.Provider,"NVIDIA",StringComparison.OrdinalIgnoreCase)||string.Equals(a.Provider,"NVIDIA Corporation",StringComparison.OrdinalIgnoreCase)))
            throw Unverified("Указанный поставщик драйвера видеокарты не совпадает с NVIDIA.");
        if(!Version.TryParse(a.DriverVersion,out var v)||v.Build is <11 or >19||v.Revision is <0 or >9999)
            throw Unverified("Не определена установленная версия NVIDIA.");
        int number=(v.Build%10)*10000+v.Revision;
        return new Version(number/100,number%100);
    }
    static string Normalize(string s)=>Regex.Replace(Regex.Replace(s.Trim(),@"^NVIDIA\s+","",RegexOptions.IgnoreCase),@"\s+"," ").ToUpperInvariant();
    static async Task<Driver> Resolve(Action<string> progress,CancellationToken cancel=default){
        cancel.ThrowIfCancellationRequested();
        progress("Определение видеокарты и версии Windows");
        if(RuntimeInformation.OSArchitecture!=Architecture.X64||!OperatingSystem.IsWindowsVersionAtLeast(10,0,17763))throw new PlatformNotSupportedException("Только Windows 10/11 x64 (1809+)");
        var g=await Detect();cancel.ThrowIfCancellationRequested();var name=Normalize(g.Name);var current=g.Current;
        progress($"{g.Name} · {CurrentStatus(current)} · поиск Game Ready WHQL");
        var doc=XDocument.Parse(await Text("https://www.nvidia.com/Download/API/lookupValueSearch.aspx?TypeID=3",NvidiaHosts,cancel,"NVIDIA · каталог видеокарт",progress));
        string? Value(XElement x,string field)=>x.Elements().FirstOrDefault(y=>y.Name.LocalName==field)?.Value??x.Attributes().FirstOrDefault(y=>y.Name.LocalName==field)?.Value;
        var matches=doc.Descendants().Where(x=>x.Name.LocalName=="LookupValue"&&Normalize(Value(x,"Name")??"")==name).Select(x=>(Series:Value(x,"ParentID"),Product:Value(x,"Value"))).Distinct().ToArray();
        if(matches.Length!=1||!int.TryParse(matches[0].Series,out var sid)||sid<=0||!int.TryParse(matches[0].Product,out var pid)||pid<=0)throw new InvalidDataException("Нет однозначного совпадения в каталоге NVIDIA: "+g.Name);
        int os=Environment.OSVersion.Version.Build>=22000?135:57;
        var endpoint=$"https://gfwsl.geforce.com/services_toolkit/services/com/nvidia/services/AjaxDriverService.php?func=DriverManualLookup&psid={sid}&pfid={pid}&osID={os}&languageCode=1033&beta=0&isWHQL=1&dch=1&dtcid=1&sort1=0&numberOfResults=1";
        using var json=JsonDocument.Parse(await Text(endpoint,NvidiaHosts,cancel,"NVIDIA · поиск Game Ready WHQL",progress));var root=json.RootElement;
        if(root.GetProperty("Success").ToString()!="1"||root.GetProperty("IDS").GetArrayLength()!=1)throw new InvalidDataException("Каталог не вернул единственный драйвер");
        var d=root.GetProperty("IDS")[0].GetProperty("downloadInfo");string S(string k)=>d.GetProperty(k).ToString();
        if(S("IsDC")!="1"||S("IsCRD")!="0"||S("DownloadTypeID")!="1"||S("IsBeta")!="0"||S("IsWHQL")!="1"||S("IsActive")!="1"||S("Is64Bit")!="1")throw new InvalidDataException("Драйвер не прошёл фильтр WHQL/x64");
        if(!Regex.IsMatch(S("Version"),@"^\d{3}\.\d{2}$")||!Version.TryParse(S("Version"),out var latest))throw new InvalidDataException("Неизвестная версия из каталога");
        var uri=new Uri(S("DownloadURL"));CheckUri(uri,NvidiaHosts);
        if(!CentralAssets.AllowedUrl(CommandId.UpdateNvidiaDriver,uri))throw new InvalidDataException("Каталог NVIDIA вернул неподдерживаемый тип пакета.");
        // Require an explicit desktop Game Ready package, not Studio/notebook/enterprise.
        if(!Regex.IsMatch(uri.AbsolutePath,@"/Windows/\d{3}\.\d{2}/\d{3}\.\d{2}-desktop-(?:win10-win11|win10|win11)-64bit-(?:international|english)-dch-whql\.exe$",RegexOptions.IgnoreCase)||!Path.GetFileName(uri.AbsolutePath).StartsWith(S("Version")+"-",StringComparison.Ordinal))throw new InvalidDataException("Неожиданный тип пакета NVIDIA; установка отменена");
        if(os==135&&!uri.AbsolutePath.Contains("win11",StringComparison.OrdinalIgnoreCase)||os==57&&!uri.AbsolutePath.Contains("win10",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Пакет не соответствует Windows");
        return new(g.Name,g.PNPDeviceID,current,latest,uri);
    }
    internal static async Task<(string Model,string? Current,string Latest)> InspectDriver(){var d=await Resolve(_=>{});return (d.Model,d.Current==null?null:Display(d.Current),Display(d.Latest));}
    static string CurrentStatus(Version? v)=>v==null?"драйвер NVIDIA не установлен":"установлен "+Display(v);
    static bool Confirmed(Driver driver,Gpu gpu){
        if(!gpu.PNPDeviceID.Equals(driver.HardwareId,StringComparison.OrdinalIgnoreCase)||Normalize(gpu.Name)!=Normalize(driver.Model))
            throw new IOException("Состав или модель видеокарты изменились. Установка не подтверждена.");
        return gpu.Current!=null&&gpu.Current>=driver.Latest;
    }
    static Driver? AfterDownload(Driver driver,Gpu gpu){
        if(Confirmed(driver,gpu))return null;
        if(driver.Current!=null&&gpu.Current==null)throw new IOException("Драйвер NVIDIA исчез во время загрузки. Повторите проверку.");
        // Windows may have bound an older driver while the package was downloading.
        return driver with{Current=gpu.Current};
    }
    static string Display(Version v)=>$"{v.Major}.{v.Minor:D2}";
    static Version? ParseAppVersion(string? value){
        if(value==null)return null;
        var match=Regex.Match(value.Trim(),@"^\d{1,5}(?:\.\d{1,9}){2,3}(?=$|\s|\+|-)");
        if(!match.Success||!Version.TryParse(match.Value,out var version))return null;
        return new(version.Major,version.Minor,version.Build,Math.Max(0,version.Revision));
    }
    static Version? AppVersion(bool logi,bool registryOnly=false){
        var names=logi?new[]{"Logitech G HUB","LGHUB","Logitech GHub","Logitech G Hub Software"}:new[]{"NVIDIA App"};
        var found=new HashSet<Version>();
        bool detected=false;
        foreach(var view in new[]{RegistryView.Registry64,RegistryView.Registry32}){
            using var hive=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,view);
            using var uninstall=hive.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
            if(uninstall==null)continue;
            foreach(var key in uninstall.GetSubKeyNames()){
                using var entry=uninstall.OpenSubKey(key);
                if(entry?.GetValue("DisplayName") is not string name||!names.Any(n=>SoftwareStatus.MatchesRegistryName(name,n)))continue;
                detected=true;
                if(ParseAppVersion(entry.GetValue("DisplayVersion") as string) is {} version)found.Add(version);
                else if(registryOnly)throw new InvalidDataException("Версия в реестре не подтверждена.");
            }
        }
        // Some installations omit DisplayVersion. Only use the product executable, never an installer or helper.
        if(!registryOnly&&found.Count==0){
            foreach(var folder in new[]{Environment.SpecialFolder.ProgramFiles,Environment.SpecialFolder.ProgramFilesX86}){
                string root=Environment.GetFolderPath(folder);if(string.IsNullOrEmpty(root))continue;
                var file=logi?Path.Combine(root,"LGHUB","lghub.exe"):Path.Combine(root,"NVIDIA Corporation","NVIDIA App","CEF","NVIDIA app.exe");
                if(!File.Exists(file))continue;
                detected=true;
                LauncherWorkflow.RequireOrdinaryFile(file);
                if(ParseAppVersion(FileVersionInfo.GetVersionInfo(file).ProductVersion) is {} version)found.Add(version);
            }
        }
        if(found.Count>1||detected&&found.Count==0)throw new InvalidDataException("Не удалось однозначно определить установленную версию приложения.");
        return found.SingleOrDefault();
    }
    static async Task<VendorReleases.Release> Lookup(bool logi,CancellationToken cancel){
        var result=logi?VendorReleases.Logitech(await Text(VendorReleases.GHubNotes,LogitechHosts,cancel,"Каталог G HUB"))
                       :VendorReleases.Nvidia(await Text(VendorReleases.NvidiaPage,NvidiaHosts,cancel,"Каталог NVIDIA App"));
        return result??throw new InvalidDataException("Не удалось подтвердить актуальную версию на сайте производителя. Установка отменена.");
    }
    // Display.NvApp in this desktop package has continueOnFailure="true".
    // Its bundled version differs from the newer standalone App catalogue.
    static readonly Version BundledApp62147=new(11,0,9,585);
    static Version? InstalledNvidiaApp(){
        // Do not count a leftover uninstall entry as a working installation.
        var path=NvidiaClientPath;
        if(!File.Exists(path))return null;
        LauncherWorkflow.RequireOrdinaryFile(path);
        if(new FileInfo(path).Length==0)throw new InvalidDataException();
        var installed=AppVersion(false)??throw new InvalidDataException();
        if(ParseAppVersion(FileVersionInfo.GetVersionInfo(path).ProductVersion) is {Major:11} fileVersion&&fileVersion!=installed)
            throw new InvalidDataException("Версии файла и записи установки NVIDIA App различаются.");
        return installed;
    }
    static (Version? Version,string Detail) ObserveNvidiaApp(Func<Version?> read){
        try{
            var version=read();
            return (version,version==null?"NVIDIA App · клиент не обнаружен.":$"NVIDIA App · установлена версия {version}.");
        }catch(Exception e) when(e is not OutOfMemoryException){
            return (null,"NVIDIA App · версию подтвердить не удалось.");
        }
    }
    static async Task<string> VerifyDriverPackage(Driver driver,string sha,bool bundle,Func<Driver,Task<string>> verify,
        Func<Version?> readApp,TimeSpan retry){
        if(!bundle)return await verify(driver);
        string binding;
        try{binding=await verify(driver);}
        catch(Exception e) when(e is IOException or InvalidDataException or InvalidOperationException or DriverRestartRequired){
            throw new IOException(e.Message+" "+ObserveNvidiaApp(readApp).Detail,e);
        }
        // Other packages may contain a different App version or be selected
        // manually. Never impose the 621.47 manifest on an unrelated package.
        if(driver.Latest!=new Version(621,47)||!InstallerProtocol.GameReady62147.Equals(sha,StringComparison.OrdinalIgnoreCase))
            return binding+" "+ObserveNvidiaApp(readApp).Detail;
        var app=ObserveNvidiaApp(readApp);
        for(int attempt=1;attempt<20&&!(app.Version>=BundledApp62147);attempt++){
            await Task.Delay(retry);
            app=ObserveNvidiaApp(readApp);
        }
        if(app.Version>=BundledApp62147)return binding+" "+app.Detail;
        throw new IOException($"{binding} {app.Detail} Установка комплекта не подтверждена. Ожидалась NVIDIA App {BundledApp62147} или новее.");
    }
    static Task<string> VerifyDriver(Driver driver)=>VerifyDriver(driver,Detect,TimeSpan.FromSeconds(3));
    static async Task<string> VerifyDriver(Driver driver,Func<Task<Gpu>> detect,TimeSpan retry){
        for(int i=0;i<20;i++){
            if(i!=0)await Task.Delay(retry);
            Gpu gpu;
            try{gpu=await detect();}catch(Exception e) when(i<19&&e is (IOException or InvalidOperationException or InvalidDataException)){continue;}
            if(Confirmed(driver,gpu))return $"{driver.Model} · драйвер NVIDIA · {(driver.Current==null?"первичная установка":Display(driver.Current))} → {Display(gpu.Current!)}.";
        }
        throw new IOException($"Драйвер {Display(driver.Latest)} не подтверждён. Проверьте устройство и необходимость плановой перезагрузки.");
    }
    // A display reset may interrupt the UI worker after Windows has bound the new
    // driver. Report the binding independently, never infer a completed wizard.
    static async Task<string> DriverAfterInterruption(Driver driver,Func<Task<Gpu>> detect,TimeSpan retry){
        for(int attempt=0;attempt<3;attempt++){
            if(attempt>0)await Task.Delay(retry);
            Gpu gpu;
            try{gpu=await detect();}
            catch(DriverRestartRequired e){return e.Message;}
            catch(Exception error) when(error is not OutOfMemoryException){
                if(error is IOException or InvalidOperationException or InvalidDataException)continue;
                break;
            }
            bool reached;
            try{reached=Confirmed(driver,gpu);}
            catch(IOException){break;} // Never attribute a replacement adapter's version to this job.
            if(reached)return $"Windows · драйвер NVIDIA {Display(gpu.Current!)} на той же видеокарте. Целевая версия достигнута.";
            if(attempt==2)return $"Windows · {CurrentStatus(gpu.Current)}. Целевая версия {Display(driver.Latest)} пока не подтверждена.";
        }
        return $"Windows · не удалось подтвердить версию на той же видеокарте. Ожидалась {Display(driver.Latest)}.";
    }
    static readonly Version StandaloneApp603=new(11,0,9,603);
    static bool KnownStandaloneApp(string kind,string sha)=>kind==CommandId.UpdateNvidiaApp&&
        InstallerProtocol.NvidiaApp1109603.Equals(sha,StringComparison.OrdinalIgnoreCase);

    // The signed client and HKLM are independent evidence. Never let AppVersion
    // substitute the executable for a missing uninstall entry in this check.
    static (Version? Registry,Version? Product) ReadStandaloneApp(){
        var path=NvidiaClientPath;
        // File.Exists also returns false on access errors. Only an absent
        // file and an absent registration may authorize a fresh install.
        try{_ = File.GetAttributes(path);}
        catch(Exception e) when(e is FileNotFoundException or DirectoryNotFoundException){
            return (AppVersion(false,registryOnly:true),null);
        }
        LauncherWorkflow.RequireOrdinaryFile(path);
        using var pin=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        var file=pin.Length is >0 and <=1024L*1024*1024
            ?ParseAppVersion(FileVersionInfo.GetVersionInfo(path).ProductVersion):null;
        if(file==null)throw new InvalidDataException("Версия файла NVIDIA App не подтверждена.");
        return (AppVersion(false,registryOnly:true),file);
    }
    static Version? StandaloneBeforeInstall(Func<(Version? Registry,Version? Product)> read){
        (Version? Registry,Version? Product) seen;
        try{seen=read();}
        catch(Exception e) when(e is IOException or InvalidDataException or UnauthorizedAccessException or
            System.Security.SecurityException or System.ComponentModel.Win32Exception){
            throw new InvalidDataException("Не удалось проверить реестр и файл NVIDIA App. Установка не запущена.");
        }
        if(seen.Registry!=seen.Product)
            throw new InvalidDataException($"Версии NVIDIA App не совпадают. Реестр · {seen.Registry?.ToString()??"нет данных"}. "+
                $"Файл приложения · {seen.Product?.ToString()??"нет данных"}. Установка не запущена.");
        return seen.Registry;
    }
    static bool StandaloneUpdatedDuringDownload(Version? before,Version expected,Func<(Version? Registry,Version? Product)> read){
        var current=StandaloneBeforeInstall(read);
        if(current>=expected)return true;
        if(current!=before)throw new InvalidDataException("Состояние NVIDIA App изменилось во время загрузки. Установка не запущена.");
        return false;
    }
    static async Task<string> VerifyStandaloneApp(Version? before,Version expected,
        Func<(Version? Registry,Version? Product)> read,TimeSpan delay){
        if(expected!=StandaloneApp603||before>=expected)
            throw new InvalidDataException("Версия пакета NVIDIA App не соответствует ожидаемому обновлению.");
        (Version? Registry,Version? Product) seen=default;
        for(int i=0;i<20;i++){
            if(i!=0)await Task.Delay(delay);
            try{seen=read();}
            catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidDataException or System.ComponentModel.Win32Exception){
                seen=default;
            }
            if(seen.Registry==expected&&seen.Product==expected)
                return $"NVIDIA App · {before?.ToString()??"не установлена"} → {expected}. Версия подтверждена в реестре и файле приложения.";
        }
        throw new IOException($"Не подтверждена NVIDIA App {expected}. Реестр · {seen.Registry?.ToString()??"нет данных"}. Файл приложения · {seen.Product?.ToString()??"нет данных"}.");
    }
    static async Task<string> VerifyApp(bool logi,Version? before,Version expected){
        Version? after=null;
        for(int i=0;i<20;i++){
            if(i!=0)await Task.Delay(TimeSpan.FromSeconds(3));
            try{after=AppVersion(logi);}catch(InvalidDataException) when(i<19){continue;}
            if(after>=expected&&(before==null||after>before))
                return $"Версия приложения: {before?.ToString()??"не установлено"} → {after}.";
        }
        throw new IOException($"Ожидалась версия {expected} или новее. Обнаружено: {after?.ToString()??"нет данных"}. Обновление не подтверждено.");
    }
    internal static async Task<string> Run(Job job,CentralClient central,Action<string> progress,Func<Task<string>> refreshSoftware,CancellationToken cancel){
        cancel.ThrowIfCancellationRequested();
        var kind=job.Kind;var jobId=job.Id;
        if(job.ConfirmNvidiaAppTerms&&(job.State!="delivered"||job.CancelRequested||!MaintenanceJobs.AuthorizedNvidiaAppTerms(job)))
            throw new InvalidDataException("Подтверждение условий NVIDIA App не соответствует заданию администратора.");
        if(!Guid.TryParseExact(jobId,"N",out _))throw new InvalidDataException("Некорректный номер задания.");
        if(RuntimeInformation.OSArchitecture!=Architecture.X64||!OperatingSystem.IsWindowsVersionAtLeast(10,0,17763))throw new PlatformNotSupportedException("Поддерживаются Windows 10/11 x64");
        if(job.MouseAfterGHub!=null)
            return await BeforeMouse(job,InstalledMouseHub,async ct=>(await Lookup(true,ct)).Version,
                (before,latest)=>NativeGHub(job,before,latest,progress,refreshSoftware,cancel),progress,cancel);
        Driver? driver=null;Uri url;bool logi=kind==CommandId.UpdateGhub;
        Version? before=null,expected=null;
        if(kind is CommandId.UpdateNvidiaDriver or CommandId.UpdateNvidiaCheck){
            driver=await Resolve(progress,cancel);
            var info=$"{driver.Model} · {CurrentStatus(driver.Current)} · доступен {Display(driver.Latest)}";
            if(kind==CommandId.UpdateNvidiaCheck)return info+". "+ObserveNvidiaApp(InstalledNvidiaApp).Detail+" "+driver.Url;
            if(driver.Current!=null&&driver.Current>=driver.Latest)
                return info+". Обновление драйвера не требуется. "+ObserveNvidiaApp(InstalledNvidiaApp).Detail;
            if(UseNvidiaClient(job,driver)&&await FindNvidiaClient(InstalledNvidiaApp,Lookup,NvidiaClientDigest,progress,cancel) is {} client)
                return await NativeNvidia(job,driver,client,progress,refreshSoftware,cancel);
            url=driver.Url;
        }else if(logi||kind==CommandId.UpdateNvidiaApp){
            var product=logi?"Logitech G HUB":"NVIDIA App";
            progress(product+" · проверка установленной версии и каталога производителя");
            before=logi?AppVersion(true):StandaloneBeforeInstall(ReadStandaloneApp);
            VendorReleases.Release release;
            try{release=await Lookup(logi,cancel);}
            catch(Exception e) when(logi&&before!=null&&!cancel.IsCancellationRequested&&e is HttpRequestException or IOException or InvalidDataException or TaskCanceledException or RegexMatchTimeoutException){
                return await NativeGHub(job,before,null,progress,refreshSoftware,cancel);
            }
            expected=release.Version;url=release.Installer;
            if(logi&&CheckGHubClient(before,expected))return await NativeGHub(job,before!,expected,progress,refreshSoftware,cancel);
            if(!logi&&before>=expected)return $"{product} {before} уже установлен. В каталоге {expected}.";
        }else throw new InvalidOperationException("Неизвестный тип обновления.");
        var dir=Path.Combine(Operations.Root,"packages",jobId);
        Directory.CreateDirectory(dir);var file=Path.Combine(dir,"installer.exe");
        try{
            string sha;
            var stage=CacheStage;
            try{
                sha=await central.Download(kind,jobId,url,file,progress,cancel:cancel);
                LauncherWorkflow.RequireOrdinaryFile(file);
                stage=ScenarioStage;
                await central.FetchScenario(kind,jobId,sha,dir,progress,cancel);
            }catch(Exception e) when(!cancel.IsCancellationRequested&&NetworkFailure(e)){
                throw NetworkMessage(stage,e);
            }
            cancel.ThrowIfCancellationRequested();
            // Downloads can take longer than the interactive Worker lease. Start it only once the package is ready.
            if(driver!=null){
                driver=AfterDownload(driver,await Detect());
                if(driver==null)return "Драйвер уже обновлён во время загрузки. "+ObserveNvidiaApp(InstalledNvidiaApp).Detail;
            }else if(logi?AppVersion(true)>=expected:StandaloneUpdatedDuringDownload(before,expected!,ReadStandaloneApp))
                return "Приложение уже обновлено во время загрузки.";
            using var worker=await WorkerLaunch.Prepare(job,progress,cancel);
            progress("Проверка Authenticode и запуск подписанного установщика");
            string result;
            try{result=await InteractiveInstall.Run(kind,jobId,sha,progress,cancel:cancel,confirmNvidiaBundle:job.ConfirmNvidiaBundle,
                confirmNvidiaAppTerms:job.ConfirmNvidiaAppTerms);}
            catch(Exception error) when(driver!=null&&error is (IOException or TimeoutException)&&InteractiveInstall.HasPending(jobId)){
                progress("Мастер не подтвердил завершение. Проверяем видеокарту в Windows");
                var observed=await DriverAfterInterruption(driver,Detect,TimeSpan.FromSeconds(3));
                if(job.ConfirmNvidiaBundle)observed+=" "+ObserveNvidiaApp(InstalledNvidiaApp).Detail;
                progress(observed+" Обновляем опись ПО.");
                try{await refreshSoftware();}catch(Exception failure) when(failure is not OutOfMemoryException){}
                // Keep the original failure and the queue claim, even when the
                // requested driver is active. Other components may still be running.
                throw new IOException($"{observed} Автоматизация не завершена. {error.Message} Проверьте мастер и незавершённое задание в Setup.",error);
            }
            progress("Проверка установленной версии");
            try{
                var check=driver!=null
                    ?await VerifyDriverPackage(driver,sha,job.ConfirmNvidiaBundle,VerifyDriver,InstalledNvidiaApp,TimeSpan.FromSeconds(3))
                    :KnownStandaloneApp(kind,sha)
                    ?await VerifyStandaloneApp(before,expected!,ReadStandaloneApp,TimeSpan.FromSeconds(3))
                    :await VerifyApp(logi,before,expected!);
                return check+" "+result+" SHA-256: "+sha;
            }catch(Exception e) when(e is not OutOfMemoryException){
                // Worker refreshes successful jobs. A partial installation must also replace stale inventory.
                progress("Обновление описи после неподтверждённой установки");
                try{await refreshSoftware();}catch(Exception failure) when(failure is not OutOfMemoryException){}
                throw;
            }
        }finally{if(!InteractiveInstall.HasPending(jobId)){try{Directory.Delete(dir,true);}catch{}}}
    }
    static void DriverPackageSelfTest(Driver target){
        const string binding="Драйвер NVIDIA 621.47.";
        var newer=new Version(11,0,9,603);
        string Verify(Func<Version?> read,string sha=InstallerProtocol.GameReady62147,bool bundle=true,Driver? selected=null)=>
            VerifyDriverPackage(selected??target,sha,bundle,_=>Task.FromResult(binding),read,TimeSpan.Zero).GetAwaiter().GetResult();
        int reads=0;
        var delayed=Verify(()=>++reads==1?null:newer,InstallerProtocol.GameReady62147.ToLowerInvariant());
        if(reads!=2||!delayed.Contains(binding)||!delayed.Contains("NVIDIA App")||!delayed.Contains("11.0.9.603")||
           !Verify(()=>new Version(11,0,9,585)).Contains("11.0.9.585")||
           Verify(()=>throw new Exception("Driver-only must not require the App"),bundle:false)!=binding||
           !Verify(()=>null,new string('A',64)).Contains("не обнаружен")||
           !Verify(()=>new Version(11,0,8,0),selected:target with{Latest=new Version(621,48)}).Contains("11.0.8.0"))
            throw new InvalidOperationException("Game Ready package selection or delayed App registration");
        void Incomplete(Func<Version?> read,string reason){
            try{Verify(read);}
            catch(IOException e) when(e.Message.Contains(binding)&&e.Message.Contains("комплекта не подтверждена")&&
                e.Message.Contains(reason)&&!e.Message.Contains("private details")){return;}
            throw new InvalidOperationException("Game Ready driver-only result accepted as a complete bundle");
        }
        Incomplete(()=>null,"не обнаружен");
        Incomplete(()=>new Version(11,0,9,584),"11.0.9.584");
        Incomplete(()=>throw new InvalidDataException("private details"),"версию подтвердить не удалось");
        try{
            VerifyDriverPackage(target,InstallerProtocol.GameReady62147,true,_=>Task.FromException<string>(new IOException("driver failed")),
                ()=>newer,TimeSpan.Zero).GetAwaiter().GetResult();
            throw new InvalidOperationException("App installation masked failed driver verification");
        }catch(IOException e) when(e.Message.Contains("driver failed")&&e.Message.Contains("11.0.9.603")){}
        Console.WriteLine("PASS: Game Ready bundle, incomplete App, independent driver and App verification");
    }
    static void StandaloneAppSelfTest(){
        const string app=CommandId.UpdateNvidiaApp;
        var sha=InstallerProtocol.NvidiaApp1109603;
        if(!KnownStandaloneApp(app,sha.ToLowerInvariant())||KnownStandaloneApp(app,new string('0',64))||
           KnownStandaloneApp(CommandId.UpdateNvidiaDriver,sha)||KnownStandaloneApp(CommandId.UpdateGhub,sha))
            throw new Exception("Standalone NVIDIA App package boundary");
        var old=new Version(11,0,9,585);var expected=new Version(11,0,9,603);
        var newer=new Version(11,0,9,604);
        foreach(var version in new[]{null,old,expected,newer}){
            if(StandaloneBeforeInstall(()=>(version,version))!=version||
               StandaloneUpdatedDuringDownload(version,expected,()=>(version,version))!=(version>=expected))
                throw new Exception("Standalone NVIDIA App initial or repeated observation");
        }
        if(!StandaloneUpdatedDuringDownload(old,expected,()=>(newer,newer))||
           !StandaloneUpdatedDuringDownload(null,expected,()=>(expected,expected)))
            throw new Exception("Standalone NVIDIA App concurrent upgrade");
        static void Block(Action probe,string reason){
            try{probe();}
            catch(InvalidDataException e) when(e.Message.Contains(reason)&&!e.Message.Contains("private path")){return;}
            throw new Exception("Unsafe standalone NVIDIA App preflight");
        }
        foreach(var (registry,product) in new (Version?,Version?)[]{(null,expected),(expected,null),(expected,old),
            (old,expected),(newer,expected),(old,null),(null,old)}){
            var detail=$"Реестр · {registry?.ToString()??"нет данных"}. Файл приложения · {product?.ToString()??"нет данных"}.";
            Block(()=>StandaloneBeforeInstall(()=>(registry,product)),detail);
            Block(()=>StandaloneUpdatedDuringDownload(old,expected,()=>(registry,product)),detail);
        }
        Block(()=>StandaloneUpdatedDuringDownload(old,expected,()=>(null,null)),"изменилось");
        Block(()=>StandaloneUpdatedDuringDownload(null,expected,()=>(old,old)),"изменилось");
        Block(()=>StandaloneBeforeInstall(()=>throw new UnauthorizedAccessException("private path")),"не запущена");
        Block(()=>StandaloneBeforeInstall(()=>throw new InvalidDataException("private path")),"не запущена");
        string Verify(Version? before,Version target,Func<(Version?,Version?)> read)=>
            VerifyStandaloneApp(before,target,read,TimeSpan.Zero).GetAwaiter().GetResult();
        int reads=0;
        var upgraded=Verify(old,expected,()=>++reads switch{
            1=>throw new IOException("busy"),2=>(expected,old),3=>(null,expected),_=>(expected,expected)});
        if(reads!=4||!upgraded.Contains("11.0.9.585 → 11.0.9.603")||
            !Verify(null,expected,()=>(expected,expected)).Contains("11.0.9.603"))
            throw new Exception("Standalone NVIDIA App registration delay");
        void Reject(Version? before,Version target,Version? registry,Version? product){
            try{Verify(before,target,()=>(registry,product));}
            catch(Exception e)when(e is IOException or InvalidDataException){return;}
            throw new Exception("Unconfirmed standalone NVIDIA App accepted");
        }
        Reject(old,expected,null,expected);
        Reject(old,expected,expected,null);
        Reject(old,expected,old,expected);
        Reject(old,expected,expected,old);
        Reject(expected,expected,expected,expected);
        Reject(null,old,old,old);
        Reject(old,expected,new(11,0,9,604),new(11,0,9,604));
        Console.WriteLine("PASS: standalone NVIDIA App archive, separate registry and client versions");
    }
    internal static void SelfTest(){
        StandaloneAppSelfTest();
        CatalogNetworkSelfTest().GetAwaiter().GetResult();
        GHubSelfTest();
        MouseHubSelfTest().GetAwaiter().GetResult();
        var url="https://us.download.nvidia.com/nvapp/client/11.0.9.603/x64/NVIDIA_app_v11.0.9.603_x64.exe";
        var anchor=$"<a href='{url}'>Windows</a>";
        var app=VendorReleases.Nvidia(anchor+anchor.Replace("x64","arm64"));
        if(app?.Version!=new Version(11,0,9,603)||VendorReleases.Nvidia(anchor.Replace("x64","arm64"))!=null||
            VendorReleases.Logitech("2026.8.1032158 &amp; 2026.8.1032159 Latest")?.Version!=new Version(2026,8,1032158)||
            ParseAppVersion("2026.8.1032158")!=new Version(2026,8,1032158,0)||ParseAppVersion("invalid")!=null)
            throw new InvalidOperationException("Vendor version resolution");
        const string pci=@"PCI\VEN_10DE&DEV_2689&SUBSYS_51001462&REV_A1\TEST";
        var basic=new Adapter("Microsoft Basic Display Adapter",pci,"BasicDisplay",0,"Microsoft","10.0.26100.9000",true);
        var absent=new Adapter("Video Controller",pci,null,28,null,null,null);
        var nv=new Adapter("NVIDIA GeForce RTX 4070 Ti SUPER",pci,"nvlddmkm",0,"NVIDIA","32.0.16.2140",true);
        var target=new Driver(nv.Name!,pci,null,new Version(621,40),new Uri(url));
        if(Identify([basic]).Name!=nv.Name||Identify([absent]).Current!=null||Confirmed(target,Identify([basic]))||
           !Confirmed(target,Identify([nv]))||!Confirmed(target with{Current=target.Latest},Identify([nv]))||
           !Confirmed(target,Identify([nv with{DriverVersion="32.0.16.2147"}]))||
           Confirmed(target,Identify([nv with{DriverVersion="32.0.15.9104"}]))||
           Display(Installed(nv with{DriverVersion="32.0.15.9104"})!)!="591.04")
            throw new InvalidOperationException("Initial, current or older Game Ready driver");
        static void ExpectDiagnostic(Adapter[] rows,string reason){
            try{Identify(rows);}
            catch(Exception e) when(e is InvalidOperationException or InvalidDataException){
                if(e.Message.Contains(reason)&&e.Message.Contains("повторите проверку NVIDIA")&&!e.Message.Contains("RAW_TEST"))return;
                throw new InvalidOperationException("Unexpected GPU diagnostic",e);
            }
            throw new InvalidOperationException("Unverified driver accepted");
        }
        ExpectDiagnostic([],"не обнаружила видеокарту PCI");
        ExpectDiagnostic([nv with{ErrorCode=null}],"не сообщила состояние");
        ExpectDiagnostic([nv with{ErrorCode=28}],"код 28");
        ExpectDiagnostic([nv with{Signed=null}],"сведения о подписи");
        ExpectDiagnostic([nv with{Signed=false}],"не подтвердила цифровую подпись");
        ExpectDiagnostic([nv with{Service=null}],"не указала службу");
        ExpectDiagnostic([nv with{Service="RAW_TEST"}],"отличается от nvlddmkm");
        ExpectDiagnostic([nv with{Provider=null}],"не указала поставщика");
        ExpectDiagnostic([nv with{Provider="RAW_TEST"}],"не совпадает с NVIDIA");
        ExpectDiagnostic([nv with{DriverVersion=null}],"Не определена установленная версия");
        foreach(Adapter[] bad in new Adapter[][]{[basic,nv],[basic with{PNPDeviceID=pci.Replace("2689","2688")}],
            [basic with{Name="GeForce RTX 4070 Laptop GPU"}],[nv with{Provider="Microsoft"}],
            [absent with{ErrorCode=0}],[nv with{Name="GeForce RTX 4090"}]}){
            try{Identify(bad);}catch(Exception e) when(e is InvalidOperationException or InvalidDataException){continue;}
            throw new InvalidOperationException("Ambiguous GPU accepted");
        }
        try{Confirmed(target,Identify([nv with{PNPDeviceID=pci+"2"}]));throw new InvalidOperationException("GPU replacement accepted");}
        catch(IOException){}
        var update=target with{Current=target.Latest,Latest=new Version(621,47)};
        DriverPackageSelfTest(update);
        NvidiaClientSelfTest(update).GetAwaiter().GetResult();
        var installed=Identify([nv with{DriverVersion="32.0.16.2147"}]);
        string Observe(Func<Task<Gpu>> read)=>DriverAfterInterruption(update,read,TimeSpan.Zero).GetAwaiter().GetResult();
        var initial=update with{Current=null};
        if(AfterDownload(initial,Identify([nv]))!=update||AfterDownload(initial,Identify([basic]))!=initial||
           AfterDownload(initial,installed)!=null||!Observe(()=>Task.FromResult(Identify([nv with{ErrorCode=14}]))).Contains("код 14"))
            throw new InvalidOperationException("Game Ready binding changed during download");
        try{AfterDownload(update,Identify([basic]));throw new InvalidOperationException("Disappeared GPU driver accepted");}
        catch(IOException){}
        try{Identify([absent with{ErrorCode=14}]);throw new InvalidOperationException("Pending restart accepted");}
        catch(DriverRestartRequired){}
        int reads=0;
        var recovered=Observe(()=>++reads==1?Task.FromException<Gpu>(new IOException()):Task.FromResult(installed));
        if(reads!=2||!recovered.Contains("драйвер NVIDIA 621.47")||
           !Observe(()=>Task.FromResult(Identify([nv]))).Contains("установлен 621.40")||
           !Observe(()=>Task.FromResult(Identify([absent]))).Contains("драйвер NVIDIA не установлен")||
           !Observe(()=>Task.FromResult(installed with{PNPDeviceID=pci+"2"})).Contains("не удалось подтвердить")||
           !Observe(()=>Task.FromResult(installed with{Name="GeForce RTX 4090"})).Contains("не удалось подтвердить")||
           !Observe(()=>Task.FromResult(Identify([basic,nv]))).Contains("не удалось подтвердить"))
            throw new InvalidOperationException("Game Ready version after interrupted installer");
        Console.WriteLine("PASS: Game Ready version after worker interruption, stale, absent or replaced adapter");
        Console.WriteLine("PASS: GeForce desktop PCI, driver absence, provider, repeated installation and version verification");
    }
}
