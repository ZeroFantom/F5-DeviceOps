using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace F5.Shared;

/// <summary>Профиль предпочтений гостя. Не содержит путей, команд, идентификаторов аккаунтов или секретов.</summary>
public sealed record GuestGamingProfile(int Version,string Game,int Width,int Height,int Hz,string Scaling,int Dpi,int PollingRate,int PointerSpeed,double? Sensitivity);
/// <summary>Запрос на выдачу кода переноса игровых настроек с подтверждением гостя.</summary>
public sealed record GuestGamingIssue(GuestGamingProfile Profile,bool Confirmed);
/// <summary>Код переноса игрового профиля и срок его действия.</summary>
public sealed record GuestGamingCode(string Code,DateTimeOffset Expires);
/// <summary>Запрос на получение настроек по коду с подтверждением получателя.</summary>
public sealed record GuestGamingRedeem(string Code,bool Confirmed);
/// <summary>Памятка по изображению, мыши, диагностике и тренировке с коэффициентом поворота игры при его наличии.</summary>
public sealed record GuestGameGuide(string Id,string Title,string Display,string Mouse,string Settings,string Diagnostics,string Training,double? Yaw=null);
/// <summary>Каталог игровых предпочтений, правил обмена профилями и пересчёта чувствительности мыши.</summary>
public static class GuestGameHubCatalog {
    /// <summary>Предельная длина импортируемого JSON в символах.</summary>
    public const int Limit=2048;
    static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web){UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,MaxDepth=4};
    /// <summary>Возвращает памятки для игр, доступных в гостевом редакторе настроек.</summary>
    public static GuestGameGuide[] Games()=>[
        new("cs16","Counter-Strike 1.6","4:3 (1024×768 или ниже в самой игре), полноэкранный режим, настройка масштабирования драйвера.","DPI, sensitivity, m_yaw; raw input зависит от версии. Сравните с привычной мышью.","Прицел, радар, звук, клавиши; не импортируйте неизвестные CFG.","Проверьте OpenGL, режим экрана, стабильность FPS и сетевые параметры.","Локальная карта и LAN; проверяйте сервер до подключения.",0.022),
        new("cs2","Counter-Strike 2","1280×960 и 1440×1080 — 4:3. 1280×1024 — 5:4. Stretched зависит от GPU/монитора.","DPI, sensitivity, m_yaw, raw input; скорость курсора Windows не равна игровой чувствительности.","Прицел (код игры), viewmodel, радар, клавиши. Изменяйте разрешённые настройки в самой игре.","Проверьте герцовку, FPS и время кадра, потери пакетов, целостность файлов, FACEIT.","Тренировочная карта или LAN Play; без макросов и автоматизации ввода.",0.022),
        new("dota2","Dota 2","Предпочтительно нативное разрешение: важен обзор карты и интерфейса.","Скорость курсора и камеры, настройка прокрутки; не переносите FPS sens как cm/360.","Quick Cast, клавиши предметов и способностей, мини-карта, интерфейс.","Проверьте микрофон, сеть, стабильность кадров в массовых боях.","Демонстрация героя, боты или локальное лобби через LAN Play."),
        new("pubg","PUBG: BATTLEGROUNDS","Нативное разрешение или поддерживаемый режим; баланс видимости и стабильности кадров.","Общая чувствительность, ADS, отдельные прицелы, вертикальный множитель; проверяйте в игре.","Настройки графики, звуковые каналы, клавиши и управление транспортом.","Проверьте потери пакетов, время кадра, свободную память, целостность игры и античит.","Тренировочный полигон; ручная проверка каждого прицела."),
        new("fortnite","Fortnite","Нативный режим, масштаб рендера, доступный режим производительности; не обещаем преимущество 4:3.","Чувствительность X/Y, ADS, строительство и редактирование; проверка в игре.","Графический режим, назначение клавиш, контроллер, интерфейс.","Проверьте фризы, графический API и файлы через Epic Games Launcher.","Creative и тренировки строительства без автоматизации ввода."),
        new("gtav","Grand Theft Auto V","Нативное разрешение и графические настройки с учётом VRAM; Enhanced и Legacy отдельно.","Камера, прицеливание, управление транспортом, геймпад.","Микрофон, клавиши, графика; предпочитайте настройки клиента и официального лаунчера.","Проверьте свободное место, VRAM, Rockstar Launcher; FiveM отдельно.","Свободный режим или разрешённый RP-сервер; не устанавливайте неизвестные моды."),
        new("lol","League of Legends","Нативное разрешение и читаемый интерфейс.","Скорость курсора, камеры, прокрутки; cm/360 не применяется.","Quick Cast, профили клавиш, масштаб HUD и мини-карты, доступность цветов.","Проверьте Riot Client, сеть, звук и стабильность FPS.","Practice Tool и пользовательская игра."),
        new("valorant","VALORANT","Нативный режим или разрешённое игрой соотношение сторон; поведение 4:3 не равно CS2.","DPI, sensitivity, ADS/Scope; перевод hipfire по cm/360 приблизителен.","Встроенные коды прицела, клавиши, графика, HRTF при необходимости.","Проверьте Riot Client, Vanguard и требования Windows; не отключайте защиту.","Range и Deathmatch без сторонней автоматизации.",0.07)
    ];
    /// <summary>Ищет памятку по идентификатору игры или возвращает null.</summary>
    public static GuestGameGuide? Find(string? id)=>Games().FirstOrDefault(g=>g.Id==id);
    /// <summary>Создаёт начальный профиль. При неизвестной игре выбирает CS2.</summary>
    public static GuestGamingProfile Default(string game)=>new(1,Find(game)?.Id??"cs2",1920,1080,0,"native",800,1000,10,Find(game)?.Yaw!=null?1:null);
    /// <summary>Возвращает первое нарушение формата или диапазона настроек, для корректного профиля возвращает null.</summary>
    public static string? ValidationError(GuestGamingProfile? p){
        if(p==null)return "Профиль отсутствует.";
        if(p.Version!=1)return "Неподдерживаемая версия профиля.";
        if(Find(p.Game)==null)return "Выберите поддерживаемую игру.";
        if(p.Width is <640 or >7680)return "Ширина: от 640 до 7680 пикселей.";
        if(p.Height is <480 or >4320)return "Высота: от 480 до 4320 пикселей.";
        if(p.Hz!=0&&p.Hz is <50 or >500)return "Частота: 0 (автоматически) или от 50 до 500 Гц.";
        if(p.Scaling is not ("native" or "stretch" or "aspect"))return "Выберите допустимое масштабирование.";
        if(p.Dpi is <100 or >40000)return "DPI: от 100 до 40000.";
        if(p.PollingRate is not (125 or 250 or 500 or 1000 or 2000 or 4000 or 8000))return "Частота опроса: 125, 250, 500, 1000, 2000, 4000 или 8000 Гц.";
        if(p.PointerSpeed is <1 or >20)return "Скорость указателя: от 1 до 20.";
        if(p.Sensitivity is {} s&&(!double.IsFinite(s)||s is <0.001 or >100))return "Чувствительность: от 0,001 до 100 либо пустое поле.";
        return null;
    }
    /// <summary>Проверяет версию профиля, поддержку игры и допустимость параметров дисплея и мыши.</summary>
    public static bool Valid(GuestGamingProfile? p)=>ValidationError(p)==null;
    /// <summary>Преобразует проверенные настройки гостя в JSON для переноса.</summary>
    public static string Export(GuestGamingProfile p)=>Valid(p)?JsonSerializer.Serialize(p,Json):throw new InvalidDataException("Проверьте поля профиля.");
    /// <summary>Загружает JSON профиля, отклоняя лишние, отсутствующие и повторяющиеся поля до проверки значений.</summary>
    public static GuestGamingProfile Import(string? json){
        if(string.IsNullOrWhiteSpace(json)||json.Length>Limit)throw new InvalidDataException("Недопустимый размер профиля.");
        // Reject duplicate and missing properties, not just unknown properties.
        using var doc=JsonDocument.Parse(json,new JsonDocumentOptions{MaxDepth=4});
        if(doc.RootElement.ValueKind!=JsonValueKind.Object)throw new InvalidDataException("Неверный формат профиля.");
        var names=doc.RootElement.EnumerateObject().Select(x=>x.Name).ToArray();
        string[] required=["version","game","width","height","hz","scaling","dpi","pollingRate","pointerSpeed","sensitivity"];
        if(names.Length!=required.Length||!names.ToHashSet(StringComparer.Ordinal).SetEquals(required))throw new InvalidDataException("Неизвестные, повторные или отсутствующие поля.");
        var p=JsonSerializer.Deserialize<GuestGamingProfile>(json,Json);
        return ValidationError(p) is {} reason?throw new InvalidDataException(reason):p!;
    }
    /// <summary>Умножает DPI на игровую чувствительность. Возвращает null при неполном или некорректном профиле.</summary>
    public static double? Edpi(GuestGamingProfile p)=>Valid(p)&&p.Sensitivity is {} sens?p.Dpi*sens:null;
    /// <summary>Рассчитывает ход мыши в сантиметрах на полный поворот при известном угловом коэффициенте игры.</summary>
    public static double? Cm360(GuestGamingProfile p)=>Valid(p)&&p.Sensitivity is {} sens&&Find(p.Game)?.Yaw is {} yaw?914.4/(p.Dpi*sens*yaw):null;
    /// <summary>Подбирает чувствительность для другой игры и DPI с сохранением расстояния на полный поворот.</summary>
    public static double? Convert(GuestGamingProfile source,string target,int dpi)=>Cm360(source) is {} cm&&Find(target)?.Yaw is {} yaw&&dpi is >=100 and <=40000?914.4/(cm*dpi*yaw):null;
    /// <summary>Собирает памятку по игре из проверенного профиля для показа гостю.</summary>
    public static string Guide(GuestGamingProfile p){
        if(!Valid(p))throw new InvalidDataException("Проверьте поля профиля.");
        var g=Find(p.Game)!;return g.Title+"\nИзображение: "+g.Display+"\nМышь: "+g.Mouse+"\nНастройки: "+g.Settings+"\nДиагностика: "+g.Diagnostics+"\nТренировка: "+g.Training;
    }
    /// <summary>Проверяет диапазоны значений, сохранность данных при переносе и формулы пересчёта чувствительности.</summary>
    public static void SelfTest(){
        var p=Default("cs2") with{Width=1280,Height=960,Dpi=800,Sensitivity=1};
        if(ValidationError(p)!=null||ValidationError(p with{Width=639})!="Ширина: от 640 до 7680 пикселей."||ValidationError(p with{Dpi=0})!="DPI: от 100 до 40000."||ValidationError(p with{Hz=0})!=null||ValidationError(p with{PollingRate=999})==null||ValidationError(p with{Sensitivity=double.NaN})==null)throw new Exception("Gaming field validation");
        if(Games().Length!=8||Games().Select(g=>g.Id).Distinct().Count()!=8||Import(Export(p))!=p||Math.Abs(Cm360(p)!.Value-51.95454545)>0.001||Math.Abs(Convert(p,"valorant",800)!.Value-0.314285714)>0.00001||Convert(p,"dota2",800)!=null||Valid(p with{Dpi=0})||Valid(p with{Sensitivity=double.NaN}))throw new Exception("Gaming profile contract");
        foreach(var bad in new[]{Export(p).Replace("\"version\":1","\"version\":1,\"version\":1"),Export(p).Replace("\"version\":1","\"version\":1,\"token\":\"x\""),Export(p).Replace("\"version\":1,",""),"{}",new string('x',Limit+1)}){
            bool rejected=false;try{Import(bad);}catch(Exception e) when(e is InvalidDataException or JsonException){rejected=true;}if(!rejected)throw new Exception("Invalid gaming profile accepted");
        }
        Console.WriteLine("PASS: gaming guides, bounded preference transfer and hipfire sensitivity math");
    }
}
