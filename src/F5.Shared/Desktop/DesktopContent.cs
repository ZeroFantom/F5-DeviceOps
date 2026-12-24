namespace F5.Shared;

// Relative names only. Never transfer executable shortcut bytes or absolute source paths.
public sealed record DesktopContentEntry(string Path,string Kind,byte[]? Data=null,string? Exe=null,string? Parent=null);
public sealed record DesktopContent(DesktopContentEntry[] Entries);
public static class DesktopContentRules {
    public const int MaxEntries=500;
    public static bool Segment(string? s)=>s is {Length:>0 and <=180}&&s!="."&&s!=".."&&
        !s.EndsWith('.')&&!s.EndsWith(' ')&&!s.Any(c=>char.IsControl(c)||"<>:\"/\\|?*".Contains(c))&&
        !System.Text.RegularExpressions.Regex.IsMatch(s,@"\A(?:CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³])(?:\.|\z)",System.Text.RegularExpressions.RegexOptions.IgnoreCase)&&
        !s.Equals("desktop.ini",StringComparison.OrdinalIgnoreCase);
    public static bool Valid(DesktopContent? value){
        if(value?.Entries is not {Length:<=MaxEntries})return false;
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return value.Entries.All(e=>e is {Kind:"shortcut",Data:null}&&Segment(e.Path)&&
            e.Path.EndsWith(".lnk",StringComparison.OrdinalIgnoreCase)&&names.Add(e.Path)&&
            Segment(e.Exe)&&e.Exe!.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)&&Segment(e.Parent));
    }
    public static void SelfTest(){
        var valid=new DesktopContentEntry("Game.lnk","shortcut",Exe:"game.exe",Parent:"Game");
        if(!Valid(new([valid]))||Valid(new([valid,valid]))||Valid(new([valid with{Path="folder/Game.lnk"}]))||
            Valid(new([valid with{Data=[1]}]))||Valid(new([new("folder","directory")]))||Valid(new([new("a.txt","file",[])]))||
            Valid(new([valid with{Exe="../bad.exe"}]))||Valid(new([valid with{Path="NUL.lnk"}])))
            throw new InvalidOperationException("Desktop shortcut metadata contract");
    }
}
