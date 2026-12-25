using System.Text.Json.Serialization;

namespace F5.Shared;

/// <summary>Описывает цель ярлыка без передачи пути к личному профилю, аргументов или самого файла LNK.</summary>
public sealed record DesktopContentEntry(string Path,string Kind,byte[]? Data=null,string? Exe=null,string? Parent=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]string? Recipe=null);

/// <summary>Набор описаний ярлыков для воссоздания на другой станции.</summary>
public sealed record DesktopContent(DesktopContentEntry[] Entries);

/// <summary>Известные способы собрать ярлык заново из компонентов, установленных на целевой станции.</summary>
public static class DesktopShortcutRecipe {
    /// <summary>Клиент Discord пользователя интерактивного сеанса.</summary>
    public const string Discord="discord";
    /// <summary>Свойства звуковых устройств в панели управления Windows.</summary>
    public const string Sound="windows-sound";
    /// <summary>Свойства мыши в панели управления Windows.</summary>
    public const string Mouse="windows-mouse";
}

/// <summary>Ограничивает набор переносимых записей и допустимые имена файлов Windows.</summary>
public static class DesktopContentRules {
    /// <summary>Максимальное число записей в одном наборе метаданных рабочего стола.</summary>
    public const int MaxEntries=500;
    /// <summary>Проверяет один компонент имени и исключает переходы между каталогами и служебные имена Windows.</summary>
    public static bool Segment(string? s)=>s is {Length:>0 and <=180}&&s!="."&&s!=".."&&
        !s.EndsWith('.')&&!s.EndsWith(' ')&&!s.Any(c=>char.IsControl(c)||"<>:\"/\\|?*".Contains(c))&&
        !System.Text.RegularExpressions.Regex.IsMatch(s,@"\A(?:CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³])(?:\.|\z)",System.Text.RegularExpressions.RegexOptions.IgnoreCase)&&
        !s.Equals("desktop.ini",StringComparison.OrdinalIgnoreCase);
    /// <summary>Допускает либо имя файла и каталога, либо один известный способ сборки без внешних параметров.</summary>
    static bool ValidTarget(DesktopContentEntry entry)=>entry.Recipe switch{
        null=>Segment(entry.Exe)&&entry.Exe!.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)&&Segment(entry.Parent),
        DesktopShortcutRecipe.Discord or DesktopShortcutRecipe.Sound or DesktopShortcutRecipe.Mouse=>
            entry.Exe==null&&entry.Parent==null,
        _=>false
    };
    /// <summary>Допускает уникальные имена .lnk с описанием цели и отклоняет записи с содержимым файлов.</summary>
    public static bool Valid(DesktopContent? value){
        if(value?.Entries is not {Length:<=MaxEntries})return false;
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return value.Entries.All(e=>e is {Kind:"shortcut",Data:null}&&Segment(e.Path)&&
            e.Path.EndsWith(".lnk",StringComparison.OrdinalIgnoreCase)&&names.Add(e.Path)&&ValidTarget(e));
    }
    /// <summary>Проверяет отказ при дубликатах, вложенных путях, зарезервированных именах и вложении данных.</summary>
    public static void SelfTest(){
        var valid=new DesktopContentEntry("Game.lnk","shortcut",Exe:"game.exe",Parent:"Game");
        var discord=new DesktopContentEntry("Discord.lnk","shortcut",Recipe:DesktopShortcutRecipe.Discord);
        if(!Valid(new([valid,discord]))||Valid(new([valid,valid]))||Valid(new([valid with{Path="folder/Game.lnk"}]))||
            Valid(new([discord with{Recipe="cmd /c"}]))||Valid(new([discord with{Recipe=null}]))||
            Valid(new([discord with{Parent="Discord"}]))||Valid(new([valid with{Recipe=DesktopShortcutRecipe.Sound}]))||
            Valid(new([valid with{Data=[1]}]))||Valid(new([new("folder","directory")]))||Valid(new([new("a.txt","file",[])]))||
            Valid(new([valid with{Exe="../bad.exe"}]))||Valid(new([valid with{Path="NUL.lnk"}])))
            throw new InvalidOperationException("Desktop shortcut metadata contract");
    }
}
