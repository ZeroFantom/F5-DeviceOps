using System.Buffers.Binary;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace F5.Shared;
/// <summary>Изображение JPEG и место его применения в настройках персонализации Windows.</summary>
public sealed record DesktopBackground(string Target,byte[] Jpeg,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] DesktopSlideshow? Slideshow=null);
// Only explicitly requested Windows personalization images, never a screen capture.
/// <summary>Фон рабочего стола и экрана блокировки, запрошенный при сохранении эталона.</summary>
public sealed record DesktopBackdrops(byte[]? Desktop,byte[]? Lock,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] DesktopSlideshow? DesktopSlides=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] DesktopSlideshow? LockSlides=null){
    /// <summary>Предельный размер одного изображения при получении фона со станции, в байтах.</summary>
    public const int MaxBytes=1280*1024;
    /// <summary>Проверяет, что получен хотя бы один допустимый JPEG и все переданные изображения были запрошены.</summary>
    public bool ValidFor(string? selection)=>selection is "desktop" or "lock" or "both" &&
        (Desktop!=null||Lock!=null)&&
        (DesktopSlides==null||Desktop!=null&&DesktopSlides.Valid("desktop")&&DesktopSlides.Lengths[0]==Desktop.Length)&&
        (LockSlides==null||Lock!=null&&LockSlides.Valid("lock")&&LockSlides.Lengths[0]==Lock.Length)&&
        (Desktop==null||selection!="lock"&&Desktop.Length<=MaxBytes&&DesktopAppearance.ValidBackground(new("desktop",Desktop,DesktopSlides)))&&
        (Lock==null||selection!="desktop"&&Lock.Length<=MaxBytes&&DesktopAppearance.ValidBackground(new("lock",Lock,LockSlides)));
    /// <summary>Возвращает полный набор выбранных изображений либо null, если хотя бы одного из них нет.</summary>
    public DesktopBackground[]? Select(string selection)=>selection switch{
        "desktop" when Desktop!=null=>[new("desktop",Desktop,DesktopSlides)],
        "lock" when Lock!=null=>[new("lock",Lock,LockSlides)],
        "both" when Desktop!=null&&Lock!=null=>[new("desktop",Desktop,DesktopSlides),new("lock",Lock,LockSlides)],
        _=>null
    };
}
/// <summary>Отображаемое имя программы и путь к исполняемому файлу для создания ярлыка.</summary>
public sealed record DesktopProgram(string Name,string Target);
/// <summary>Проверяет цели ярлыков, значки и изображения для переноса оформления между станциями.</summary>
public static class DesktopAppearance {
    /// <summary>Известные каталоги программ и игр, допустимые в начале пути к приложению.</summary>
    public static IReadOnlyList<string> ProgramRoots {get;}=Array.AsReadOnly(new[]{
        "Program Files","Program Files (x86)","Game","Games","Игры","Steam","SteamLibrary","Epic Games","Battle.net",
        "Riot Games","Electronic Arts","Ubisoft","GOG Galaxy","TLauncher","Launchers","Лаунчеры","Programs","Программы",
        "GOG Games","Ubisoft Games","EA Games","XboxGames","Lesta","VK Play","Rockstar Games"
    });
    static readonly HashSet<string> ExcludedFolders=new(StringComparer.OrdinalIgnoreCase){
        "Windows","Windows.old","System32","SysWOW64","System Volume Information","Recovery","ProgramData","Users",
        "Пользователи","Documents and Settings","AppData","Desktop","Downloads","Temp","WindowsApps","WpSystem",
        "Documents","Public","OneDrive","PerfLogs","MSOCache","Boot","EFI"
    };
    static bool DisplaySafe(string s)=>s.Length>0&&s==s.Trim()&&!s.Any(c=>char.IsControl(c)||
        char.GetUnicodeCategory(c)==System.Globalization.UnicodeCategory.Format);
    /// <summary>Проверяет читаемость названия программы и допустимость пути для ярлыка Windows.</summary>
    public static bool ValidProgram(DesktopProgram? entry)=>entry is {Name.Length:<=120}&&DisplaySafe(entry.Name)&&
        ValidTarget("app.lnk",entry.Target);
    // Match canonical Windows paths on a Linux or Windows server alike. The Agent
    // also checks the physical drive, target and every parent before writing.
    /// <summary>Для .url допускает запуск игры Steam, а для .lnk проверяет локальный путь к EXE без аргументов.</summary>
    public static bool ValidTarget(string key,string? path){
        if(path is not {Length:>0 and <=260})return false;
        if(key.EndsWith(".url",StringComparison.OrdinalIgnoreCase))
            return Regex.IsMatch(path,@"\Asteam://(?:rungameid|run)/[1-9][0-9]{0,18}/?\z",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        if(!key.EndsWith(".lnk",StringComparison.OrdinalIgnoreCase)||!path.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)||
           path.Length<8||!char.IsAsciiLetter(path[0])||path[1]!=':'||path[2]!='\\')return false;
        var segments=path[3..].Split('\\');
        // D: on diskless stations is often a fixed iSCSI library with custom publisher folders.
        // Never allow bare drive roots, user data, protected trees, shell arguments or 8.3 aliases.
        return segments.Length>=2&&segments[^1].Length>4&&
            (path[0] is 'D' or 'd'||ProgramRoots.Contains(segments[0],StringComparer.OrdinalIgnoreCase))&&
            segments.All(s=>DesktopContentRules.Segment(s)&&DisplaySafe(s)&&!ExcludedFolders.Contains(s)&&
                !s.StartsWith('$')&&!s.StartsWith('.')&&!Regex.IsMatch(s,@"~[0-9]+(?:\.|$)"));
    }

    /// <summary>Проверяет размер и структуру блоков PNG, ограничивая стороны значка 128 пикселями.</summary>
    public static bool ValidIcon(byte[]? bytes){
        if(bytes is not {Length:>=57 and <=65536})return false;
        var p=bytes.AsSpan();
        if(p[0]!=137||!p[1..8].SequenceEqual("PNG\r\n\u001a\n"u8)||!p[12..16].SequenceEqual("IHDR"u8))return false;
        if(BinaryPrimitives.ReadUInt32BigEndian(p[16..]) is <1 or >128||
           BinaryPrimitives.ReadUInt32BigEndian(p[20..]) is <1 or >128)return false;
        bool data=false;
        for(int i=8;i<=p.Length-12;){
            int n=BinaryPrimitives.ReadInt32BigEndian(p[i..]);
            if(n<0||n>p.Length-i-12)return false;
            var kind=p.Slice(i+4,4);
            if(kind.SequenceEqual("IHDR"u8)&&(i!=8||n!=13))return false;
            if(kind.SequenceEqual("IDAT"u8)&&n>0)data=true;
            if(kind.SequenceEqual("IEND"u8))return data&&n==0&&i+12==p.Length;
            i+=12+n;
        }
        return false;
    }

    // Bounded JPEGs from the editor or the station. Full decoding and re-encoding happen
    // on the target before the image is passed to the shell.
    /// <summary>Проверяет назначение, объём и заголовки кадра JPEG до декодирования на целевой станции.</summary>
    public static bool ValidBackground(DesktopBackground? bg){
        if(bg is not {Target:"desktop" or "lock" or "both",Jpeg:{Length:>=32 and <=3145728}})return false;
        if(bg.Slideshow!=null&&!bg.Slideshow.Valid(bg.Target))return false;
        var p=bg.Jpeg.AsSpan();
        if(p[0]!=255||p[1]!=216||p[^2]!=255||p[^1]!=217)return false;
        bool frame=false;
        for(int i=2;i<p.Length-4;){
            if(p[i++]!=255)return false;
            var type=p[i++];
            var n=BinaryPrimitives.ReadUInt16BigEndian(p[i..]);
            if(n<2||n>p.Length-i-2)return false;
            if(type is 0xc0 or 0xc2){
                if(frame||n<11||p[i+2]!=8||
                   BinaryPrimitives.ReadUInt16BigEndian(p[(i+3)..]) is <1 or >2160||
                   BinaryPrimitives.ReadUInt16BigEndian(p[(i+5)..]) is <1 or >3840)return false;
                frame=true;
            }else if(type==0xda)return frame&&n>=8&&i+n<p.Length-2;
            else if(type is not (0xc4 or 0xdb or 0xdd or >=0xe0 and <=0xef or 0xfe))return false;
            i+=n;
        }
        return false;
    }
    /// <summary>Проверяет допустимые цели ярлыков и отбраковку небезопасных путей или изображений.</summary>
    public static void SelfTest(){
        if(!ValidTarget("A.lnk",@"D:\Games\Demo\demo.exe")||!ValidTarget("A.url","steam://rungameid/730")||
           !ValidProgram(new("Steam",@"D:\Steam\steam.exe"))||!ValidTarget("A.lnk",@"D:\Клуб\Игры\cs2.exe")||
           !ValidTarget("A.lnk",@"C:\Program Files (x86)\Steam\Steam.exe")||
           ValidProgram(new("Steam\n",@"D:\Steam\steam.exe"))||ValidTarget("A.lnk",@"D:\Users\user\game.exe")||
           ValidTarget("A.lnk",@"D:\Games\cmd.exe:run.exe")||ValidTarget("A.lnk",@"D:\Windows\System32\cmd.exe")||
           ValidTarget("A.lnk",@"D:\Games\Game.exe --args")||ValidTarget("A.lnk",@"D:\game.exe")||
           ValidTarget("A.lnk",@"D:\Games\..\demo.exe")||ValidTarget("A.lnk",@"\\server\Games\App\demo.exe")||
           ValidTarget("A.url","https://example.com")||ValidBackground(new("both",[255,216,255,217]))||
           ValidIcon(new byte[64]))throw new InvalidOperationException("Desktop customization validation");
    }
}
