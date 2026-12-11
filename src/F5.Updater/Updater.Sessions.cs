using System.Runtime.InteropServices;

// Local read-only WTS observation: no user names or session IDs are transmitted.
sealed partial class Updater {
    enum SessionEvidence { Unknown, NoUserObserved, Present }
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
    static SessionEvidence LocalSessions(){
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
                if(item==SessionEvidence.Present)return item;
                if(item==SessionEvidence.Unknown)evidence=item;
            }
            return evidence;
        }catch(Exception e) when(e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or
            InvalidOperationException or ArgumentException or OverflowException){return SessionEvidence.Unknown;}
        finally{if(sessions!=IntPtr.Zero)WtsFree(sessions);}
    }
    internal static int SessionEvidenceExitCode()=>LocalSessions() switch{SessionEvidence.NoUserObserved=>0,SessionEvidence.Present=>4,_=>5};
    static bool RepairSessionClear()=>LocalSessions()==SessionEvidence.NoUserObserved;
    static void RequireRepairSessionClear(){
        if(!RepairSessionClear())throw new IOException("Repair requires no observed interactive users; WTS present or unknown");
    }
    static void SessionEvidenceSelfTest(){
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
    }
}
