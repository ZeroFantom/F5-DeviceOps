using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

namespace F5.AgentInternal;

// Read-only check for an existing vendor window, never authorization to start a process.
// Callers still own the job, publisher, image, UI and idle/guest checks.
internal static class UnsplitConsole {
    const int TokenPrivileges=3,TokenStatistics=10,TokenSessionId=12,TokenElevationType=18,TokenElevation=20,
        TokenHasRestrictions=21,TokenIntegrityLevel=25,TokenUIAccess=26,TokenIsAppContainer=29,TokenIsRestricted=40;
    const int DefaultToken=1;
    const string HighIntegrity="S-1-16-12288";
    [StructLayout(LayoutKind.Sequential)]
    struct Statistics {
        public long Id,AuthenticationId,Expires;
        public int Type,ImpersonationLevel,Charged,Available,Groups,Privileges;
        public long Modified;
    }
    readonly record struct Access(bool Filtered,bool Administrator,string EnabledGroups,string Privileges);
    readonly record struct Owner(string? Sid,long Logon,int Session,int ElevationType,int Elevated,string Integrity,Access Rights);

    [DllImport("user32.dll")] static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window,out int pid);
    [DllImport("kernel32.dll")] static extern SafeProcessHandle OpenProcess(uint access,bool inherit,int pid);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern bool QueryFullProcessImageNameW(SafeProcessHandle process,uint flags,StringBuilder name,ref uint size);
    [DllImport("advapi32.dll")]
    static extern bool OpenProcessToken(SafeProcessHandle process,uint access,out SafeAccessTokenHandle token);
    [DllImport("advapi32.dll")]
    static extern bool GetTokenInformation(SafeAccessTokenHandle token,int info,out int value,int size,out int bytes);
    [DllImport("advapi32.dll")]
    static extern bool GetTokenInformation(SafeAccessTokenHandle token,int info,out Statistics value,int size,out int bytes);
    [DllImport("advapi32.dll")]
    static extern bool GetTokenInformation(SafeAccessTokenHandle token,int info,IntPtr value,int size,out int bytes);
    [DllImport("advapi32.dll")]
    static extern bool GetTokenInformation(SafeAccessTokenHandle token,int info,[Out] byte[] value,int size,out int bytes);

    static Owner? Read(int pid,string? image=null){
        const uint QueryLimitedInformation=0x1000,TokenQuery=8;
        using var process=OpenProcess(QueryLimitedInformation,false,pid);
        if(process.IsInvalid)return null;
        if(image!=null){
            var path=new StringBuilder(1024);
            var size=(uint)path.Capacity;
            if(!QueryFullProcessImageNameW(process,0,path,ref size)||
                !string.Equals(path.ToString(),image,StringComparison.OrdinalIgnoreCase))return null;
        }
        if(!OpenProcessToken(process,TokenQuery,out var token))return null;
        using(token){
            int Value(int info)=>GetTokenInformation(token,info,out int value,sizeof(int),out var n)&&n==sizeof(int)?value:-1;
            int length=Marshal.SizeOf<Statistics>();
            if(!GetTokenInformation(token,TokenStatistics,out Statistics stats,length,out var bytes)||bytes!=length||stats.Type!=1||
                Value(TokenIsRestricted)!=0||Value(TokenUIAccess)!=0||Value(TokenIsAppContainer)!=0)return null;
            // Unlike the DWORD elevation and UIAccess flags this is a single BOOLEAN.
            if(!GetTokenInformation(token,TokenHasRestrictions,out int filtered,sizeof(int),out bytes)||bytes!=1)return null;
            using var identity=new WindowsIdentity(token.DangerousGetHandle());
            var groups=identity.Groups;
            if(groups==null||stats.Privileges is <1 or >128)return null;
            // TokenPrivileges is a DWORD count and an array of 12-byte LUID_AND_ATTRIBUTES.
            // Compare the actual entries, not just how many privileges are present.
            var privileges=new byte[4+stats.Privileges*12];
            if(!GetTokenInformation(token,TokenPrivileges,privileges,privileges.Length,out bytes)||bytes!=privileges.Length||
                BitConverter.ToInt32(privileges)!=stats.Privileges)return null;
            var access=new Access((filtered&0xff)!=0,groups.Contains(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid,null)),
                string.Join(",",groups.Select(g=>g.Value).Order(StringComparer.Ordinal)),Convert.ToHexString(privileges));
            // TOKEN_MANDATORY_LABEL contains a SID_AND_ATTRIBUTES followed by the SID.
            const int capacity=128;
            var buffer=Marshal.AllocHGlobal(capacity);
            try{
                if(!GetTokenInformation(token,TokenIntegrityLevel,buffer,capacity,out bytes)||bytes>capacity||bytes<2*IntPtr.Size+12)return null;
                var sid=Marshal.ReadIntPtr(buffer);
                if(sid==IntPtr.Zero)return null;
                return new(identity.User?.Value,stats.AuthenticationId,Value(TokenSessionId),
                    Value(TokenElevationType),Value(TokenElevation),new SecurityIdentifier(sid).Value,access);
            }finally{Marshal.FreeHGlobal(buffer);}
        }
    }
    static bool SameLogon(int? lua,int session,Owner? agent,Owner? shell,Owner? target){
        if(lua!=0||session<=0||agent is not {Sid.Length:>0,Logon:not 0,ElevationType:DefaultToken,Elevated:1,Integrity:HighIntegrity} owner||
            owner.Session!=session||owner!=target||shell is not { Rights:{Filtered:false,Administrator:true} } explorer)return false;
        // StandardAgent can run SAFER NormalUser in the same console as an unfiltered
        // Explorer. In that case the client must carry precisely the Agent's lower rights.
        return owner.Rights is {Filtered:true,Administrator:false}
            ?owner with{Rights=explorer.Rights}==explorer
            :owner==explorer;
    }

    static bool Inspect(Process? target){
        if(!OperatingSystem.IsWindows())return false;
        try{
            if(!Automation.Program.DesktopReady())return false;
            using var impersonated=WindowsIdentity.GetCurrent(true);
            if(impersonated!=null)return false;
            using var machine=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64);
            using var policy=machine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System");
            if(policy?.GetValue("EnableLUA") is not int lua||lua!=0)return false;
            using var self=Process.GetCurrentProcess();
            var hwnd=GetShellWindow();
            if(hwnd==IntPtr.Zero||GetWindowThreadProcessId(hwnd,out var pid)==0||pid<=0||pid==self.Id)return false;
            if(target!=null&&(target.Id==pid||target.Id==self.Id||target.HasExited||target.SessionId!=self.SessionId))return false;
            var path=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe");
            var agent=Read(self.Id);
            return SameLogon(lua,self.SessionId,agent,Read(pid,path),target==null?agent:Read(target.Id))&&
                (target==null||!target.HasExited)&&hwnd==GetShellWindow()&&
                GetWindowThreadProcessId(hwnd,out var current)!=0&&current==pid&&Automation.Program.DesktopReady();
        }catch(Exception e) when(e is not OutOfMemoryException){return false;}
    }
    internal static bool Agent()=>Inspect(null);
    internal static bool Matches(Process target)=>target!=null&&Inspect(target);

    internal static void SelfTest(){
        var valid=new Owner("user",123,2,DefaultToken,1,HighIntegrity,new(false,true,"users,admins","full"));
        var limited=valid with{Rights=new(true,false,"users","normal")};
        if(!SameLogon(0,2,limited,valid,limited)||SameLogon(0,2,limited,valid,valid)||SameLogon(0,2,valid,valid,limited)||
            SameLogon(0,2,limited,valid,limited with {Rights=limited.Rights with{Privileges="other"}})||
            SameLogon(0,2,limited,valid,limited with {Rights=limited.Rights with{EnabledGroups="other"}})||
            SameLogon(0,2,limited,valid with{Logon=2},limited)||SameLogon(0,2,limited,limited,limited))
            throw new Exception("Different vendor and Agent rights");
        if(!SameLogon(0,2,valid,valid,valid)||SameLogon(1,2,valid,valid,valid)||SameLogon(null,2,valid,valid,valid)||
            SameLogon(0,0,valid,valid,valid)||SameLogon(0,1,valid,valid,valid)||SameLogon(0,2,null,null,null)||
            SameLogon(0,2,valid,null,valid)||SameLogon(0,2,valid,valid,null)||
            SameLogon(0,2,valid,valid with{Logon=456},valid)||SameLogon(0,2,valid,valid,valid with{Sid="other"})||
            SameLogon(0,2,valid,valid,valid with{Session=3}))throw new Exception("Console identity mismatch");
        foreach(var invalid in new[]{valid with{ElevationType=2},valid with{ElevationType=3},valid with{Elevated=0},
            valid with{Integrity="S-1-16-8192"},valid with{Sid=null},valid with{Logon=0}})
            if(SameLogon(0,2,invalid,invalid,invalid)||SameLogon(0,2,valid,invalid,valid)||SameLogon(0,2,valid,valid,invalid))
                throw new Exception("Invalid console token accepted");
    }
}
