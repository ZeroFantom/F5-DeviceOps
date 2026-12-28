using System.Runtime.InteropServices;

// Read-only WTSInfoEx snapshot; names and counters are deliberately not marshalled.
// Microsoft wtsapi32.h: WTSINFOEXW.Level at 0, aligned Level1 union at 8, size 232 on x64.
/// <summary>Ограниченный снимок WTS физической консоли без имени пользователя, домена и сетевых счётчиков.</summary>
[StructLayout(LayoutKind.Explicit,Size=232)]
internal struct GuestInternetDesktopObservation
{
    [FieldOffset(0)] internal uint Level;
    [FieldOffset(8)] internal uint Session;
    [FieldOffset(12)] internal int State;
    [FieldOffset(16)] internal int Flags;
    [FieldOffset(168)] internal long Logon;
    [FieldOffset(176)] internal long Connected;
    [FieldOffset(184)] internal long Disconnected;
    [FieldOffset(192)] internal long LastInput;
    [FieldOffset(200)] internal long Current;

    /// <summary>Разрешает только актуальный x64 WTSInfoEx уровня 1 для активной незаблокированной физической консоли Windows 10+.</summary>
    internal bool Eligible(uint console,long now,bool localConsole){
        if(!localConsole||Level!=1||Session==0||Session>int.MaxValue||Session!=console||State!=0||Flags!=1||
            Logon<=0||Connected<=0||Disconnected<0||LastInput<0||Disconnected>Connected||Current<Math.Max(Logon,Math.Max(Connected,LastInput)))return false;
        return now>0&&Current>=now-TimeSpan.FromSeconds(10).Ticks&&Current<=now+TimeSpan.FromSeconds(2).Ticks;
    }
}
