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
static class VendorUpdates {
    static readonly string[] NvidiaHosts = ["www.nvidia.com", "gfwsl.geforce.com", "us.download.nvidia.com", "international.download.nvidia.com", "download.nvidia.com"];
    static readonly string[] LogitechHosts = ["www.logitechg.com", "download01.logi.com", "download02.logi.com"];
    static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect=false, UseCookies=false }) { Timeout=Timeout.InfiniteTimeSpan };
    const long MaxPackage=2L*1024*1024*1024;
    record Gpu(string Name, string PNPDeviceID, string? DriverVersion);
    record Driver(string Model,string HardwareId,Version Current,Version Latest,Uri Url);
    static VendorUpdates(){Http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) F5DeviceOps/0.4.3");}
    static void CheckUri(Uri u,string[] hosts) {
        if(!u.IsAbsoluteUri||u.Scheme!="https"||!u.IsDefaultPort||u.UserInfo.Length!=0||u.Fragment.Length!=0||!hosts.Contains(u.IdnHost,StringComparer.OrdinalIgnoreCase))throw new InvalidDataException("Недопустимый адрес производителя: "+u.Host);
    }
    static async Task<HttpResponseMessage> Get(Uri u,string[] hosts,CancellationToken ct){
        for(int i=0;i<5;i++){CheckUri(u,hosts);var r=await Http.GetAsync(u,HttpCompletionOption.ResponseHeadersRead,ct);
            if((int)r.StatusCode is >=300 and <400){var next=r.Headers.Location;r.Dispose();if(next==null)throw new IOException("Redirect without location");u=new Uri(u,next);continue;}
            if(!r.IsSuccessStatusCode){var code=r.StatusCode;r.Dispose();throw new IOException($"Производитель: HTTP {(int)code}");}return r;
        }throw new IOException("Слишком много перенаправлений.");
    }
    static async Task<string> Text(string url,string[] hosts){using var ct=new CancellationTokenSource(TimeSpan.FromSeconds(45));using var r=await Get(new Uri(url),hosts,ct.Token);if(r.Content.Headers.ContentLength>8*1024*1024)throw new IOException("Каталог слишком большой");using var stream=await r.Content.ReadAsStreamAsync(ct.Token);using var mem=new MemoryStream();var b=new byte[32768];int n;while((n=await stream.ReadAsync(b,ct.Token))>0){if(mem.Length+n>8*1024*1024)throw new IOException("Каталог слишком большой");mem.Write(b,0,n);}return System.Text.Encoding.UTF8.GetString(mem.ToArray());}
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
    static async Task<Driver> Resolve(Action<string> progress){
        progress("Определение видеокарты и версии Windows");
        if(RuntimeInformation.OSArchitecture!=Architecture.X64||!OperatingSystem.IsWindowsVersionAtLeast(10,0,17763))throw new PlatformNotSupportedException("Только Windows 10/11 x64 (1809+)");
        var g=await Detect();var name=Normalize(g.Name);var current=Installed(g);
        if(!name.StartsWith("GEFORCE ")||name.Contains("LAPTOP")||name.Contains("NOTEBOOK")||Regex.IsMatch(name,@"\dM$"))throw new InvalidOperationException("Автоподбор этой версии ограничен настольными GeForce; модель: "+g.Name);
        progress($"{g.Name} · установлен {current} · поиск Game Ready WHQL");
        var doc=XDocument.Parse(await Text("https://www.nvidia.com/Download/API/lookupValueSearch.aspx?TypeID=3",NvidiaHosts));
        string? Value(XElement x,string field)=>x.Elements().FirstOrDefault(y=>y.Name.LocalName==field)?.Value??x.Attributes().FirstOrDefault(y=>y.Name.LocalName==field)?.Value;
        var matches=doc.Descendants().Where(x=>x.Name.LocalName=="LookupValue"&&Normalize(Value(x,"Name")??"")==name).Select(x=>(Series:Value(x,"ParentID"),Product:Value(x,"Value"))).Distinct().ToArray();
        if(matches.Length!=1||!int.TryParse(matches[0].Series,out var sid)||sid<=0||!int.TryParse(matches[0].Product,out var pid)||pid<=0)throw new InvalidDataException("Нет однозначного совпадения в каталоге NVIDIA: "+g.Name);
        int os=Environment.OSVersion.Version.Build>=22000?135:57;
        var endpoint=$"https://gfwsl.geforce.com/services_toolkit/services/com/nvidia/services/AjaxDriverService.php?func=DriverManualLookup&psid={sid}&pfid={pid}&osID={os}&languageCode=1033&beta=0&isWHQL=1&dch=1&dtcid=1&sort1=0&numberOfResults=1";
        using var json=JsonDocument.Parse(await Text(endpoint,NvidiaHosts));var root=json.RootElement;
        if(root.GetProperty("Success").ToString()!="1"||root.GetProperty("IDS").GetArrayLength()!=1)throw new InvalidDataException("Каталог не вернул единственный драйвер");
        var d=root.GetProperty("IDS")[0].GetProperty("downloadInfo");string S(string k)=>d.GetProperty(k).ToString();
        if(S("IsBeta")!="0"||S("IsWHQL")!="1"||S("IsActive")!="1"||S("Is64Bit")!="1")throw new InvalidDataException("Драйвер не прошёл фильтр WHQL/x64");
        if(!Regex.IsMatch(S("Version"),@"^\d{3}\.\d{2}$")||!Version.TryParse(S("Version"),out var latest))throw new InvalidDataException("Неизвестная версия из каталога");
        var uri=new Uri(S("DownloadURL"));CheckUri(uri,NvidiaHosts);
        // Require an explicit desktop Game Ready package, not Studio/notebook/enterprise.
        if(!Regex.IsMatch(uri.AbsolutePath,@"/Windows/\d{3}\.\d{2}/\d{3}\.\d{2}-desktop-(?:win10-win11|win10|win11)-64bit-(?:international|english)-dch-whql\.exe$",RegexOptions.IgnoreCase)||!Path.GetFileName(uri.AbsolutePath).StartsWith(S("Version")+"-",StringComparison.Ordinal))throw new InvalidDataException("Неожиданный тип пакета NVIDIA; установка отменена");
        if(os==135&&!uri.AbsolutePath.Contains("win11",StringComparison.OrdinalIgnoreCase)||os==57&&!uri.AbsolutePath.Contains("win10",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Пакет не соответствует Windows");
        return new(g.Name,g.PNPDeviceID,current,latest,uri);
    }
    internal static async Task<(string Model,string Current,string Latest)> InspectDriver(){var d=await Resolve(_=>{});return (d.Model,d.Current.ToString(),d.Latest.ToString());}
    static async Task<Uri> AppUrl(){
        var html=WebUtility.HtmlDecode(await Text("https://www.nvidia.com/en-us/software/nvidia-app/",NvidiaHosts));
        var urls=Regex.Matches(html,@"https://(?:us|international)\.download\.nvidia\.com/[^\s""'<>]+?\.exe",RegexOptions.IgnoreCase).Select(m=>m.Value).Where(u=>Regex.IsMatch(u,@"/NVIDIA[_-]app[^/]*\.exe$",RegexOptions.IgnoreCase)&&!Regex.IsMatch(u,@"arm64|aarch64|arm[_-]",RegexOptions.IgnoreCase)).Distinct().ToArray();
        if(urls.Length!=1)throw new InvalidDataException("На официальной странице NVIDIA App нет однозначной Windows x64 ссылки");return new Uri(urls[0]);
    }
    static string? AppVersion(bool logi){
        var names=logi?new[]{"Logitech G HUB","LGHUB"}:new[]{"NVIDIA App"};
        foreach(var view in new[]{RegistryView.Registry64,RegistryView.Registry32}){
            using var hive=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,view);using var uninstall=hive.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
            if(uninstall==null)continue;foreach(var key in uninstall.GetSubKeyNames()){using var entry=uninstall.OpenSubKey(key);var name=entry?.GetValue("DisplayName") as string;if(name!=null&&names.Any(n=>SoftwareStatus.MatchesRegistryName(name,n))&&entry?.GetValue("DisplayVersion") is string v&&!string.IsNullOrWhiteSpace(v))return v;}
        }return null;
    }
    internal static async Task<string> Run(string kind,string jobId,CentralClient central,Action<string> progress){
        if(RuntimeInformation.OSArchitecture!=Architecture.X64||!OperatingSystem.IsWindowsVersionAtLeast(10,0,17763))throw new PlatformNotSupportedException("Поддерживаются Windows 10/11 x64");
        Driver? driver=null;Uri url;bool logi=kind=="update-ghub";
        if(kind is "update-nvidia-driver" or "update-nvidia-check"){
            driver=await Resolve(progress);var info=$"{driver.Model} · {driver.HardwareId} · установлен {driver.Current} · доступен {driver.Latest}";
            if(kind=="update-nvidia-check")return info+" · "+driver.Url;
            if(driver.Current>=driver.Latest)return info+". Обновление не требуется (откат запрещён).";url=driver.Url;
        }else if(logi)url=new Uri("https://download01.logi.com/web/ftp/pub/techsupport/gaming/lghub_installer.exe");
        else if(kind=="update-nvidia-app"){progress("Поиск NVIDIA App на официальном сайте");url=await AppUrl();}else throw new InvalidOperationException("Unknown update");
        InteractiveInstall.RequireReady();
        var before=driver==null?AppVersion(logi):null;
        var dir=Path.Combine(Operations.Root,"packages",jobId);Directory.CreateDirectory(dir);var file=Path.Combine(dir,"installer.exe");
        try{
            var sha=await central.Download(kind,jobId,url,file,progress);
            await central.FetchScenario(kind,jobId,sha,dir,progress);
            progress("Проверка Authenticode и запуск подписанного установщика");var result=await InteractiveInstall.Run(kind,jobId,sha,progress);
            if(driver!=null){progress("Проверка установленной версии GPU");var after=await Detect();
                for(int retry=0;retry<5&&after.PNPDeviceID==driver.HardwareId&&Installed(after)<driver.Latest;retry++){
                    await Task.Delay(TimeSpan.FromSeconds(3));after=await Detect();
                }
                var version=Installed(after);if(after.PNPDeviceID!=driver.HardwareId||version<driver.Latest)throw new IOException($"Версия после установки {version}; ожидалась {driver.Latest}. Возможно требуется плановая перезагрузка. "+result);result=$"{driver.Model}: {driver.Current} → {version}. "+result;}
            else {progress("Проверка версии приложения");var after=AppVersion(logi);
                for(int retry=0;retry<5&&(after==null||after==before);retry++){
                    await Task.Delay(TimeSpan.FromSeconds(3));after=AppVersion(logi);
                }
                if(after==null)throw new IOException("Установщик завершился, но версия приложения не найдена в реестре. "+result);if(before==after)throw new IOException($"Версия приложения не изменилась ({after}); обновление не подтверждено. "+result); if(before!=null&&Version.TryParse(before,out var oldVersion)&&Version.TryParse(after,out var newVersion)&&newVersion<oldVersion)throw new IOException("Версия приложения снизилась; требуется ручная проверка."); result=$"Версия приложения: {before??"не определена"} → {after}. "+result;}
            return result+" SHA-256: "+sha;
        }finally{if(!InteractiveInstall.HasPending(jobId)){try{Directory.Delete(dir,true);}catch{}}}
    }
}
