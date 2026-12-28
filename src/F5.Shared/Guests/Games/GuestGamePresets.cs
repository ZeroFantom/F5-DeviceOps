using System.Text.Json.Serialization;

namespace F5.Shared;
/// <summary>Параметры локального матча CS2 с картами, правилами раундов и настройками ботов.</summary>
public sealed record Cs2Preset(string Mode,string[] Maps,int Rounds,int Money,int Armor,int Bots,bool Restart,bool Rotate);
/// <summary>Настройки нового мира Minecraft Java для открытия в локальной сети.</summary>
public sealed record MinecraftPreset(string World,string Mode,string WorldType,string Difficulty,bool Cheats,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? Version=null);
/// <summary>Параметры пользовательского лобби Dota 2 с настройками заполнения мест ботами.</summary>
public sealed record DotaPreset(string Lobby,string Mode,bool FillBots,string BotDifficulty);
/// <summary>Набор параметров одной игры. Для GTA 6 все секции остаются пустыми.</summary>
public sealed record GuestGamePreset(Cs2Preset? Cs2=null,MinecraftPreset? Minecraft=null,DotaPreset? Dota=null);
/// <summary>Именованный вариант готовых настроек с кратким описанием для гостя.</summary>
public sealed record GuestQuickPreset(string Game,string Key,string Title,string Description,GuestGamePreset Preset,int? DurationMinutes=null);
/// <summary>Справочник допустимых режимов и правил подготовки локальных матчей.</summary>
public static class GuestGamePresets {
    /// <summary>Возвращает готовые варианты матча для быстрого выбора по ключу игры.</summary>
    public static GuestQuickPreset[] Quick(string game)=>game switch{
        "gta6"=>[
            new(game,"free_roam","Свободная игра","Прогулка с друзьями · 60 мин",Default(game),60),
            new(game,"short","Быстрая встреча","Проверить связь и собраться · 15 мин",Default(game),15),
            new(game,"long","Долгая поездка","Исследовать город вместе · 120 мин",Default(game),120)],
        "cs2"=>[
            new(game,"competitive","Обычный матч","Mirage и Dust II · 24 раунда",Default(game)),
            new(game,"wingman","Два на два","Wingman · 16 раундов",new(new("wingman",["de_inferno"],16,800,0,0,true,false))),
            new(game,"casual","С друзьями","Обычный режим · 16 раундов",new(new("casual",["de_dust2","de_mirage"],16,800,2,0,true,true)))],
        "minecraft"=>[
            new(game,"survival","Выживание","Обычный мир · без команд",Default(game)),
            new(game,"creative","Строительство","Плоский мир · творческий режим",new(Minecraft:new("Мой мир","creative","flat","peaceful",false))),
            new(game,"hard","Испытание","Сложное выживание · без команд",new(Minecraft:new("Мой мир","survival","normal","hard",false)))],
        "dota2"=>[
            new(game,"all_pick","Обычный матч","All Pick · без ботов",Default(game)),
            new(game,"turbo","Быстрый матч","Turbo · без ботов",new(Dota:new("Матч F5","turbo",false,"medium"))),
            new(game,"bots","Тренировка","All Pick · средние боты",new(Dota:new("Матч F5","all_pick",true,"medium")))],
        _=>[]};

    /// <summary>Перечисляет карты CS2, разрешённые для ручного выбора и ротации.</summary>
    public static string[] Maps()=>["de_mirage","de_dust2","de_inferno","de_nuke","de_ancient","de_anubis","de_overpass","de_vertigo"];
    /// <summary>Возвращает поддерживаемые режимы матча CS2.</summary>
    public static string[] CsModes()=>["competitive","casual","deathmatch","wingman"];
    /// <summary>Перечисляет допустимые типы генерации мира Minecraft.</summary>
    public static string[] WorldTypes()=>["normal","flat","large_biomes","amplified"];
    /// <summary>Возвращает доступные режимы игры Minecraft.</summary>
    public static string[] McModes()=>["survival","creative","adventure"];
    /// <summary>Перечисляет поддерживаемые уровни сложности мира Minecraft.</summary>
    public static string[] Difficulties()=>["peaceful","easy","normal","hard"];
    /// <summary>Возвращает доступные режимы лобби Dota 2.</summary>
    public static string[] DotaModes()=>["all_pick","captains_mode","turbo","random_draft"];
    /// <summary>Перечисляет уровни сложности ботов Dota 2.</summary>
    public static string[] DotaDifficulties()=>["passive","easy","medium","hard","unfair"];
    /// <summary>Формирует начальные настройки комнаты для поддерживаемой игры.</summary>
    public static GuestGamePreset Default(string game)=>game=="gta6"?new():game=="dota2"?new(Dota:new("Матч F5","all_pick",false,"medium")):game=="cs2"?new(new("competitive",["de_mirage","de_dust2"],24,800,0,0,true,true)):new(Minecraft:new("Мой мир","survival","normal","normal",false));
    /// <summary>Проверяет длину названия, отсутствие пробелов по краям и допустимые символы.</summary>
    public static bool SafeName(string? name,int limit)=>name is {Length:>=1}&&name.Length<=limit&&name.Trim()==name&&name.All(c=>char.IsLetterOrDigit(c)||c is ' ' or '-' or '_');
    /// <summary>Метка клиента Minecraft для согласования между игроками. Не используется как путь или аргумент запуска.</summary>
    public static bool ValidMinecraftVersion(string? value)=>value is {Length:>=1 and <=64}&&
        char.IsAsciiLetterOrDigit(value[0])&&char.IsAsciiLetterOrDigit(value[^1])&&
        !value.Contains("..",StringComparison.Ordinal)&&value.All(c=>char.IsAsciiLetterOrDigit(c)||c is '-' or '_' or '.' or '+');

    /// <summary>Проверяет соответствие секции настроек выбранной игре, допустимые параметры и уникальность карт.</summary>
    public static bool Valid(string game,GuestGamePreset? preset){
        if(preset==null)return false;
        // Only the fixed, private LAN server is supported. There are no portable launch options.
        if(game=="gta6")return preset is {Cs2:null,Minecraft:null,Dota:null};
        if(game=="cs2"&&preset is {Cs2:{} c,Minecraft:null,Dota:null})return CsModes().Contains(c.Mode)&&c.Maps is {Length:>=1 and <=8}&&c.Maps.All(m=>Maps().Contains(m))&&c.Maps.Distinct().Count()==c.Maps.Length&&c.Rounds is >=2 and <=60&&c.Money is >=0 and <=16000&&c.Armor is >=0 and <=2&&c.Bots is >=0 and <=10;
        if(game=="minecraft"&&preset is {Minecraft:{} m,Cs2:null,Dota:null})return SafeName(m.World,48)&&McModes().Contains(m.Mode)&&WorldTypes().Contains(m.WorldType)&&Difficulties().Contains(m.Difficulty)&&(m.Version==null||ValidMinecraftVersion(m.Version));
        if(game=="dota2"&&preset is {Dota:{} d,Cs2:null,Minecraft:null})return SafeName(d.Lobby,48)&&DotaModes().Contains(d.Mode)&&DotaDifficulties().Contains(d.BotDifficulty);
        return false;
    }
    /// <summary>Формирует строки команд для настройки раундов и ботов после загрузки карты CS2.</summary>
    public static string[] Cs2Settings(Cs2Preset c){
        if(!Valid("cs2",new(c)))throw new ArgumentException("Недопустимый пресет.");
        var result=new List<string>{"mp_maxrounds "+c.Rounds,"mp_startmoney "+c.Money,"mp_free_armor "+c.Armor,"bot_quota "+c.Bots};
        if(c.Bots==0)result.Add("bot_kick");if(c.Restart)result.Add("mp_restartgame 1");return result.ToArray();
    }
    /// <summary>Сопоставляет проверенному режиму CS2 пару числовых значений game_type и game_mode.</summary>
    public static string[] Cs2Mode(Cs2Preset c){
        if(!Valid("cs2",new(c)))throw new ArgumentException("Недопустимый пресет.");
        return c.Mode switch{"casual"=>["0","0"],"competitive"=>["0","1"],"wingman"=>["0","2"],_=>["1","2"]};
    }
    // A guide, not remote execution. Map/mode changes can reload the current match.
    /// <summary>Готовит текст инструкции ведущему по применению настроек матча без исполнения команд.</summary>
    public static string Guide(string game,GuestGamePreset preset){
        if(!Valid(game,preset))throw new ArgumentException("Недопустимый пресет.");
        if(game=="gta6")return "F5 запустит локальный сервер Vice Link на этом ПК и опубликует комнату в клубе.\nНажмите «Играть» и войдите вручную в меню Vice Link. Нужна одинаковая версия мода и пароль даже для открытой комнаты.";
        if(preset.Cs2 is {} c){
            var mode=Cs2Mode(c);
            var commands=new List<string>{"game_type "+mode[0]+"; game_mode "+mode[1],"sv_lan 1","map "+c.Maps[0],"После загрузки карты выполните:"};commands.AddRange(Cs2Settings(c));
            if(c.Rotate&&c.Maps.Length>1){commands.Add("Порядок карт (смена вручную после матча):");commands.AddRange(c.Maps.Skip(1).Select(m=>"changelevel "+m));commands.Add("changelevel "+c.Maps[0]);}
            return string.Join("\n",commands);
        }
        if(preset.Dota is {} d)return $"Dota 2: создайте пользовательское лобби {d.Lobby}.\nРежим: {d.Mode}\nБоты: {(d.FillBots?"заполнить свободные места, "+d.BotDifficulty:"выключены")}\nРасположение сервера: Local Host, если доступно для этого режима.\nДо старта матча пригласите игроков через лобби Dota 2, у всех должен быть актуальный клиент и вход в Steam.\nПосле старта проверьте локальный сервер и порт матча. Одного лобби для этого недостаточно. Прямое подключение зависит от версии игры и режима. Настройки применяются вручную.";
        var m=preset.Minecraft!;
        return $"Minecraft Java · {m.Version??"согласуйте версию"} · у игроков должны совпадать моды.\nСоздайте новый мир: {m.World}\nРежим: {m.Mode}\nТип генерации: {m.WorldType}\nСложность: {m.Difficulty}\nКоманды: {(m.Cheats?"разрешены":"запрещены")}\nОткройте мир для LAN и укажите порт, который сообщает игра. Настройки применяются вручную в игре.";
    }
    /// <summary>Проверяет готовые наборы настроек и отказ при недопустимых параметрах матчей.</summary>
    public static void SelfTest(){
        MinecraftVersions.SelfTest();
        var c=Default("cs2");var m=Default("minecraft");
        if(!Valid("cs2",c)||!Valid("minecraft",m)||Valid("minecraft",c)||Valid("cs2",c with{Cs2=c.Cs2! with{Maps=["de_mirage;quit"]}})||!Guide("cs2",c).Contains("bot_kick")||!Guide("minecraft",m).Contains("survival"))throw new InvalidOperationException("Guest game preset contract failed");
        var d=Default("dota2");if(!Valid("dota2",d)||Valid("cs2",d)||Valid("dota2",d with{Dota=d.Dota! with{Mode="arbitrary"}})||Valid("dota2",d with{Cs2=c.Cs2})||!Guide("dota2",d).Contains("Local Host"))throw new InvalidOperationException("Dota lobby preset contract failed");
        var gta=Default("gta6");
        if(!Valid("gta6",gta)||Valid("gta6",d)||Valid("gta6",m)||Valid("gta6",c)||Valid("minecraft",gta)||
           !Guide("gta6",gta).Contains("Vice Link")||Quick("gta6") is not [{Key:"free_roam",DurationMinutes:60},{DurationMinutes:15},{DurationMinutes:120}])
            throw new InvalidOperationException("Vice Link preset contract");
        var versioned=m with{Minecraft=m.Minecraft! with{Version="fabric-loader-0.16.0-1.21.1"}};
        if(!Valid("minecraft",versioned)||!Guide("minecraft",versioned).Contains(versioned.Minecraft!.Version!)||
            GuestPresetExchange.Import(GuestPresetExchange.Export("minecraft",versioned)).Preset!=versioned||
            GuestPresetExchange.Export("minecraft",m).Contains("version",StringComparison.OrdinalIgnoreCase)||
            new[]{"", "../1.21", "1.21..2", "1.21/forge", "1.21 --arg", "1.21;run",new string('a',65)}.Any(v=>
                Valid("minecraft",m with{Minecraft=m.Minecraft! with{Version=v}})))
            throw new InvalidOperationException("Minecraft version validation or exchange failed");
        foreach(var game in new[]{"cs2","minecraft","dota2","gta6"}){
            var quick=Quick(game);
            if(quick.Length!=3||quick.Select(x=>x.Key).Distinct().Count()!=quick.Length||
                quick.Any(x=>x.Game!=game||!Valid(game,x.Preset)||string.IsNullOrWhiteSpace(x.Title)))
                throw new InvalidOperationException("Quick game preset contract failed");
        }
        if(Quick("unknown").Length!=0)throw new InvalidOperationException("Unknown quick preset game");
        Console.WriteLine("PASS: typed game presets including Vice Link, twelve quick templates and bounded command guide");
    }
}
