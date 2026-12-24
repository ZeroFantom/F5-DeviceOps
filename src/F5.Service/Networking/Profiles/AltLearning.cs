using F5.Shared;
using System.Diagnostics;
using System.Management;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace F5.Network;

// Only non-executable, allowlisted profile IDs and service outcomes leave this PC.
// An observation is never authority to run a process or to use a local script.
internal sealed class AltLearning {
    readonly object gate=new();
    readonly Dictionary<(string,string),AltCheck> recent=new();
    Task? reader;
    long next;
    (int Pid,long Started,bool Warp)? last;
    long tested;

    internal void Record(string profile,string target,bool ok,bool external){
        if(!AltCheck.Profiles.Contains(profile)||!AltCheck.Goal(target))return;
        lock(gate)recent[(profile,target)]=new(profile,target,ok,external,DateTimeOffset.UtcNow);
    }
    internal AltCheck[]? Pending(){
        lock(gate){
            var now=DateTimeOffset.UtcNow;
            foreach(var bad in recent.Where(p=>!AltCheck.Valid(p.Value,now)).Select(p=>p.Key).ToArray())recent.Remove(bad);
            return recent.Count==0?null:recent.Values.Take(32).ToArray();
        }
    }
    internal void Ack(AltCheck[]? sent){
        if(sent==null)return;
        lock(gate)foreach(var c in sent){
            var key=(c.Profile,c.Target);
            if(recent.GetValueOrDefault(key)==c)recent.Remove(key);
        }
    }

    // SHA-256 of ordered section labels and static option tokens in general (ALT..).bat
    // from the already pinned 2.0.0 release. Ignore file paths and user-specific options.
    static readonly string[] Fingerprints=[
        "6F07611E0C1CCE47F2F2668B7B50232DB40301417E89417022198B515C2C3BB8",
        "A7786E747B9E8BB2CCFD6EC060CF31A5AD152B052A459BDD1E19B7B43DFF4B41",
        "7B55134696BBB72F8A0D680B319A15AFD814C873DFD9A7DF560633104661652B",
        "C59009A9C2DBFBE6BC5CD094C9870A28EDA58D57BC966559FC9B91D3ECEEFE34",
        "08655A4FAE7B740C2A14F7435932AC588A8D3F3C7860A85E4A4944609FCF6956",
        "36F005DA6C0C43BC124C6A50289ABCCF3A36A50BE6F540EF73FF14E1616DDB46",
        "C5B1633BB542EE9604C52C8A47A97942167D23B3158D1E731AEDDF46B589671D",
        "46449276533A291CA630814A3190B48C81ABCCFBCC288BDFA7FCFC81E02EEBBB",
        "F0256AD5C986406A82AE2B218F9EDDA02D454EFDBB44CF41D1F9918E28A5EB2D",
        "C889751355828197CD4B69FACC92695E675365C1CFCFE15C824A43F248D138F4",
        "7BAD2664DE7A643B4BFFAA48A5B51E81791A95534097BF235C7A7F599EEBEC29",
        "B135E88A166E35DE26040E04A97ED105B7B8BE827143151F7A83C8307991891F",
        "42D58BD318DA9AD4E17143733531977C89081DD40159B37933706A5EA3ED3C17",
        "9543C85EA1B5770E010C4D221865226D2A4779D23BA5544EAC32E71B1C591613",
    ];
    internal static string? Match(IEnumerable<string> args){
        if(!string.Equals(AltCheck.Catalog,ZapretPackageStage.Version,StringComparison.Ordinal))return null;
        var fields=args.Where(x=>x.StartsWith("--name=",StringComparison.Ordinal)||
            x.StartsWith("--payload=",StringComparison.Ordinal)||x.StartsWith("--lua-desync=",StringComparison.Ordinal));
        var digest=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n',fields))));
        int i=Array.IndexOf(Fingerprints,digest);
        return i<0?null:AltCheck.Profiles[i];
    }
    [DllImport("shell32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern IntPtr CommandLineToArgvW(string command,out int count);
    [DllImport("kernel32.dll")]
    static extern IntPtr LocalFree(IntPtr pointer);
    static string? Recognize(int pid){
        using var search=new ManagementObjectSearcher("SELECT CommandLine FROM Win32_Process WHERE Name='winws2.exe' AND ProcessId="+pid);
        search.Options.Timeout=TimeSpan.FromSeconds(4);
        using var rows=search.Get();
        foreach(ManagementObject row in rows)using(row){
            if(row["CommandLine"] is not string {Length:>0 and <=32767} line)return null;
            var ptr=CommandLineToArgvW(line,out var count);
            if(ptr==IntPtr.Zero)return null;
            try{
                if(count is <2 or >1024)return null;
                return Match(Enumerable.Range(1,count-1).Select(i=>Marshal.PtrToStringUni(Marshal.ReadIntPtr(ptr,i*IntPtr.Size))??""));
            }finally{LocalFree(ptr);}
        }
        return null;
    }
    static (int Pid,long Started)? Single(){
        var rows=Process.GetProcessesByName("winws2").Concat(Process.GetProcessesByName("winws")).ToArray();
        try{return rows.Length==1&&rows[0].ProcessName.Equals("winws2",StringComparison.OrdinalIgnoreCase)?
            (rows[0].Id,rows[0].StartTime.ToUniversalTime().Ticks):null;}
        finally{foreach(var p in rows)p.Dispose();}
    }
    internal static bool Tunnel()=>NetworkInterface.GetAllNetworkInterfaces().Any(n=>
        n.OperationalStatus==OperationalStatus.Up&&NetworkRouting.WarpAdapter(n.Name,n.Description));

    // Do not block heartbeat or sample during a profile change. A different PID,
    // start time or tunnel invalidates pending checks.
    internal void Observe(Func<bool> available,Func<bool> allowed,CancellationToken stop){
        if(reader is {IsCompleted:false}||Environment.TickCount64<next||!available())return;
        next=Environment.TickCount64+12_000;
        reader=Task.Run(async()=>{
            try{
                if(Single() is not {} p){last=null;return;}
                bool warp=Tunnel();
                var key=(p.Pid,p.Started,warp);
                if(last==key&&Environment.TickCount64-tested<600_000)return;
                var managed=MediaNetwork.OwnedProfile(p.Pid);
                var name=managed?.Name??Recognize(p.Pid);
                if(name==null){last=key;tested=Environment.TickCount64;return;}
                bool Same()=>!stop.IsCancellationRequested&&available()&&(warp||allowed())&&Single()==p&&Tunnel()==warp;
                if(!Same())return;
                if(warp){
                    // Require a live adapter and a verified client's connected status.
                    var connected=await NetworkSetup.ObserveWarp(stop);
                    if(!Same())return;
                    if(connected)Record(name,"warp",true,managed==null);
                }else{
                    foreach(var kind in new[]{DesktopApps.Discord,DesktopApps.Youtube}){
                        if(managed?.Covers(kind)==false||!Same()||!WebsitePolicyAgent.AllowsMedia(kind))continue;
                        var ok=await MediaNetwork.Reachable(kind,stop);
                        if(!Same()||!WebsitePolicyAgent.AllowsMedia(kind))return;
                        Record(name,AltPlan.Target(kind),ok,managed==null);
                    }
                }
                last=key;tested=Environment.TickCount64;
            }catch(Exception){/* Inaccessible or ambiguous local metadata is not a failed profile. */}
        });
    }
    internal static void SelfTest(){
        var queue=new AltLearning();
        if(Match(["--name=ALT2"])!=null||Fingerprints.Length!=AltCheck.Profiles.Count||
            Fingerprints.Distinct().Count()!=Fingerprints.Length)throw new Exception("ALT identification");
        queue.Record("ALT2","discord",true,true);var first=queue.Pending();
        queue.Record("ALT2","discord",false,true);queue.Record("bad","discord",true,true);queue.Ack(first);
        if(queue.Pending() is not [{Profile:"ALT2",External:true,Ok:false}])throw new Exception("ALT retry");
        queue.Ack(queue.Pending());
        if(queue.Pending()!=null)throw new Exception("ALT acknowledgement");
        Console.WriteLine("PASS: fixed ALT catalog, manual observation boundaries and acknowledgement");
    }
}

internal sealed class AltPlan(AltLearning learning,AltHints? hints,bool warp){
    internal bool ForWarp=>warp;
    internal static string Target(string kind)=>kind==DesktopApps.Discord?"discord":"youtube";
    internal string[] Preferred(string kind){
        if(hints==null)return [];
        return (warp?hints.For("warp"):[]).Concat(hints.For(Target(kind))).Distinct().ToArray();
    }
    internal void Checked(string kind,string name,bool ok){
        try{if(!AltLearning.Tunnel())learning.Record(name,Target(kind),ok,false);}catch(NetworkInformationException){}
    }
    internal void Connected(string? profile){
        if(profile!=null&&MediaNetwork.ActiveName==profile)learning.Record(profile,"warp",true,false);
    }
}
