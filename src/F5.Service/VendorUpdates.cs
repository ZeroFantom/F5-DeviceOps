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
    record Gpu(string Name, string PNPDeviceID, string? DriverVersion);
    record Driver(string Model,string HardwareId,Version Current,Version Latest,Uri Url);
    static VendorUpdates(){Http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) F5DeviceOps/"+ReleaseVersion.Current);}
    static void CheckUri(Uri u,string[] hosts) {
        if(!u.IsAbsoluteUri||u.Scheme!="https"||!u.IsDefaultPort||u.UserInfo.Length!=0||u.Fragment.Length!=0||!hosts.Contains(u.IdnHost,StringComparer.OrdinalIgnoreCase))throw new InvalidDataException("Недопустимый адрес производителя: "+u.Host);
    }
    static async Task<HttpResponseMessage> Get(Uri u,string[] hosts,CancellationToken ct){
        for(int i=0;i<5;i++){CheckUri(u,hosts);var r=await Http.GetAsync(u,HttpCompletionOption.ResponseHeadersRead,ct);
            if((int)r.StatusCode is >=300 and <400){var next=r.Headers.Location;r.Dispose();if(next==null)throw new IOException("Redirect without location");u=new Uri(u,next);continue;}
            if(!r.IsSuccessStatusCode){var code=r.StatusCode;r.Dispose();throw new IOException($"Производитель: HTTP {(int)code}");}return r;
        }throw new IOException("Слишком много перенаправлений.");
    }
    static Task<string> Text(string url,string[] hosts,CancellationToken cancel)=>
        JobCancellation.Download(TimeSpan.FromSeconds(45),cancel,async ct=>{
            using var r=await Get(new Uri(url),hosts,ct);if(r.Content.Headers.ContentLength>8*1024*1024)throw new IOException("Каталог слишком большой");using var stream=await r.Content.ReadAsStreamAsync(ct);using var mem=new MemoryStream();var b=new byte[32768];int n;while((n=await stream.ReadAsync(b,ct))>0){if(mem.Length+n>8*1024*1024)throw new IOException("Каталог слишком большой");mem.Write(b,0,n);}return System.Text.Encoding.UTF8.GetString(mem.ToArray());
        });
    static async Task<Gpu> Detect(){
        var si=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"WindowsPowerShell","v1.0","powershell.exe")){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
        foreach(var a in new[]{"-NoProfile","-NonInteractive","-Command","$ErrorActionPreference='Stop'; [Console]::OutputEncoding=[Text.Encoding]::UTF8; ConvertTo-Json -Compress -InputObject @(Get-CimInstance Win32_VideoController | Where-Object {$_.PNPDeviceID -like 'PCI\\VEN_10DE&DEV_*'} | Select-Object Name,PNPDeviceID,DriverVersion)"})si.ArgumentList.Add(a);
        using var p=Process.Start(si)??throw new IOException("Не удалось определить GPU");var o=p.StandardOutput.ReadToEndAsync();var e=p.StandardError.ReadToEndAsync();using var ct=new CancellationTokenSource(TimeSpan.FromSeconds(30));try{await p.WaitForExitAsync(ct.Token);}catch(OperationCanceledException){p.Kill();throw new IOException("Тайм-аут CIM");}
        var output=await o;_ = await e;if(p.ExitCode!=0)throw new IOException("Ошибка CIM GPU");
        var g=JsonSerializer.Deserialize<Gpu[]>(output,new JsonSerializerOptions{PropertyNameCaseInsensitive=true})??[];
        if(g.Length!=1)throw new InvalidOperationException($"Ожидалась одна NVIDIA GPU, обнаружено {g.Length}. Автоподбор остановлен.");
        if(!Regex.IsMatch(g[0].PNPDeviceID??"",@"^PCI\\VEN_10DE&DEV_[0-9A-F]{4}(&|\\)",RegexOptions.IgnoreCase))throw new InvalidDataException("Нет PCI ID NVIDIA");return g[0];
    }
    static Version Installed(Gpu g){if(!Version.TryParse(g.DriverVersion,out var v)||v.Build<0||v.Revision<0||v.Revision>9999)throw new InvalidDataException("Не определена установленная версия NVIDIA");int number=(v.Build%10)*10000+v.Revision;if(number<10000)throw new InvalidDataException("Неизвестный формат версии NVIDIA");return new Version(number/100,number%100);}
    static string Normalize(string s)=>Regex.Replace(Regex.Replace(s.Trim(),@"^NVIDIA\s+","",RegexOptions.IgnoreCase),@"\s+"," ").ToUpperInvariant();
    static async Task<Driver> Resolve(Action<string> progress,CancellationToken cancel=default){
        cancel.ThrowIfCancellationRequested();
        progress("Определение видеокарты и версии Windows");
        if(RuntimeInformation.OSArchitecture!=Architecture.X64||!OperatingSystem.IsWindowsVersionAtLeast(10,0,17763))throw new PlatformNotSupportedException("Только Windows 10/11 x64 (1809+)");
        var g=await Detect();cancel.ThrowIfCancellationRequested();var name=Normalize(g.Name);var current=Installed(g);
        if(!name.StartsWith("GEFORCE ")||name.Contains("LAPTOP")||name.Contains("NOTEBOOK")||Regex.IsMatch(name,@"\dM$"))throw new InvalidOperationException("Автоподбор этой версии ограничен настольными GeForce; модель: "+g.Name);
        progress($"{g.Name} · установлен {current} · поиск Game Ready WHQL");
        var doc=XDocument.Parse(await Text("https://www.nvidia.com/Download/API/lookupValueSearch.aspx?TypeID=3",NvidiaHosts,cancel));
        string? Value(XElement x,string field)=>x.Elements().FirstOrDefault(y=>y.Name.LocalName==field)?.Value??x.Attributes().FirstOrDefault(y=>y.Name.LocalName==field)?.Value;
        var matches=doc.Descendants().Where(x=>x.Name.LocalName=="LookupValue"&&Normalize(Value(x,"Name")??"")==name).Select(x=>(Series:Value(x,"ParentID"),Product:Value(x,"Value"))).Distinct().ToArray();
        if(matches.Length!=1||!int.TryParse(matches[0].Series,out var sid)||sid<=0||!int.TryParse(matches[0].Product,out var pid)||pid<=0)throw new InvalidDataException("Нет однозначного совпадения в каталоге NVIDIA: "+g.Name);
        int os=Environment.OSVersion.Version.Build>=22000?135:57;
        var endpoint=$"https://gfwsl.geforce.com/services_toolkit/services/com/nvidia/services/AjaxDriverService.php?func=DriverManualLookup&psid={sid}&pfid={pid}&osID={os}&languageCode=1033&beta=0&isWHQL=1&dch=1&dtcid=1&sort1=0&numberOfResults=1";
        using var json=JsonDocument.Parse(await Text(endpoint,NvidiaHosts,cancel));var root=json.RootElement;
        if(root.GetProperty("Success").ToString()!="1"||root.GetProperty("IDS").GetArrayLength()!=1)throw new InvalidDataException("Каталог не вернул единственный драйвер");
        var d=root.GetProperty("IDS")[0].GetProperty("downloadInfo");string S(string k)=>d.GetProperty(k).ToString();
        if(S("IsDC")!="1"||S("IsCRD")!="0"||S("DownloadTypeID")!="1"||S("IsBeta")!="0"||S("IsWHQL")!="1"||S("IsActive")!="1"||S("Is64Bit")!="1")throw new InvalidDataException("Драйвер не прошёл фильтр WHQL/x64");
        if(!Regex.IsMatch(S("Version"),@"^\d{3}\.\d{2}$")||!Version.TryParse(S("Version"),out var latest))throw new InvalidDataException("Неизвестная версия из каталога");
        var uri=new Uri(S("DownloadURL"));CheckUri(uri,NvidiaHosts);
        if(!CentralAssets.AllowedUrl("update-nvidia-driver",uri))throw new InvalidDataException("Каталог NVIDIA вернул неподдерживаемый тип пакета.");
        // Require an explicit desktop Game Ready package, not Studio/notebook/enterprise.
        if(!Regex.IsMatch(uri.AbsolutePath,@"/Windows/\d{3}\.\d{2}/\d{3}\.\d{2}-desktop-(?:win10-win11|win10|win11)-64bit-(?:international|english)-dch-whql\.exe$",RegexOptions.IgnoreCase)||!Path.GetFileName(uri.AbsolutePath).StartsWith(S("Version")+"-",StringComparison.Ordinal))throw new InvalidDataException("Неожиданный тип пакета NVIDIA; установка отменена");
        if(os==135&&!uri.AbsolutePath.Contains("win11",StringComparison.OrdinalIgnoreCase)||os==57&&!uri.AbsolutePath.Contains("win10",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Пакет не соответствует Windows");
        return new(g.Name,g.PNPDeviceID,current,latest,uri);
    }
    internal static async Task<(string Model,string Current,string Latest)> InspectDriver(){var d=await Resolve(_=>{});return (d.Model,Display(d.Current),Display(d.Latest));}
    static string Display(Version v)=>$"{v.Major}.{v.Minor:D2}";
    static Version? ParseAppVersion(string? value){
        if(value==null)return null;
        var match=Regex.Match(value.Trim(),@"^\d{1,5}(?:\.\d{1,9}){2,3}(?=$|\s|\+|-)");
        if(!match.Success||!Version.TryParse(match.Value,out var version))return null;
        return new(version.Major,version.Minor,version.Build,Math.Max(0,version.Revision));
    }
    static Version? AppVersion(bool logi){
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
            }
        }
        // Some installations omit DisplayVersion. Only use the product executable, never an installer or helper.
        if(found.Count==0){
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
        var result=logi?VendorReleases.Logitech(await Text(VendorReleases.GHubNotes,LogitechHosts,cancel))
                       :VendorReleases.Nvidia(await Text(VendorReleases.NvidiaPage,NvidiaHosts,cancel));
        return result??throw new InvalidDataException("Не удалось подтвердить актуальную версию на сайте производителя. Установка отменена.");
    }
    static async Task<string> VerifyDriver(Driver driver){
        Version? version=null;
        for(int i=0;i<20;i++){
            if(i!=0)await Task.Delay(TimeSpan.FromSeconds(3));
            Gpu gpu;
            try{gpu=await Detect();}catch(InvalidOperationException) when(i<19){continue;}
            if(!gpu.PNPDeviceID.Equals(driver.HardwareId,StringComparison.OrdinalIgnoreCase))
                throw new IOException("Состав видеокарт изменился. Установка не подтверждена.");
            try{version=Installed(gpu);}catch(InvalidDataException) when(i<19){continue;}
            if(version>=driver.Latest)return $"{driver.Model}: {Display(driver.Current)} → {Display(version)}.";
        }
        throw new IOException($"Драйвер {Display(driver.Latest)} не подтверждён. Проверьте устройство и необходимость плановой перезагрузки.");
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
        if(!Guid.TryParseExact(jobId,"N",out _))throw new InvalidDataException("Некорректный номер задания.");
        if(RuntimeInformation.OSArchitecture!=Architecture.X64||!OperatingSystem.IsWindowsVersionAtLeast(10,0,17763))throw new PlatformNotSupportedException("Поддерживаются Windows 10/11 x64");
        Driver? driver=null;Uri url;bool logi=kind=="update-ghub";
        Version? before=null,expected=null;
        if(kind is "update-nvidia-driver" or "update-nvidia-check"){
            driver=await Resolve(progress,cancel);
            var info=$"{driver.Model} · установлен {Display(driver.Current)} · доступен {Display(driver.Latest)}";
            if(kind=="update-nvidia-check")return info+" · "+driver.Url;
            if(driver.Current>=driver.Latest)return info+". Обновление не требуется.";
            url=driver.Url;
        }else if(logi||kind=="update-nvidia-app"){
            var product=logi?"Logitech G HUB":"NVIDIA App";
            progress(product+" · проверка установленной версии и каталога производителя");
            before=AppVersion(logi);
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
            var sha=await central.Download(kind,jobId,url,file,progress,cancel:cancel);
            LauncherWorkflow.RequireOrdinaryFile(file);
            await central.FetchScenario(kind,jobId,sha,dir,progress,cancel);
            cancel.ThrowIfCancellationRequested();
            // Downloads can take longer than the interactive Worker lease. Start it only once the package is ready.
            if(driver!=null){
                var gpu=await Detect();
                if(!gpu.PNPDeviceID.Equals(driver.HardwareId,StringComparison.OrdinalIgnoreCase))throw new IOException("Состав видеокарт изменился.");
                if(Installed(gpu)>=driver.Latest)return "Драйвер уже обновлён во время загрузки.";
            }else if(AppVersion(logi)>=expected)return "Приложение уже обновлено во время загрузки.";
            using var worker=await WorkerLaunch.Prepare(job,progress,cancel);
            progress("Проверка Authenticode и запуск подписанного установщика");
            var result=await InteractiveInstall.Run(kind,jobId,sha,progress,cancel:cancel);
            progress("Проверка установленной версии");
            try{
                var check=driver!=null?await VerifyDriver(driver):await VerifyApp(logi,before,expected!);
                return check+" "+result+" SHA-256: "+sha;
            }catch(Exception e) when(e is not OutOfMemoryException){
                // Worker refreshes successful jobs. A partial installation must also replace stale inventory.
                progress("Обновление описи после неподтверждённой установки");
                try{await refreshSoftware();}catch(Exception failure) when(failure is not OutOfMemoryException){}
                throw;
            }
        }finally{if(!InteractiveInstall.HasPending(jobId)){try{Directory.Delete(dir,true);}catch{}}}
    }
    internal static void SelfTest(){
        GHubSelfTest();
        var url="https://us.download.nvidia.com/nvapp/client/11.0.9.603/x64/NVIDIA_app_v11.0.9.603_x64.exe";
        var anchor=$"<a href='{url}'>Windows</a>";
        var app=VendorReleases.Nvidia(anchor+anchor.Replace("x64","arm64"));
        if(app?.Version!=new Version(11,0,9,603)||VendorReleases.Nvidia(anchor.Replace("x64","arm64"))!=null||
            VendorReleases.Logitech("2026.8.1032158 &amp; 2026.8.1032159 Latest")?.Version!=new Version(2026,8,1032158)||
            ParseAppVersion("2026.8.1032158")!=new Version(2026,8,1032158,0)||ParseAppVersion("invalid")!=null||
            Display(Installed(new Gpu("fixture","","32.0.15.9104")))!="591.04")
            throw new InvalidOperationException("Vendor version resolution");
    }
}
