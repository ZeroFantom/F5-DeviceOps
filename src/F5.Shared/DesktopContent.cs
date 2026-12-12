namespace F5.Shared;

// Relative names only. Never transfer executable shortcut bytes or absolute source paths.
public sealed record DesktopContentEntry(string Path,string Kind,byte[]? Data=null,string? Exe=null,string? Parent=null);
public sealed record DesktopContent(DesktopContentEntry[] Entries);
public static class DesktopContentRules {
    public const int MaxEntries=500,MaxBytes=4*1024*1024,MaxFile=2*1024*1024;
    public static bool Segment(string? s)=>s is {Length:>0 and <=180}&&s!="."&&s!=".."&&
        !s.EndsWith('.')&&!s.EndsWith(' ')&&!s.Any(c=>char.IsControl(c)||"<>:\"/\\|?*".Contains(c))&&
        !System.Text.RegularExpressions.Regex.IsMatch(s,@"\A(?:CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³])(?:\.|\z)",System.Text.RegularExpressions.RegexOptions.IgnoreCase)&&
        !s.Equals("desktop.ini",StringComparison.OrdinalIgnoreCase);
    public static bool Relative(string? s)=>s is {Length:>0 and <=220}&&s.Split('/').Length<=12&&s.Split('/').All(Segment);
    static bool Link(string s)=>s.EndsWith(".lnk",StringComparison.OrdinalIgnoreCase);
    // Do not distribute shortcut-like shell files, programs or scripts as opaque content.
    public static bool Ordinary(string s)=>!new[]{".lnk",".url",".website",".scf",".library-ms",".search-ms",".searchconnector-ms",".appref-ms",".exe",".dll",".com",".bat",".cmd",".ps1",".psm1",".vbs",".vbe",".js",".jse",".wsf",".wsh",".hta",".msi",".msp",".scr",".cpl",".reg",".chm",".pif",".application",".appinstaller",".msix",".appx",".iso",".img",".sys",".inf",".lnk",".sh"}.Contains(System.IO.Path.GetExtension(s),StringComparer.OrdinalIgnoreCase);
    public static bool Valid(DesktopContent? value){
        if(value?.Entries is not {Length:<=MaxEntries})return false;
        var names=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);long total=0;
        foreach(var e in value.Entries){
            if(e==null||!Relative(e.Path)||!names.TryAdd(e.Path,e.Kind))return false;
            switch(e.Kind){
                case "directory":if(e.Data!=null||e.Exe!=null||e.Parent!=null)return false;break;
                case "file":if(!Ordinary(e.Path)||e.Data==null||e.Data.Length>MaxFile||e.Exe!=null||e.Parent!=null)return false;total+=e.Data.Length;if(total>MaxBytes)return false;break;
                case "shortcut":if(!Link(e.Path)||e.Data!=null||!Segment(e.Exe)||!e.Exe!.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)||!Segment(e.Parent))return false;break;
                default:return false;
            }
        }
        foreach(var path in names.Keys){var i=path.LastIndexOf('/');if(i>=0&&(!names.TryGetValue(path[..i],out var kind)||kind!="directory"))return false;}
        return true;
    }
    public static void SelfTest(){
        var valid=new DesktopContent([new("Folder","directory"),new("Folder/a.txt","file",[1,2]),new("Game.lnk","shortcut",Exe:"game.exe",Parent:"Game")]);
        if(!Valid(valid)||Valid(new([new("../x","file",[])]))||Valid(new([new("A:stream","file",[])]))||
           Valid(new([new("NUL.txt","file",[])]))||Valid(new([new("A","file",[]),new("a","directory")]))||
           Valid(new([new("Folder/a.txt","file",[])]))||Valid(new([new("run.cmd","file",[])]))||
           Valid(new([new("x.lnk","file",[1])]))||Valid(new([new("x.lnk","shortcut",Exe:"../game.exe",Parent:"Game")]))||
           Valid(new([new("large.txt","file",new byte[MaxFile+1])]))||Valid(new([new("folder","file",[]),new("folder/a.txt","file",[])])))
            throw new InvalidOperationException("Desktop content contract");
    }
}
