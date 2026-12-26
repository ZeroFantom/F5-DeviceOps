using Microsoft.Win32;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Text.Json;
using F5.Shared;
static partial class SoftwareInventory {
    record App(string Name,string? Version);
    static string? FileVersion(string path){try{return File.Exists(path)?Short(FileVersionInfo.GetVersionInfo(path).ProductVersion):null;}catch{return null;}}
    static bool AccessError(Exception e)=>e is UnauthorizedAccessException or IOException or System.Security.SecurityException;
    static App[] Apps(){
        var result=new List<App>();
        foreach(var view in new[]{RegistryView.Registry64,RegistryView.Registry32}){
            using var hive=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,view);
            using var k=hive.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
            if(k==null)continue;
            foreach(var n in k.GetSubKeyNames().Take(10000)){
                try{
                    using var entry=k.OpenSubKey(n);
                    if(entry?.GetValue("DisplayName") is string name)result.Add(new(name,Short(entry.GetValue("DisplayVersion") as string)));
                }catch(Exception e) when(AccessError(e)){/* A private or disappearing subkey must not abort the collection. */}
            }
        }
        return result.ToArray();
    }
    sealed class LightingPackages {
        public Version? Msi {get;private set;}
        public Version? Fury {get;private set;}
        public void Add(string name){
            var parts=name.Split('_');
            if(parts.Length!=5||parts[2].Length==0||parts[3].Length!=0)return;
            bool msi=parts[0].Equals("9426MICRO-STARINTERNATION.MSICenter",StringComparison.OrdinalIgnoreCase)&&parts[4]=="kzh8wxbdkxb8p";
            bool fury=parts[0].Equals("KingstonTechnologyCompany.FURYCTRL",StringComparison.OrdinalIgnoreCase)&&parts[4]=="5myjd26we8sq4";
            if(!msi&&!fury)return;
            if(!Regex.IsMatch(parts[1],@"\A[0-9]{1,5}(?:\.[0-9]{1,5}){3}\z")||!Version.TryParse(parts[1],out var v)||
                v.Major>65535||v.Minor>65535||v.Build>65535||v.Revision>65535)return;
            if(msi&&(Msi==null||v>Msi))Msi=v;
            if(fury&&(Fury==null||v>Fury))Fury=v;
        }
    }
    static LightingPackages RegisteredLighting(){
        // Loaded users' registered packages only. Do not equate an SDK service
        // or a provisioned installer with an installed Microsoft Store application.
        var result=new LightingPackages();
        if(!OperatingSystem.IsWindows())return result;
        try{
            using var users=RegistryKey.OpenBaseKey(RegistryHive.Users,RegistryView.Registry64);
            foreach(var sid in users.GetSubKeyNames().Where(n=>Regex.IsMatch(n,@"\AS-1-5-21-(?:\d+-){3}\d+_Classes\z")).Take(64)){
                try{
                    using var packages=users.OpenSubKey(sid+@"\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages");
                    if(packages==null)continue;
                    foreach(var name in packages.GetSubKeyNames().Take(10000))result.Add(name);
                }catch(Exception e) when(AccessError(e)){}
            }
        }catch(Exception e) when(AccessError(e)){}
        return result;
    }
    static InstalledComponent StoreApp(InstalledComponent app,Version? version,string product)=>version==null?app:
        app with{State="installed",Version=version.ToString(),Evidence=$"Microsoft Store · пакет {product} зарегистрирован в Windows"};
    static InstalledComponent ManagedOpenRgb(InstalledComponent other,Func<bool> verified){
        // The managed executable reports 0.0.0.0. Only a verified F5 package can use its folder version.
        if(other.State!="not-detected"||!verified())return other;
        var match=Regex.Match(Path.GetFileName(OpenRgbMachine.Folder),@"\AOpenRGB-([0-9]+(?:\.[0-9]+){1,3})-x64\z");
        return other with{State="installed",Version=match.Success?match.Groups[1].Value:null,Evidence="Проверенный пакет F5 · OpenRGB"};
    }
    static bool Running(params string[] names){foreach(var n in names){var ps=Process.GetProcessesByName(n);try{if(ps.Length>0)return true;}finally{foreach(var p in ps)p.Dispose();}}return false;}
    static InstalledComponent Component(App[] apps,string key,string[] names,string[] files,string? activity=null){var a=apps.FirstOrDefault(x=>names.Any(n=>SoftwareStatus.MatchesRegistryName(x.Name,n)));var f=files.FirstOrDefault(File.Exists);return new(key,a!=null||f!=null?"installed":"not-detected",a?.Version??(f==null?null:FileVersion(f)),null,activity,a!=null?"Реестр Windows":f!=null?"Исполняемый файл":"Стандартные места установки");}
    internal static void SelfTest(){
        var packages=new LightingPackages();
        packages.Add("9426MICRO-STARINTERNATION.MSICenter_2.1.1.0_x64__other");
        packages.Add("KingstonTechnologyCompany.FURYCTRL_2.0.66.0_neutral__other");
        packages.Add("KingstonTechnologyCompany.FURYCTRLTools_2.0.66.0_neutral__5myjd26we8sq4");
        packages.Add("KingstonTechnologyCompany.FURYCTRL_2.0.66_neutral__5myjd26we8sq4");
        packages.Add("KingstonTechnologyCompany.FURYCTRL_2.0.65536.0_neutral__5myjd26we8sq4");
        packages.Add("KingstonTechnologyCompany.FURYCTRL_2.0.66.0_neutral_language-ru_5myjd26we8sq4");
        var running=Component([],"fury-ctrl",[],[],"Процесс обнаружен");
        if(packages.Msi!=null||packages.Fury!=null||StoreApp(running,packages.Fury,"FURY CTRL").State!="not-detected")
            throw new InvalidOperationException("Unverified lighting package identity");
        packages.Add("9426MICRO-STARINTERNATION.MSICenter_2.1.1.0_x64__kzh8wxbdkxb8p");
        packages.Add("KingstonTechnologyCompany.FURYCTRL_2.0.66.0_neutral__5myjd26we8sq4");
        packages.Add("KingstonTechnologyCompany.FURYCTRL_2.0.9.0_neutral__5myjd26we8sq4");
        if(packages.Msi!=new Version(2,1,1,0)||StoreApp(running,packages.Fury,"FURY CTRL") is not
            {State:"installed",Version:"2.0.66.0",Activity:"Процесс обнаружен"})
            throw new InvalidOperationException("Lighting Store package versions");
        var missing=Component([],"openrgb",[],[]);
        var standalone=Component([new App("OpenRGB","0.9")],"openrgb",["OpenRGB"],[]);
        if(ManagedOpenRgb(missing,()=>false)!=missing||ManagedOpenRgb(standalone,()=>true)!=standalone||
           ManagedOpenRgb(missing,()=>true) is not {State:"installed",Version:"1.1"})
            throw new InvalidOperationException("Managed OpenRGB version and standalone precedence");
        const string libraries="""
            "libraryfolders" {
                "0" { "path" "C:\\Program Files (x86)\\Steam" }
                "1" { "path" "D:\\Игры\\MyLibrary" }
                "2" { "path" "\\\\nas\\network" }
                "3" { "path" "D:\\Games\\..\\Users" }
                "4" { "path" "D:relative" }
            }
            """;
        if(!LibraryPaths(libraries).SequenceEqual([@"C:\Program Files (x86)\Steam",@"D:\Игры\MyLibrary"]))
            throw new InvalidOperationException("Steam library path discovery");
        var root=Path.Combine(Path.GetTempPath(),"f5-inventory-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try{
            var file=Path.Combine(root,"game.exe");File.WriteAllText(file,"fixture");
            // A POSIX temp directory is not a Windows fixed drive. Exercise the same file,
            // directory and reparse-point checks on the host, plus Windows admission separately.
            bool CheckDirectory(string path)=>OperatingSystem.IsWindows()?LocalDirectory(path):OrdinaryChain(path,true);
            bool CheckFile(string path)=>OperatingSystem.IsWindows()?LocalFile(path):OrdinaryChain(path,false);
            if(!CheckDirectory(root)||!CheckFile(file)||CheckDirectory(file)||CheckFile(root)
                ||CheckFile(Path.Combine(root,"missing.exe"))||LocalFile(file+":stream")
                ||LocalFile(@"C:\Steam\steam.exe:stream")||(!OperatingSystem.IsWindows()&&LocalDirectory(root))
                ||LocalDirectory(@"\\server\share")||LocalDirectory(@"\\?\C:\Windows")
                ||LocalDirectory(@"C:relative")||LocalDirectory("relative"))
                throw new InvalidOperationException("Software inventory path policy failed");
            var link=Path.Combine(root,"redirect");
            try{Directory.CreateSymbolicLink(link,root);}
            catch(UnauthorizedAccessException){return;}
            catch(IOException){return;}
            try{
                if(CheckDirectory(link)||CheckFile(Path.Combine(link,"game.exe")))
                    throw new InvalidOperationException("Software inventory followed a reparse point");
            }finally{Directory.Delete(link);}
        }finally{Directory.Delete(root,true);}
    }
    static (string? Version,bool Flowseal) ZapretVersion(){var roots=new List<string>{Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"zapret"),@"C:\zapret",@"C:\zapret-fix",Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),"zapret")};try{using var k=Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services");foreach(var name in k?.GetSubKeyNames()??[]){if(!name.Contains("zapret",StringComparison.OrdinalIgnoreCase)&&!name.Contains("winws",StringComparison.OrdinalIgnoreCase))continue;using var service=k!.OpenSubKey(name);if(service?.GetValue("ImagePath") is not string raw)continue;var m=Regex.Match(Environment.ExpandEnvironmentVariables(raw),@"(?i)^\s*""?([A-Z]:\\[^""\r\n]*?winws(?:2)?\.exe)");if(m.Success){var d=Path.GetDirectoryName(m.Groups[1].Value);if(d!=null){roots.Add(d);if(Path.GetDirectoryName(d) is {} parent)roots.Add(parent);}}}}catch{}foreach(var d in roots.Distinct()){try{var f=Path.Combine(d,"version.txt");if(File.Exists(f)&&new FileInfo(f).Length<=1024)return (Short(File.ReadAllText(f)),File.Exists(Path.Combine(d,"general.bat"))&&Directory.Exists(Path.Combine(d,"lists")));}catch{}}return (null,false);}
    public static async Task<PcSoftware> Collect(){
        var apps=Apps();
        var packages=RegisteredLighting();
        var pf=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var gh=Component(apps,"ghub",["Logitech G HUB","LGHUB","Logitech GHub","Logitech G Hub Software"],[Path.Combine(pf,"LGHUB","lghub.exe"),Path.Combine(pf,"LGHUB","lghub_agent.exe"),Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),"LGHUB","lghub.exe")]);
        var msi=Component(apps,"msi",["MSI Center"],[Path.Combine(pf,"MSI","MSI Center","MSI Center.exe")]);
        msi=StoreApp(msi,packages.Msi,"MSI Center");
        if(msi.State=="not-detected"&&(apps.Any(a=>a.Name.Equals("MSI Center SDK",StringComparison.OrdinalIgnoreCase))||File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),"MSI","MSI Center","MSI.CentralServer.exe"))))msi=msi with{State="unknown",Evidence="Обнаружен MSI Center SDK / CentralServer; наличие приложения Store/UWP не подтверждено"};var warp=Component(apps,"warp",["Cloudflare WARP","Cloudflare One Client"],[Path.Combine(pf,"Cloudflare","Cloudflare WARP","warp-cli.exe")],Running("warp-svc")?"Служба запущена; туннель не проверен":"Служба не обнаружена");var fix=Component(apps,"fixnet",["Fixnet","FixNet"],[Path.Combine(pf,"Fixnet","Fixnet.exe")],Running("fixnet")?"Процесс запущен":"Процесс не обнаружен");var (zv,flowseal)=ZapretVersion();var zr=Running("winws","winws2");var z=Component(apps,"zapret",["zapret"],[],zr?"winws запущен":"winws не обнаружен");if(zv!=null||zr)z=z with{State="installed",Version=zv??z.Version,Evidence=zv!=null?(flowseal?"version.txt / структура Flowseal":"version.txt / сборка не определена"):"Процесс winws; сборка не определена"};if(warp.State=="installed"&&!zr&&!Running("fixnet"))warp=warp with{Activity=warp.Activity+"; Zapret/Fixnet не обнаружены — проверьте доступность Cloudflare"};var nv=Component(apps,"nvidia",["NVIDIA Graphics Driver"],[]);try{var info=await VendorUpdates.InspectDriver();nv=nv with{State=info.Current==null?"not-detected":"installed",Version=info.Current,Available=info.Latest,Evidence="Официальный каталог NVIDIA / "+info.Model};}catch{nv=nv with{Evidence="Каталог NVIDIA недоступен или GPU не поддерживается; "+nv.Evidence};}var nvapp=Component(apps,"nvidia-app",["NVIDIA App"],[Path.Combine(pf,"NVIDIA Corporation","NVIDIA App","CEF","NVIDIA App.exe")]);var signal=Component(apps,"signalrgb",["SignalRGB","Signal RGB"],[],Running("SignalRgb","SignalRgbLauncher")?"Процесс обнаружен; управление RGB не проверено":"Известный процесс не обнаружен");
        var fury=Component(apps,"fury-ctrl",["Kingston FURY CTRL","FURY CTRL"],[],Running("FURY CTRL","Kingston FURY CTRL","FURYCTRL")?"Процесс обнаружен; управление RGB не проверено":"Известный процесс не обнаружен");
        fury=StoreApp(fury,packages.Fury,"Kingston FURY CTRL");
        var openrgb=Component(apps,"openrgb",["OpenRGB"],[Path.Combine(pf,"OpenRGB","OpenRGB.exe")],Running("OpenRGB")?"Процесс обнаружен":"Известный процесс не обнаружен");
        openrgb=ManagedOpenRgb(openrgb,OpenRgbMachine.Installed);
        var games=Games().ToList();if(apps.Any(a=>a.Name.Equals("Roblox Player",StringComparison.OrdinalIgnoreCase)||a.Name.StartsWith("Roblox Player for ",StringComparison.OrdinalIgnoreCase)))games.Insert(0,new InstalledGame("Roblox","Машинный реестр (кандидат)",null,Evidence:"unknown"));var launchers=LauncherInventory.Collect();
        // Keep separate VODKA copies on the same drive. The UI must reject ambiguous paths.
        foreach(var installation in LocalGameFiles.Find()){
            var drive=DriveLabel(installation.Launcher);
            games.Insert(0,new InstalledGame("VODKA","Локальная папка (кандидат)",drive,Evidence:"files"));
            if(installation.Game!=null)games.Insert(0,new InstalledGame("Grand Theft Auto VI (VODKA)","VODKA",drive,Evidence:"files"));
        }
        return new(DateTimeOffset.UtcNow,[nv,gh,msi,z,warp,fix,nvapp,signal,fury,openrgb],games.Take(1000).ToArray(),["Игры: регистрация Steam/Epic, неполные установки, файлы и папки в известных библиотеках фиксированных дисков. Лицензия и целостность не проверялись; поиск ограничен, отсутствие записи не доказывает отсутствие игры.","MSI Center: учитываются зарегистрированные пакеты вошедших пользователей и обычные установки. Один SDK не подтверждает наличие приложения.","WARP: наличие службы не подтверждает подключение.","Для SignalRGB и FURY CTRL проверяется машинный реестр. Для FURY CTRL также учитываются зарегистрированные пакеты Microsoft Store вошедших пользователей."],launchers.Where(x=>!SoftwareStatus.IsAdditionalLauncher(x.Key)).ToArray(),launchers.Where(x=>SoftwareStatus.IsAdditionalLauncher(x.Key)).ToArray(),AntiCheatInventory.Collect());
    }
}
