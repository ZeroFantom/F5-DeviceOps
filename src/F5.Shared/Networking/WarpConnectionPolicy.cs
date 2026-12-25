using System.Text.RegularExpressions;
namespace F5.Shared;

/// <summary>Разбирает состояние и режим подключения по ответам клиента WARP.</summary>
public static class WarpConnectionPolicy {
    // Count labelled rows before interpreting values. Otherwise a known value
    // alongside an unknown or conflicting one could falsely pass validation.
    const RegexOptions Options=RegexOptions.IgnoreCase|RegexOptions.CultureInvariant|RegexOptions.NonBacktracking;
    static readonly Regex ModeRow=new(@"^(?:\([^)]*\)[ \t]*)?Mode[ \t]*:",Options);
    static readonly Regex StatusRow=new(@"^(?:(?:\([^)]*\)[ \t]*)?Status(?:[ \t]+update)?[ \t]*:|(?:Connected|Disconnected|Connecting)$)",Options);
    static readonly Regex Mode=new(@"^(?:\([^\r\n)]{1,80}\)[ \t]*)?Mode[ \t]*:[ \t]*(Warp|WarpWithDnsOverHttps|WarpWithDnsOverTls|TunnelOnly|DnsOverHttps|DnsOverTls|WarpProxy(?: on port [0-9]{1,5})?|PostureOnly)$",Options);
    static readonly Regex Status=new(@"^(?:(?:Status update|Status):[ \t]*)?(Connected|Disconnected|Connecting)$",Options);
    static string? Read(string text,Regex row,Regex syntax,string field,out string? issue){
        if(text.Length>65536){issue="Ответ клиента слишком длинный.";return null;}
        using var reader=new StringReader(text);
        string? value=null;
        while(reader.ReadLine() is {} raw){
            var line=raw.Trim(' ','\t');
            if(!row.IsMatch(line))continue;
            if(value!=null){issue=$"Клиент вернул несколько строк {field}.";return null;}
            value=line;
        }
        if(value==null){issue=$"В ответе клиента нет строки {field}.";return null;}
        var match=syntax.Match(value);
        if(!match.Success){issue=$"Не удалось распознать значение {field}.";return null;}
        issue=null;
        return match.Groups[1].Value.ToLowerInvariant();
    }
    /// <summary>Проверяет, отмечен ли в выводе режим туннеля.</summary>
    public static bool TunnelMode(string text)=>TunnelMode(text,out _);
    /// <summary>Проверяет режим туннеля и передаёт вызывающему коду причину ошибки распознавания.</summary>
    public static bool TunnelMode(string text,out string? issue){
        switch(Read(text,ModeRow,Mode,"Mode",out issue)){
            case "warp" or "warpwithdnsoverhttps" or "tunnelonly":return true;
            case "dnsoverhttps" or "dnsovertls":issue="Включён режим «Только DNS».";return false;
            case "warpwithdnsovertls":issue="Включён WARP с DNS по TLS вместо утверждённого режима.";return false;
            case "postureonly":issue="Включён режим проверки устройства без туннеля.";return false;
            case string mode when mode.StartsWith("warpproxy",StringComparison.Ordinal):issue="Включён режим прокси.";return false;
            default:return false;
        }
    }
    /// <summary>Распознаёт однозначное известное значение Mode; не разрешает произвольные режимы.</summary>
    public static string? KnownMode(string text,out string? issue)=>Read(text,ModeRow,Mode,"Mode",out issue);
    /// <summary>Проверяет именно глобальный WARP с обычным UDP DNS, а не DoH/DoT или прокси.</summary>
    public static bool UdpMode(string text)=>KnownMode(text,out _)=="warp";
    /// <summary>Извлекает состояние соединения из вывода клиента.</summary>
    public static string? State(string text)=>State(text,out _);
    /// <summary>Извлекает состояние соединения и пояснение для нераспознанного ответа.</summary>
    public static string? State(string text,out string? issue)=>Read(text,StatusRow,Status,"Status",out issue);
    /// <summary>Проверяет разбор известных форматов и обработку неоднозначных данных.</summary>
    public static bool SelfTest(){
        static bool RejectMode(string text,string message)=>!TunnelMode(text,out var reason)&&reason?.Contains(message)==true;
        static bool RejectState(string text,string message)=>State(text,out var reason)==null&&reason?.Contains(message)==true;
        return TunnelMode("(user set)\tMode: Warp\r\n")&&TunnelMode("(network policy)    Mode: WarpWithDnsOverHttps\r\n")&&TunnelMode("Mode: TunnelOnly")&&
            UdpMode("(default) Mode: Warp")&&!UdpMode("Mode: TunnelOnly")&&!UdpMode("Mode: WarpWithDnsOverHttps")&&
            !UdpMode("Mode: Warp\nMode: WarpProxy")&&!UdpMode("Mode: WarpWithDnsOverTls")&&
            RejectMode("Mode: WarpProxy on port 40000","прокси")&&RejectMode("Mode: PostureOnly","без туннеля")&&
            RejectMode("Mode: WarpProxy","прокси")&&RejectMode("Mode: DnsOverHttps","DNS")&&
            RejectMode("Mode: unknown","распознать")&&RejectMode("Other: TunnelOnly","нет строки")&&
            RejectMode("Mode:\nTunnelOnly","распознать")&&RejectMode("Mode: TunnelOnly\nMode: WarpProxy","несколько")&&
            RejectMode("(local) Mode: mystery\r\nMode: TunnelOnly","несколько")&&
            RejectMode("Mode: TunnelOnly\nMode: TunnelOnly","несколько")&&RejectMode(new string(' ',65537),"длинный")&&
            State("Status update: Connected\r\n")=="connected"&&State("Status update: Disconnected\nReason: User")=="disconnected"&&
            State("Connecting")=="connecting"&&RejectState("Not Connected","нет строки")&&
            RejectState("Status: unknown","распознать")&&RejectState("Connected\nDisconnected","несколько")&&
            RejectState("Status: Connected\nStatus update: unknown","несколько")&&
            RejectState("Status update: Disconnected\nStatus: Disconnected","несколько");
    }
}
