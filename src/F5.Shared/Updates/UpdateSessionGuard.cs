using System.Diagnostics;
using System.Runtime.InteropServices;

namespace F5.Shared;

// Local read-only WTS observation: no user names or session IDs are transmitted.
/// <summary>Определяет состояние локального сеанса для безопасной замены компонентов.</summary>
public static class UpdateSessionGuard {
    // Shared with the Agent idle check. Names are compared in memory only.
    static readonly HashSet<string> Games=new(StringComparer.OrdinalIgnoreCase) {
        "vodka","game_scarlett_master",
        "cs2","csgo","hl","cstrike","portal2","stardew valley","terraria","dota2","valorant-win64-shipping","league of legends","fortniteclient-win64-shipping","r5apex","overwatch","overwatch2","tslgame","gta5","gta5_enhanced","gta5_legacy","rdr2","rainbowsix","rainbowsix_dx11","rainbowsix_vulkan","rocketleague","rustclient","eldenring","deadbydaylight-win64-shipping","warframe.x64","cod","cod23","cod22","modernwarfare","bf2042","bf6","thefinals","discovery","marvel-win64-shipping","minecraft.windows","javaw","fivem","robloxplayerbeta","worldoftanks","worldofwarships","aces","warhammer3","helldivers2","destiny2","palworld-win64-shipping","pathofexile","pathofexilesteam","pathofexile2","fc25","fc26","efootball","dayz_x64","arma3_x64","escapeFromTarkov","huntgame","chivalry2-win64-shipping","remnant2-win64-shipping","tekkenpolaris-win64-shipping","streetfighter6"
    };
    /// <summary>Сопоставляет имя процесса с каталогом игр для классификации активности.</summary>
    public static bool IsGame(string name)=>Games.Contains(name)||UsageCatalog.Game(name)!=null;
    [DllImport("kernel32.dll",ExactSpelling=true)]
    static extern uint WTSGetActiveConsoleSessionId();

    // WTSSessionInfo returns WTSINFOW. The first 32 bytes are DWORDs,
    // followed by 32+17+21 wide characters and 8-byte aligned FILETIMEs.
    // Read only state, session and timestamps. Do not copy identity fields.
    [StructLayout(LayoutKind.Explicit,Size=216)]
    struct SessionTimes {
        [FieldOffset(0)] public int State;
        [FieldOffset(4)] public int Session;
        [FieldOffset(176)] public long Connected;
        [FieldOffset(192)] public long Input;
        [FieldOffset(200)] public long Logon;
        [FieldOffset(208)] public long Now;
    }
    static bool ActiveConsole(int session,uint console,SessionTimes info){
        // WTSSessionInfo can report a zero LastInputTime on the active physical console.
        // Self-update checks console identity, not idleness. Reject impossible timestamps.
        var last=Math.Max(info.Input,Math.Max(info.Logon,info.Connected));
        return session>0&&session==console&&info.State==0&&info.Session==session&&
            info.Input>=0&&info.Logon>0&&info.Connected>0&&info.Now>=last;
    }
    static bool ConsoleAvailable(int session){
        if(!Environment.Is64BitProcess)return false;
        IntPtr data=IntPtr.Zero;
        try{
            if(!WtsQuery(IntPtr.Zero,session,24,out data,out var bytes)||data==IntPtr.Zero||
                bytes!=Marshal.SizeOf<SessionTimes>()||
                !ActiveConsole(session,WTSGetActiveConsoleSessionId(),Marshal.PtrToStructure<SessionTimes>(data)))return false;
        }finally{if(data!=IntPtr.Zero)WtsFree(data);}
        var processes=Process.GetProcesses();
        try{
            int agents=0;
            foreach(var p in processes){
                if(p.SessionId!=session)continue;
                var name=p.ProcessName;
                if(name.Equals("F5.Automation",StringComparison.OrdinalIgnoreCase))return false;
                if(name.Equals("F5.Agent",StringComparison.OrdinalIgnoreCase)&&++agents>1)return false;
            }
        }finally{foreach(var p in processes)p.Dispose();}
        return WTSGetActiveConsoleSessionId()==session;
    }

    enum SessionEvidence { Unknown, NoUserObserved, Present, EligibleConsole }
    [StructLayout(LayoutKind.Sequential)]
    struct WtsSession {
        internal int Id;
        internal IntPtr StationName;
        internal int State;
    }
    [DllImport("wtsapi32.dll",EntryPoint="WTSEnumerateSessionsW",ExactSpelling=true,SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    static extern bool WtsEnumerate(IntPtr server,int reserved,int version,out IntPtr sessions,out int count);
    [DllImport("wtsapi32.dll",EntryPoint="WTSQuerySessionInformationW",ExactSpelling=true,SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    static extern bool WtsQuery(IntPtr server,int session,int infoClass,out IntPtr buffer,out int bytes);
    [DllImport("wtsapi32.dll",EntryPoint="WTSFreeMemory",ExactSpelling=true)]
    static extern void WtsFree(IntPtr buffer);

    static SessionEvidence ClassifySession(int id,int state,bool queryOk,bool hasUser){
        // Session zero is reserved for services; WTSListen is a listener, not a user session.
        if(id<0||state<0||state>9)return SessionEvidence.Unknown;
        if(id==0||state==6)return SessionEvidence.NoUserObserved;
        if(!queryOk)return SessionEvidence.Unknown;
        if(hasUser)return SessionEvidence.Present;
        // Pending transitions (ConnectQuery, Shadow, Reset, Down, Init) are ambiguous.
        return state is 0 or 1 or 4 or 5?SessionEvidence.NoUserObserved:SessionEvidence.Unknown;
    }
    static SessionEvidence Combine(SessionEvidence previous,SessionEvidence row,bool eligible){
        if(previous==SessionEvidence.Unknown||row==SessionEvidence.Unknown)return SessionEvidence.Unknown;
        if(row==SessionEvidence.NoUserObserved)return previous;
        return previous==SessionEvidence.NoUserObserved&&eligible?SessionEvidence.EligibleConsole:SessionEvidence.Present;
    }
    static SessionEvidence LocalSessions(bool allowEligibleConsole=false){
        if(!OperatingSystem.IsWindows())return SessionEvidence.Unknown;
        IntPtr sessions=IntPtr.Zero;
        try{
            if(!WtsEnumerate(IntPtr.Zero,0,1,out sessions,out var count)||sessions==IntPtr.Zero||count is <1 or >4096)
                return SessionEvidence.Unknown;
            var size=Marshal.SizeOf<WtsSession>();var evidence=SessionEvidence.NoUserObserved;
            var seen=new HashSet<int>();
            for(int i=0;i<count;i++){
                var row=Marshal.PtrToStructure<WtsSession>(IntPtr.Add(sessions,checked(i*size)));
                if(!seen.Add(row.Id))return SessionEvidence.Unknown;
                var queryOk=false;var hasUser=false;
                if(row.Id>0&&row.State!=6){
                    IntPtr user=IntPtr.Zero;
                    try{
                        // WTSUserName = 5. Inspect only whether the UTF-16 value is empty.
                        // Never materialize or log the actual user name.
                        queryOk=WtsQuery(IntPtr.Zero,row.Id,5,out user,out var bytes)&&user!=IntPtr.Zero&&
                            bytes is >=2 and <=2048&&bytes%2==0&&Marshal.ReadInt16(user,bytes-2)==0;
                        if(queryOk)hasUser=Marshal.ReadInt16(user)!=0;
                    }finally{if(user!=IntPtr.Zero)WtsFree(user);}
                }
                var item=ClassifySession(row.Id,row.State,queryOk,hasUser);
                if(!allowEligibleConsole&&item==SessionEvidence.Present)return item;
                evidence=Combine(evidence,item,allowEligibleConsole&&item==SessionEvidence.Present&&row.State==0&&ConsoleAvailable(row.Id));
            }
            return evidence;
        }catch(Exception e) when(e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or
            InvalidOperationException or ArgumentException or OverflowException or System.ComponentModel.Win32Exception or UnauthorizedAccessException or NotSupportedException){return SessionEvidence.Unknown;}
        finally{if(sessions!=IntPtr.Zero)WtsFree(sessions);}
    }
    // Existing repair, SSH and diagnostic callers keep the strict no-user policy.
    /// <summary>Преобразует результат проверки сеанса в код завершения для вызывающего процесса.</summary>
    public static int SessionEvidenceExitCode()=>LocalSessions() switch{SessionEvidence.NoUserObserved=>0,SessionEvidence.Present=>4,_=>5};
    /// <summary>Определяет допустимость обновления на основании наблюдаемых локальных сеансов.</summary>
    public static bool SelfUpdateAllowed()=>LocalSessions(true) is SessionEvidence.NoUserObserved or SessionEvidence.EligibleConsole;
    /// <summary>Проверяет классификацию процессов и решения для различных состояний сеанса.</summary>
    public static void SelfTest(){
        var now=TimeSpan.FromHours(2).Ticks;
        var times=new SessionTimes{Session=1,State=0,Connected=1,Logon=1,Now=now,Input=now};
        if(!ActiveConsole(1,1,times)||ActiveConsole(1,2,times)||!ActiveConsole(1,1,times with{Input=0})||
            ActiveConsole(1,1,times with{Input=-1})||ActiveConsole(1,2,times with{Input=0})||
            ActiveConsole(1,1,times with{Input=0,State=4})||ActiveConsole(1,1,times with{Input=0,Logon=0})||
            ActiveConsole(1,1,times with{Logon=now+1})||ActiveConsole(1,1,times with{Connected=now+1})||
            ActiveConsole(1,1,times with{Input=times.Input+1})||ActiveConsole(1,1,times with{State=4})||
            ActiveConsole(1,1,times with{Now=0})||ActiveConsole(1,1,times with{Session=2})||
            Combine(SessionEvidence.NoUserObserved,SessionEvidence.Present,true)!=SessionEvidence.EligibleConsole||
            Combine(SessionEvidence.EligibleConsole,SessionEvidence.Present,true)!=SessionEvidence.Present||
            Combine(SessionEvidence.EligibleConsole,SessionEvidence.Unknown,false)!=SessionEvidence.Unknown||
            Combine(SessionEvidence.NoUserObserved,SessionEvidence.Present,false)!=SessionEvidence.Present||
            !IsGame("CS2")||!IsGame("Dota2")||IsGame("explorer"))
            throw new Exception("Interactive updater console evidence failed");
        if(ClassifySession(0,0,false,false)!=SessionEvidence.NoUserObserved||
           ClassifySession(65536,6,false,false)!=SessionEvidence.NoUserObserved||
           ClassifySession(1,0,true,true)!=SessionEvidence.Present||
           ClassifySession(2,4,true,true)!=SessionEvidence.Present||
           ClassifySession(1,0,true,false)!=SessionEvidence.NoUserObserved||
           ClassifySession(1,0,false,false)!=SessionEvidence.Unknown||
           ClassifySession(1,2,true,false)!=SessionEvidence.Unknown||
           ClassifySession(1,9,true,false)!=SessionEvidence.Unknown||
           ClassifySession(1,10,true,false)!=SessionEvidence.Unknown||
           ClassifySession(-1,0,true,false)!=SessionEvidence.Unknown)
            throw new Exception("WTS session evidence classification failed");
        Console.WriteLine("PASS: strict repair policy, single active console and immediate signed updater eligibility");
    }
}
