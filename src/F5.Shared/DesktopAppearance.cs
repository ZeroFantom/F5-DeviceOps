using System.Buffers.Binary;
using System.Text.RegularExpressions;

namespace F5.Shared;
public sealed record DesktopBackground(string Target,byte[] Jpeg);
public static class DesktopAppearance {
    // Match canonical Windows paths on a Linux or Windows server alike. The Agent
    // also checks the physical drive, target and every parent before writing.
    public static bool ValidTarget(string key,string? path){
        if(path is not {Length:>0 and <=260})return false;
        if(key.EndsWith(".url",StringComparison.OrdinalIgnoreCase))
            return Regex.IsMatch(path,@"\Asteam://(?:rungameid|run)/[1-9][0-9]{0,18}/?\z",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        if(!key.EndsWith(".lnk",StringComparison.OrdinalIgnoreCase)||!path.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)||
           !Regex.IsMatch(path,@"\A[A-Za-z]:\\(?:Program Files(?: \(x86\))?|Games|SteamLibrary|Epic Games|Battle\.net|Riot Games)\\",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))return false;
        var segments=path[3..].Split('\\');
        return segments.Length>=3&&segments[^1].Length>4&&segments.All(DesktopContentRules.Segment);
    }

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

    // Only browser-encoded, bounded JPEGs. Full decoding and re-encoding happen
    // on the target before the image is passed to the shell.
    public static bool ValidBackground(DesktopBackground? bg){
        if(bg is not {Target:"desktop" or "lock" or "both",Jpeg:{Length:>=32 and <=3145728}})return false;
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
    public static void SelfTest(){
        if(!ValidTarget("A.lnk",@"D:\Games\Demo\demo.exe")||!ValidTarget("A.url","steam://rungameid/730")||
           ValidTarget("A.lnk",@"D:\Games\..\demo.exe")||ValidTarget("A.lnk",@"\\server\Games\App\demo.exe")||
           ValidTarget("A.url","https://example.com")||ValidBackground(new("both",[255,216,255,217]))||
           ValidIcon(new byte[64]))throw new InvalidOperationException("Desktop customization validation");
    }
}
