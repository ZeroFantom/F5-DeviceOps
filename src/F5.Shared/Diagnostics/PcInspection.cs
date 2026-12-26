namespace F5.Shared;
/// <summary>Сведения об обнаружении компонента, его версии, признаках установки и расположении.</summary>
public record InstalledComponent(string Key,string State,string? Version,string? Available,string? Activity,string? Evidence,string? InstallDrive=null,string? InstallPath=null);
/// <summary>Правила проверки расположения клиента для обслуживания и отображения его пути в панели.</summary>
public static class LauncherLocation {
    /// <summary>Проверяет, поддерживает ли обслуживание указанный системный или игровой диск.</summary>
    public static bool Supported(string? drive)=>drive is "C:" or "D:";
    // Null is a legacy report; unknown/ambiguous never authorizes client maintenance.
    /// <summary>Принимает допустимые обозначения диска, включая неопределённые значения и старые отчёты без диска.</summary>
    public static bool Valid(string? value)=>(value is null or "ambiguous" or "unknown")||ObservedDrive(value);
    /// <summary>Буква наблюдаемого локального диска; не разрешение на запуск или обслуживание.</summary>
    public static bool ObservedDrive(string? value)=>value is {Length:2}&&value[0] is >= 'A' and <= 'Z'&&value[1]==':';
    // Display only. Never publish per-user directories or use this report as a command path.
    static readonly HashSet<string> SharedFolders=new(StringComparer.OrdinalIgnoreCase){
        "Program Files","Program Files (x86)","Programs","Программы","Games","Game","Игры","Launchers","Лаунчеры","SteamLibrary","Steam","Riot Games","Epic Games","Battle.net",
        "TLauncher","Electronic Arts","Ubisoft","GOG Galaxy"
    };
    // Syntax only, including when evaluated on a Linux server. The workstation
    // must independently check the live volume, every path component and publisher.
    /// <summary>Проверяет синтаксис локального пути к исполняемому файлу без обращения к файловой системе станции.</summary>
    public static bool ClientPath(string? path)=>ObservationClientPath(path)&&Supported(path![..2].ToUpperInvariant());
    /// <summary>Синтаксис наблюдаемого EXE на любом буквенном диске; требует отдельной проверки фиксированного тома и цепочки пути на станции.</summary>
    public static bool ObservationClientPath(string? path)=>
        path is {Length:>=8 and <=260}&&ObservedDrive(path[..2].ToUpperInvariant())&&path[2]=='\\'&&
        path.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)&&
        path[3..].Split('\\').All(part=>DesktopContentRules.Segment(part)&&part.Trim()==part&&
            !part.Any(ch=>char.GetUnicodeCategory(ch)==System.Globalization.UnicodeCategory.Format));
    /// <summary>Разрешает показывать путь клиента только в известных общих каталогах на указанном диске.</summary>
    public static bool PublicPath(string? drive,string? path){
        if(!Supported(drive)||path==null||!ClientPath(path)||!path.StartsWith(drive+"\\",StringComparison.OrdinalIgnoreCase))return false;
        var parts=path[3..].Split('\\');
        return parts.Length>=2&&SharedFolders.Contains(parts[0]);
    }
    /// <summary>Отбирает установленный клиент с известной версией и допустимым расположением для дальнейшей проверки.</summary>
    public static bool Candidate(InstalledComponent item)=>item.State=="installed"&&Supported(item.InstallDrive)&&
        !string.IsNullOrWhiteSpace(item.Version)&&(item.InstallPath==null||PublicPath(item.InstallDrive,item.InstallPath));
}
/// <summary>Обнаруженная игра с привязкой к лаунчеру и доступным идентификаторам продукта и сборки.</summary>
public record InstalledGame(string Name,string Launcher,string? Drive=null,string? ProductId=null,string? BuildVersion=null,string? Evidence=null);
/// <summary>Состояние локальных признаков игры; не подтверждает лицензию, целостность или готовность к запуску.</summary>
public static class GameEvidence {
    /// <summary>Разрешённые состояния нового отчёта; null сохраняет совместимость старых агентов.</summary>
    public static bool Valid(InstalledGame game)=>(game.Evidence==null||game.Drive==null||
        game.Drive is {Length:2}&&char.IsAsciiLetter(game.Drive[0])&&game.Drive[1]==':')&&(game.Evidence switch{
        null=>true,
        "manifest"=>game.Launcher is "Steam" or "Epic Games",
        "partial"=>(game.Launcher is "Steam" or "Epic Games")&&game.BuildVersion==null,
        "unknown"=>game.BuildVersion==null&&(game.ProductId==null||game.Launcher is "Steam" or "Epic Games"),
        "files" or "folder"=>game.ProductId==null&&game.BuildVersion==null,
        _=>false
    });
    /// <summary>Отбирает манифесты с прежней семантикой для существующих контуров обслуживания.</summary>
    public static bool Manifest(InstalledGame game)=>(game.Launcher is "Steam" or "Epic Games")&&(game.Evidence is null or "manifest");
    /// <summary>Не расширяет действующую область обслуживания C/D; сохраняет прежний формат старых снимков без диска.</summary>
    public static bool MaintenanceLocation(InstalledGame game)=>LauncherLocation.Supported(game.Drive)||game.Evidence==null&&game.Drive==null;
}
/// <summary>Проверяет формат идентификаторов Steam и Epic Games, полученных из игровых манифестов.</summary>
public static class GameManifestIdentity {
    /// <summary>Проверяет длину и набор допустимых символов в части идентификатора продукта.</summary>
    public static bool Token(string? value,int max)=>value is {Length:>0}&&value.Length<=max&&value.All(c=>char.IsAsciiLetterOrDigit(c)||c is '-' or '_' or '.' or '+');
    /// <summary>Принимает положительный десятичный идентификатор Steam без ведущих нулей в пределах UInt64.</summary>
    public static bool SteamNumber(string? value)=>value is {Length:>0 and <=20}&&value.All(char.IsAsciiDigit)&&value[0]!='0'&&ulong.TryParse(value,out _);
    /// <summary>Проверяет числовой идентификатор Steam либо составной ключ Epic Games.</summary>
    public static bool Product(string launcher,string? value)=>launcher switch{
        "Steam"=>SteamNumber(value),
        "Epic Games"=>value!=null&&value.Length<=256&&value.Split(':') is {Length:3} parts&&parts.All(p=>Token(p,84)),
        _=>false
    };
    /// <summary>Проверяет допустимый формат обозначения сборки для указанного лаунчера.</summary>
    public static bool Build(string launcher,string? value)=>launcher switch{
        "Steam"=>SteamNumber(value),"Epic Games"=>value is {Length:>0 and <=160}&&value==value.Trim()&&value.All(c=>char.IsAsciiLetterOrDigit(c)||c is '-' or '_' or '.' or '+' or ' '),_=>false
    };
    /// <summary>Проверяет идентификаторы игры и допускает номер сборки только при наличии идентификатора продукта.</summary>
    public static bool Valid(InstalledGame game)=>(game.ProductId==null||Product(game.Launcher,game.ProductId))&&
        (game.BuildVersion==null||game.ProductId!=null&&Build(game.Launcher,game.BuildVersion));
}
/// <summary>Результат инвентаризации программ, игр и античитов с привязкой к заданию сканирования.</summary>
public record PcSoftware(DateTimeOffset At,InstalledComponent[] Components,InstalledGame[] Games,string[] Notes,InstalledComponent[]? Launchers=null,InstalledComponent[]? AdditionalLaunchers=null,AntiCheatObservation[]? AntiCheats=null,string? ScanJobId=null);
/// <summary>Экземпляр процесса с PID, временем запуска, объёмом памяти и доступностью завершения.</summary>
public record LiveProcess(int Pid,string Name,string StartedUtcTicks,long MemoryBytes,bool CanClose);
/// <summary>Команда завершения конкретного экземпляра процесса с проверкой времени запуска против повторного использования PID.</summary>
public record ProcessClose(string RequestId,int Pid,string StartedUtcTicks);
/// <summary>Тип и подпись обнаруженного элемента интерфейса для редактора сценариев.</summary>
public record StudioControl(string Kind,string Name);
/// <summary>Снимок доступных элементов диалога или приложения для исследования без выполнения действий.</summary>
public record StudioWindow(string Dialog,int Pid,StudioControl[] Controls,string? Application=null){
    /// <summary>Проверяет PID, число элементов и допустимость их типов и подписей для выбранного диалога.</summary>
    public bool Valid(){
        if(Pid<=0||Controls is not {Length:>0 and <=GuestScenarioCatalog.MaxCandidates})return false;
        if(Dialog=="application")return Application is {Length:>0 and <=128}&&!Application.Any(char.IsControl)&&
            Controls.All(c=>c is {Kind:"button" or "tab",Name.Length:>0 and <=80}&&!c.Name.Any(char.IsControl));
        return Application==null&&Controls.All(c=>c!=null&&GuestScenarioCatalog.Canonical(Dialog,c.Kind,c.Name)!=null);
    }
}
/// <summary>Запись автозапуска с источником, доступностью изменения и причиной ограничения.</summary>
public record StartupItem(string Id,string Source,string Name,bool? Enabled,bool CanChange=false,string? Restriction=null){
    /// <summary>Сверяет имя программы со списком разрешённых записей для конкретного источника автозапуска.</summary>
    public static bool AllowedName(string source,string name)=>source switch{
        "run"=>name.ToUpperInvariant() is "STEAM" or "GOGGALAXY" or "EPIC GAMES LAUNCHER" or "RIOTCLIENT" or
            "LGHUB" or "LOGITECH G HUB" or "MSI CENTER",
        "machine-run"=>name.Equals("Logitech G HUB",StringComparison.OrdinalIgnoreCase),
        _=>false
    };
    /// <summary>Разрешает изменение известной записи, если её текущее состояние определено и ограничений нет.</summary>
    public bool Editable()=>CanChange&&Restriction==null&&Enabled.HasValue&&AllowedName(Source,Name);
}
/// <summary>Изменение состояния одной записи автозапуска с идентификатором для сопоставления результата.</summary>
public record StartupChange(string RequestId,string Id,bool Enabled);
/// <summary>Запрос панели на переключение записи автозапуска в рамках действующей инспекции.</summary>
public record StartupRequest(string LeaseId,string Id,bool Enabled);
/// <summary>Задание агенту на ограниченную по времени инспекцию процессов, окна приложения или автозапуска.</summary>
public record ProcessLease(string Id,ProcessClose? Close,string? StudioDialog=null,bool Startup=false,StartupChange? Change=null);
/// <summary>Ответ агента на запрос инспекции с найденными объектами и результатом запрошенного действия.</summary>
public record ProcessReport(string LeaseId,LiveProcess[] Processes,string? RequestId=null,string? Result=null,StudioWindow? Window=null,StartupItem[]? Startup=null);
/// <summary>Параметры сеанса инспекции с выбором режима исследования окна или автозапуска.</summary>
public record LeaseRequest(string LeaseId,string? StudioDialog=null,bool Startup=false);
/// <summary>Запрос панели на завершение процесса, наблюдавшегося в указанном сеансе инспекции.</summary>
public record CloseRequest(string LeaseId,int Pid,string StartedUtcTicks);

/// <summary>Состояние записи регистрации одного компонента античита в Windows.</summary>
public record AntiCheatObservation(string Key,string State);
/// <summary>Справочник проверяемых служб и драйверов античитов с пояснениями для панели.</summary>
public static class AntiCheatCatalog {
    /// <summary>Число компонентов, для которых каталог распознаёт ключи регистрации.</summary>
    public const int Count=7;
    /// <summary>Проверяет принадлежность ключа известной службе или драйверу античита.</summary>
    public static bool IsKnownKey(string? key)=>key is "vanguard-service" or "vanguard-driver" or "eac-legacy" or "eac-eos" or "battleye-service" or "battleye-driver" or "ea-javelin-service";
    /// <summary>Допускает только обнаружение регистрации, её отсутствие либо неопределённый результат.</summary>
    public static bool IsKnownState(string? state)=>state is "registered" or "not-detected" or "unknown";
    /// <summary>Возвращает название античита с уточнением типа компонента, когда это необходимо.</summary>
    public static string Name(string key)=>key switch {
        "vanguard-service"=>"Riot Vanguard · служба",
        "vanguard-driver"=>"Riot Vanguard · драйвер",
        "eac-legacy"=>"Easy Anti-Cheat",
        "eac-eos"=>"Easy Anti-Cheat EOS",
        "battleye-service"=>"BattlEye · служба",
        "battleye-driver"=>"BattlEye · драйвер",
        "ea-javelin-service"=>"EA Javelin · служба",
        _=>"Неизвестный компонент защиты"
    };
    /// <summary>Переводит результат поиска записи регистрации в текст для оператора.</summary>
    public static string Label(string state)=>state switch {
        "registered"=>"Запись регистрации обнаружена",
        "not-detected"=>"Известная запись не обнаружена",
        _=>"Не удалось проверить регистрацию"
    };
}
