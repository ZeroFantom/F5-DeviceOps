using System.Text.RegularExpressions;
namespace F5.Shared;

public static class WarpConnectionPolicy {
    static readonly Regex Mode=new(@"(?im)^\s*(?:\([^\r\n)]{1,80}\)\s*)?Mode:\s*(WarpWithDnsOverHttps|TunnelOnly)\s*$",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
    static readonly Regex Status=new(@"(?im)^\s*(?:(?:Status update|Status):\s*)?(Connected|Disconnected|Connecting)\s*$",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
    public static bool TunnelMode(string text)=>text.Length<=65536&&Mode.Matches(text).Count==1;
    public static string? State(string text){if(text.Length>65536)return null;var m=Status.Matches(text);return m.Count==1?m[0].Groups[1].Value.ToLowerInvariant():null;}
    public static bool SelfTest()=>TunnelMode("(network policy)    Mode: WarpWithDnsOverHttps\r\n")&&TunnelMode("Mode: TunnelOnly")&&!TunnelMode("Mode: WarpProxy")&&!TunnelMode("Mode: DnsOverHttps")&&!TunnelMode("Mode: unknown")&&State("Status update: Connected\r\n")=="connected"&&State("Status update: Disconnected\nReason: User")=="disconnected"&&State("Not Connected")==null&&State("Connected\nDisconnected")==null;
}
