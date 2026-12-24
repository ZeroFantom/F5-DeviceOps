using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
namespace F5.Shared;

// Fixed product identities; no command or package ID is accepted from a remote request.
/// <summary>Согласует утверждённые способы обслуживания игровых клиентов и проверку версии после обновления.</summary>
public static class LauncherWorkflow {
    /// <summary>Сведения о продукте для проверки издателя, исполняемого файла и названия окна установки.</summary>
    public sealed record Product(string Key,string Name,string? WingetId,string[] Publishers,string[] ClientFiles,string[] InstallerTitles);
    /// <summary>Поддерживаемые игровые клиенты с фиксированными признаками распознавания.</summary>
    public static readonly Product[] Products=[
        new("steam","Steam","Valve.Steam",["Valve Corp.","Valve Corp","Valve Corporation"],["steam.exe"],["Steam Setup","Steam Installer","Установка Steam"]),
        new("epic","Epic Games Launcher","EpicGames.EpicGamesLauncher",["Epic Games, Inc.","Epic Games Inc."],["EpicGamesLauncher.exe"],["Epic Games Launcher Setup","Epic Games Launcher"]),
        new("riot","Riot Client",null,["Riot Games, Inc.","Riot Games Inc."],["RiotClientServices.exe"],["Riot Client","Riot Client Setup"]),
        new("battlenet","Battle.net","Blizzard.BattleNet",["Blizzard Entertainment, Inc.","Blizzard Entertainment"],["Battle.net.exe"],["Battle.net Setup","Battle.net"]),
        new("tlauncher","TLauncher",null,["TLauncher Inc.","TLauncher Inc"],["TLauncher.exe"],["TLauncher Setup","TLauncher"]),
        new("ea-app","EA app","ElectronicArts.EADesktop",["Electronic Arts Inc.","Electronic Arts Inc","Electronic Arts, Inc."],["EADesktop.exe"],["EA app","EA app Installer"]),
        new("ubisoft","Ubisoft Connect","Ubisoft.Connect",["Ubisoft Entertainment","Ubisoft Entertainment S.A.","UBISOFT ENTERTAINMENT INC."],["UbisoftConnect.exe"],["Ubisoft Connect Installer","Ubisoft Connect Setup"]),
        new("gog","GOG GALAXY","GOG.Galaxy",["GOG sp. z o.o.","GOG Sp. z o.o.","GOG  sp. z o.o","GOG sp. z o.o"],["GalaxyClient.exe"],["GOG GALAXY Setup","GOG GALAXY Installer"])
    ];
    /// <summary>Ищет продукт по ключу утверждённого каталога или возвращает null.</summary>
    public static Product? Find(string? key)=>Products.SingleOrDefault(x=>x.Key==key);
    /// <summary>Извлекает продукт из имени задания обновления лаунчера и проверяет его по каталогу.</summary>
    public static Product? FromKind(string? kind)=>kind?.StartsWith("update-launcher-",StringComparison.Ordinal)==true?Find(kind[16..]):null;
    /// <summary>Максимальное число попыток штатного обновления через интерфейс клиента.</summary>
    public const int UiAttempts=3;
    // A profile is local, administrator-provisioned approval, not a payload from Web or an account login.
    /// <summary>Локально утверждённая конфигурация клиента с параметрами установки и разрешёнными способами обновления.</summary>
    public sealed record Profile(string Key,string ClientPath,string PackageSha256,string? TargetVersion,string? WindowTitle,string? UpdateButton,bool AllowCli,bool AllowUi,bool AllowReinstall,string? TargetClientVersion=null,string PackageType="exe",long? PackageBytes=null);
    // Never use generic Update buttons or any authentication controls.
    /// <summary>Распознаёт только однозначные подписи кнопки обновления клиента.</summary>
    public static bool ClientButton(string? text)=>text is "Restart and Update" or "Update client" or "Update launcher" or "Перезапустить и обновить" or "Обновить клиент" or "Обновить лаунчер";
    /// <summary>Проверяет путь клиента, разрешения способов обновления, идентичность пакета и параметры интерфейса.</summary>
    public static bool Valid(Profile? p)=>p!=null&&Find(p.Key) is {} product&&LauncherLocation.ClientPath(p.ClientPath)&&product.ClientFiles.Contains(p.ClientPath.Split('\\').Last(),StringComparer.OrdinalIgnoreCase)&&CentralAssets.HashValid(p.PackageSha256)&&
        (!p.AllowCli||(product.WingetId!=null&&GameManifestIdentity.Token(p.TargetVersion,64)))&&
        (!p.AllowUi||p.WindowTitle is {Length:>0 and <=120}&&p.WindowTitle==product.Name&&ClientButton(p.UpdateButton))&&
        (p.PackageBytes is null or >0 and <=CentralAssets.MaxPackage)&&(p.AllowCli||p.AllowUi||p.AllowReinstall)&&p.PackageType is ("exe" or "msi")&&
        (p.TargetClientVersion==null||p.TargetClientVersion.Length is >0 and <=128&&!p.TargetClientVersion.Any(char.IsControl));
    /// <summary>Исход отдельного этапа обновления, определяющий допустимость перехода к следующему способу.</summary>
    public enum Result
    {
        /// <summary>Способ обслуживания недоступен для этого лаунчера.</summary>
        Unavailable,
        /// <summary>Попытка не изменила установку, можно перейти к следующему способу.</summary>
        CleanNoChange,
        /// <summary>Установлено обновление игрового клиента.</summary>
        Updated,
        /// <summary>Клиент уже соответствует требуемой версии.</summary>
        Current,
        /// <summary>Клиент переустановлен из проверенного пакета.</summary>
        Reinstalled,
        /// <summary>Исход действия неизвестен, автоматическое продолжение небезопасно.</summary>
        Uncertain
    }
    /// <summary>Последовательно пробует CLI, интерфейс клиента и переустановку. При успехе или неопределённом результате останавливается.</summary>
    public static async Task<Result> Execute(Func<Task<Result>> cli,Func<int,Task<Result>> ui,Func<Task<Result>> reinstall,Action<string> progress){
        progress("CLI: проверка штатного метода");
        var result=await cli();
        if(result is Result.Updated or Result.Current or Result.Uncertain)return result;
        for(int i=1;i<=UiAttempts;i++){
            progress($"FlaUI: попытка {i}/{UiAttempts}, без авторизации");
            result=await ui(i);
            if(result is Result.Updated or Result.Current or Result.Uncertain)return result;
            if(result==Result.Unavailable)break; // no approved UI adapter; do not pretend to have tried three times
        }
        progress("Переустановка: проверенный пакет, без удаления профилей и игр");
        return await reinstall();
    }
    /// <summary>Формирует путь к локальному профилю только для известного ключа продукта.</summary>
    public static string ProfilePath(string root,string key)=>Path.Combine(root,"launcher-profiles",(Find(key)??throw new InvalidDataException("Unknown launcher")).Key+".json");
    /// <summary>Проверяет локальный профиль и тип диска клиента, возвращает профиль вместе с отпечатком прочитанных данных.</summary>
    public static (Profile Profile,string Digest) ReadProfile(string root,string key){
        var path=ProfilePath(root,key);
        RequireOrdinaryFile(path);
        using var f=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(f.Length is <=0 or >16384)throw new InvalidDataException("Недопустимый размер профиля лаунчера.");
        using var ms=new MemoryStream();f.CopyTo(ms);if(ms.Length>16384)throw new InvalidDataException("Profile too large");
        var data=ms.ToArray();
        var profile=System.Text.Json.JsonSerializer.Deserialize<Profile>(data,new System.Text.Json.JsonSerializerOptions{PropertyNameCaseInsensitive=true});
        if(!Valid(profile)||profile!.Key!=key)throw new InvalidDataException("Профиль лаунчера не утверждён или некорректен.");
        if(new DriveInfo(profile.ClientPath[..3]).DriveType!=DriveType.Fixed)
            throw new InvalidDataException("Профиль лаунчера требует фиксированного тома C: или D:.");
        return (profile,Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data)));
    }
    /// <summary>Требует существования файла по полному пути без точек повторного анализа в цепочке каталогов.</summary>
    public static void RequireOrdinaryFile(string path){
        if(!File.Exists(path)||!string.Equals(Path.GetFullPath(path),path,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Файл не подтверждён.");
        for(string? p=path;p!=null;p=Path.GetDirectoryName(p))
            if((File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("Ссылки в пути не допускаются.");
    }
    /// <summary>Строит путь локального пакета из утверждённого отпечатка и типа установщика.</summary>
    public static string ApprovedPackage(string root,Profile p)=>Path.Combine(root,"launcher-profiles","packages",p.PackageSha256.ToUpperInvariant()+"."+p.PackageType);
    // Current Windows clients publish a win64 manifest. Do not compare the
    // bootstrap EXE's product version or a stale win32 manifest to the active build.
    /// <summary>Читает десятизначный номер сборки Steam из манифеста установленного клиента, предпочитая вариант win64.</summary>
    public static string? SteamBuild(string client){
        var folder=Path.Combine(Path.GetDirectoryName(client)!,"package");
        var manifest=Path.Combine(folder,"steam_client_win64.installed");
        if(!File.Exists(manifest))manifest=Path.Combine(folder,"steam_client_win32.installed");
        RequireOrdinaryFile(manifest);
        using var file=new FileStream(manifest,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(file.Length is <=0 or >1024*1024)return null;
        using var reader=new StreamReader(file);
        var m=System.Text.RegularExpressions.Regex.Match(reader.ReadToEnd(),@"""version""\s+""([0-9]{10})""",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase,TimeSpan.FromSeconds(1));
        return m.Success?m.Groups[1].Value:null;
    }
    /// <summary>Получает версию установленного клиента. Для оболочки TLauncher возвращает null.</summary>
    public static string? VersionOf(Profile profile){
        RequireOrdinaryFile(profile.ClientPath);
        if(profile.Key=="steam")return SteamBuild(profile.ClientPath);
        // TLauncher wrapper metadata is not a verified Java-client version.
        if(profile.Key=="tlauncher")return null;
        var version=System.Diagnostics.FileVersionInfo.GetVersionInfo(profile.ClientPath).ProductVersion?.Trim();
        return version is {Length:>0 and <=256}?version:null;
    }
    /// <summary>Итог обслуживания с версией до запуска и доступной версией после него.</summary>
    public sealed record ExecutionResult(string State,string Before,string? After);
    /// <summary>Определяет итоговые состояния, при которых обслуживание клиента завершилось успешно.</summary>
    public static bool TerminalSuccess(string state)=>state is "Updated" or "Current" or "Reinstalled";
    // Positive means after is newer; null means that ordering is not established.
    /// <summary>Сравнивает итоговую версию с исходной по правилам продукта. Положительное число означает рост, null означает неизвестный порядок.</summary>
    public static int? CompareVersions(string key,string before,string after){
        if(key=="steam")return before.Length==10&&after.Length==10&&before.All(char.IsAsciiDigit)&&after.All(char.IsAsciiDigit)
            ?string.CompareOrdinal(after,before):null;
        if(key=="epic"){
            // Epic ProductVersion may include a numeric changelist and release channel.
            // Compare only two builds with the same channel and version format.
            static System.Text.RegularExpressions.Match Build(string v)=>System.Text.RegularExpressions.Regex.Match(
                v,@"\A([0-9]{1,6}(?:\.[0-9]{1,6}){2,3})-([0-9]{1,10})(\+\+\+Portal\+Release-Live)?\z");
            var x=Build(before);var y=Build(after);
            if(x.Success&&y.Success&&x.Groups[3].Value==y.Groups[3].Value){
                var order=Version.Parse(y.Groups[1].Value).CompareTo(Version.Parse(x.Groups[1].Value));
                return order!=0?order:string.CompareOrdinal(y.Groups[2].Value.PadLeft(10,'0'),x.Groups[2].Value.PadLeft(10,'0'));
            }
        }
        return Version.TryParse(before,out var a)&&Version.TryParse(after,out var b)?b.CompareTo(a):null;
    }
    /// <summary>Подтверждает рост версии только при установленном порядке сравнения сборок.</summary>
    public static bool Increased(string key,string before,string after)=>CompareVersions(key,before,after)>0;
    /// <summary>Проверяет точное совпадение с заданной целевой версией, если она указана в профиле.</summary>
    public static bool MatchesTarget(Profile profile,string version)=>profile.TargetClientVersion==null||
        string.Equals(profile.TargetClientVersion,version,StringComparison.Ordinal);
    /// <summary>Требует одновременно роста версии и соблюдения целевой версии из профиля.</summary>
    public static bool ConfirmedIncrease(Profile profile,string before,string after)=>Increased(profile.Key,before,after)&&MatchesTarget(profile,after);
    /// <summary>Проверяет допустимость профилей, сравнение версий и условия подтверждения результата.</summary>
    public static void SelfTest(){
        if(Products.Length!=8||Products.Select(x=>x.Key).Distinct().Count()!=8||FromKind("update-launcher-epic")?.Key!="epic"||
            FromKind("update-launcher-unknown")!=null||ClientButton("Update")||ClientButton("Sign in")||!ClientButton("Restart and Update")||
            !LauncherLocation.ClientPath(@"C:\Program Files\Epic\launcher.exe")||!LauncherLocation.ClientPath(@"D:\Steam\steam.exe")||
            new[]{@"E:\Games\steam.exe",@"\\nas\Steam\steam.exe",@"C:\a\..\steam.exe",@"D:\a/..\steam.exe",@"D:\a\NUL\steam.exe",
                @"D:\Games\steam.exe:extra.exe",@"D:steam.exe"}.Any(LauncherLocation.ClientPath))throw new Exception("Launcher identity");
        var request=new PackageRequest("",new string('A',64),1024);
        if(!request.IsLauncherPackage("update-launcher-steam")||request.IsLauncherPackage(CommandId.UpdateGhub)||
            (request with {Size=0}).IsLauncherPackage("update-launcher-steam")||
            (request with {Sha256="../bad"}).IsLauncherPackage("update-launcher-steam"))throw new Exception("Launcher NAS policy");
        var profile=new Profile("steam",@"C:\Steam\steam.exe",new string('A',64),null,null,null,false,false,true,"1760000001");
        if(!Valid(profile with{ClientPath=@"D:\Лаунчеры\Steam\steam.exe"})||
           Valid(profile with{ClientPath=@"D:\Games\Steam\steamcmd.exe"})||
           Valid(profile with{ClientPath=@"D:\Games\..\steam.exe"}))throw new Exception("Launcher profile path");
        if(CompareVersions("steam","1760000000","1760000001") is not >0||
           CompareVersions("steam","1760000001","1760000000") is not <0||
           CompareVersions("steam","bad","1760000001")!=null||
           CompareVersions("epic","1.2.3","1.2.4") is not >0||
           CompareVersions("epic","17.1.1-9+++Portal+Release-Live","17.1.1-10+++Portal+Release-Live") is not >0||
           CompareVersions("epic","17.1.1-9","17.1.1-10+++Portal+Release-Live")!=null||
           !ConfirmedIncrease(profile,"1760000000","1760000001")||
           ConfirmedIncrease(profile,"1760000000","1760000002")||
           ConfirmedIncrease(profile,"1760000001","1760000000")||
           !ConfirmedIncrease(profile with{TargetClientVersion=null},"1760000000","1760000002"))
            throw new Exception("Launcher version ordering or approved target");
        var temp=Directory.CreateTempSubdirectory("F5-steam-build-");
        try{
            var pkg=temp.CreateSubdirectory("package");
            var client=Path.Combine(temp.FullName,"steam.exe");
            File.WriteAllText(Path.Combine(pkg.FullName,"steam_client_win32.installed"),"\"version\" \"1760000000\"");
            if(SteamBuild(client)!="1760000000")throw new Exception("Legacy Steam client build");
            var modern=Path.Combine(pkg.FullName,"steam_client_win64.installed");
            File.WriteAllText(modern,"\"version\" \"1790000000\"");
            if(SteamBuild(client)!="1790000000")throw new Exception("Current Steam client build");
            File.WriteAllText(modern,"\"version\" \"invalid\"");
            if(SteamBuild(client)!=null)throw new Exception("Stale Steam build fallback");
        }finally{temp.Delete(true);}
        int attempts=0,reinstalls=0;
        var result=Execute(()=>Task.FromResult(Result.Unavailable),_=>{attempts++;return Task.FromResult(Result.CleanNoChange);},()=>{reinstalls++;return Task.FromResult(Result.Updated);},_=>{}).GetAwaiter().GetResult();
        if(result!=Result.Updated||attempts!=3||reinstalls!=1)throw new Exception("Launcher fallback sequence");
        attempts=0;reinstalls=0;
        result=Execute(()=>Task.FromResult(Result.Unavailable),_=>{attempts++;return Task.FromResult(Result.Uncertain);},()=>{reinstalls++;return Task.FromResult(Result.Updated);},_=>{}).GetAwaiter().GetResult();
        if(result!=Result.Uncertain||attempts!=1||reinstalls!=0)throw new Exception("Uncertain operation must stop");
        attempts=0;reinstalls=0;
        result=Execute(()=>Task.FromResult(Result.Current),_=>{attempts++;return Task.FromResult(Result.CleanNoChange);},()=>{reinstalls++;return Task.FromResult(Result.Updated);},_=>{}).GetAwaiter().GetResult();
        if(result!=Result.Current||attempts!=0||reinstalls!=0)throw new Exception("No reinstall for confirmed current client");
        var sha=new string('A',64);var id=Guid.NewGuid().ToString("N");
        if(InstallerProtocol.Valid(new(id,"update-launcher-epic",sha,DateTimeOffset.UtcNow))||
            !InstallerProtocol.Valid(new(id,"update-launcher-epic",sha,DateTimeOffset.UtcNow,sha,"1.2.3"))||
            !MaintenanceJobs.Valid("update-launcher-gog",null)||MaintenanceJobs.Valid("update-launcher-unknown",null))
            throw new Exception("Launcher protocol or command validation");

    }
}
