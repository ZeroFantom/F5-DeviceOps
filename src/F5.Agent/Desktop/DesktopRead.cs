using F5.Shared;
using System.Runtime.InteropServices;

namespace F5.AgentInternal;

// Only the fixed public explanations below may cross the station boundary.
// Explorer and filesystem exceptions can contain profile and file names.
internal sealed class DesktopReadError(string explanation):IOException(explanation);

internal static class DesktopRead {
    internal static string Describe(Exception error,bool content=false){
        if(error is DesktopReadError known)return known.Message;
        string stage=content?"Ярлыки рабочего стола":"Сетка Explorer";
        string next=error switch{
            InvalidDataException=>"Некорректный архив или формат данных. Снимите эталон заново и проверьте его состав.",
            UnauthorizedAccessException=>"Проверьте доступ текущего пользователя к рабочему столу.",
            FileNotFoundException or DirectoryNotFoundException=>"Состав рабочего стола изменился. Обновите его и повторите чтение.",
            IOException when error.HResult is unchecked((int)0x80070020) or unchecked((int)0x80070021)=>
                "Ярлык занят другой программой. Закройте её и повторите операцию.",
            COMException or InvalidCastException=>"Дождитесь загрузки Проводника в интерактивном сеансе и повторите чтение.",
            _=>content?"Проверьте доступ к ярлыкам и повторите операцию.":"Обновите рабочий стол в Проводнике и повторите чтение."
        };
        return $"{stage} · 0x{error.HResult:X8}. {next}";
    }

    // Some views report an icon origin just outside the usable rectangle (DPI, taskbar
    // or icon padding). Never fold far-away icons from a different layout onto this screen.
    internal static int? Coordinate(int position,int offset,int size,int step){
        long n=(long)position-offset;
        if(size<=0||step<=0||n<-(step/2)||n>=size+step/2)return null;
        return (int)Math.Clamp(n,0,size-1);
    }
    // A clamped coordinate can be displayed by older adaptive placement, but cannot
    // certify a strict pixel-preserving reference.
    internal static bool Unclamped(int position,int offset,int size)=>size>0&&(long)position-offset>=0&&(long)position-offset<size;
    internal static bool Step(int x,int y)=>x is >=16 and <=1024&&y is >=16 and <=1024;
    internal static (DesktopIcon Icon,IntPtr Id)[] Unique(List<(DesktopIcon Icon,IntPtr Id)> rows)=>
        rows.GroupBy(x=>x.Icon.Key,StringComparer.OrdinalIgnoreCase).Where(g=>g.Count()==1).Select(g=>g.Single()).ToArray();

    internal static void SelfTest(){
        if(Coordinate(-3,0,1920,76)!=0||Coordinate(13,40,1030,80)!=0||Coordinate(1921,0,1920,72)!=1919||
            Coordinate(-200,0,1920,76)!=null||Coordinate(int.MinValue,40,1920,80)!=null||
            Coordinate(240,40,1080,76)!=200||Step(0,0)||!Step(72,90))throw new Exception("Desktop boundary");
        if(Unclamped(-3,0,1920)||Unclamped(1921,0,1920)||Unclamped(int.MinValue,40,1920)||
            !Unclamped(240,40,1080)||!Unclamped(1919,0,1920))throw new Exception("Raw pixel provenance");
        if(!DesktopShell.ManualFolderFlags(0,0)||DesktopShell.ManualFolderFlags(0,1)||
            DesktopShell.ManualFolderFlags(0,4)||DesktopShell.ManualFolderFlags(1,0)||DesktopShell.ManualFolderFlags(unchecked((int)0x80004005),0))
            throw new Exception("Folder flags fail-closed");
        var rows=Unique([(new("A.lnk",1,2),1),(new("B.lnk",2,3),2),(new("a.LNK",3,4),3)]);
        if(rows.Length!=1||rows[0].Icon.Key!="B.lnk"||rows[0].Id!=2)throw new Exception("Ambiguous icon");
        var locked=Describe(new IOException("PRIVATE",unchecked((int)0x80070020)),true);
        if(!Describe(new InvalidDataException("PRIVATE"),true).Contains("формат")||locked.Contains("PRIVATE")||!locked.Contains("занят")||Describe(new UnauthorizedAccessException("PRIVATE")).Contains("PRIVATE"))
            throw new Exception("Desktop error disclosure");
        Console.WriteLine("PASS: Explorer coordinates, duplicate identities and redacted read errors");
    }
}
