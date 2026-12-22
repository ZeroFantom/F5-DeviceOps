using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using F5.Shared;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Session;
using static F5.Shared.RestartEvidenceRules;

// User32 records the provider host. A nearby local WMI call is supporting evidence,
// not proof. Only retain shutdown requests, never the command, account or arguments.
internal sealed class ShutdownClients(string path) {
    sealed record Call(DateTimeOffset At,int Pid,string? Name);
    static readonly Guid Provider=new("1418ef04-b0b4-4623-bf7e-d74ab47bbdaa");
    static readonly Regex Shutdown=new(@"\bExecMethod(?:Async)?\b.*\bWin32_OperatingSystem\b.*\b(?:Reboot|Shutdown|Win32Shutdown|Win32ShutdownTracker)\b",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    readonly object gate=new();
    Call[]? calls;
    Call[] Load(){
        if(calls!=null)return calls;
        try{
            if(File.Exists(path)&&new FileInfo(path).Length<=65536)
                calls=JsonSerializer.Deserialize<Call[]>(File.ReadAllBytes(path))?
                    .Where(x=>x!=null&&x.Pid>0&&(x.Name==null||ProcessName(x.Name))).TakeLast(64).ToArray();
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException){}
        return calls??=[];
    }
    void Record(Call call){
        lock(gate){
            calls=Load().Where(x=>x.At>=call.At.AddDays(-7)).Append(call).TakeLast(64).ToArray();
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp=path+".tmp";
            File.WriteAllBytes(temp,JsonSerializer.SerializeToUtf8Bytes(calls));
            File.Move(temp,path,true);
        }
    }
    internal RestartEvidence[] Match(RestartEvidence[] events){
        if(!events.Any(e=>e.Process=="wmiprvse.exe"))return events;
        Call[] snapshot;
        lock(gate)snapshot=Load();
        static bool Near(Call call,RestartEvidence e)=>e.Process=="wmiprvse.exe"&&
            call.At<=e.At&&e.At-call.At<=TimeSpan.FromSeconds(3)&&(e.BootAt==null||call.At>=e.BootAt);
        return events.Select(e=>{
            var matches=snapshot.Where(c=>Near(c,e)).Take(2).ToArray();
            if(matches.Length!=1||events.Count(row=>Near(matches[0],row))!=1)return e;
            return e with{WmiClientPid=matches[0].Pid,WmiClientProcess=matches[0].Name};
        }).ToArray();
    }
    static string? Name(int pid,DateTimeOffset at,long created){
        try{
            using var process=Process.GetProcessById(pid);
            var name=process.ProcessName.ToLowerInvariant()+".exe";
            // A short-lived client may already have exited and its PID been reused.
            var started=process.StartTime.ToUniversalTime();
            return started<=at.UtcDateTime&&(created==0||created==started.ToFileTimeUtc())&&ProcessName(name)?name:null;
        }catch(Exception e) when(e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException){return null;}
    }
    void Observe(TraceEvent e){
        if(e.ProviderGuid!=Provider||(int)e.ID!=11)return;
        string? Value(string key)=>e.PayloadByName(key)?.ToString();
        if(Value("Operation") is not {Length:<=4096} op||!Shutdown.IsMatch(op))return;
        var local=Value("IsLocal");
        if(local is not ("1" or "True" or "true")&&
            (local!=null||!string.Equals(Value("ClientMachine")?.TrimStart('\\'),Environment.MachineName,StringComparison.OrdinalIgnoreCase)))return;
        if(!int.TryParse(Value("ClientProcessId"),out var pid)||pid<=0)return;
        long.TryParse(Value("ClientProcessCreationTime"),out var created);
        var at=new DateTimeOffset(e.TimeStamp.ToUniversalTime());
        Record(new(at,pid,Name(pid,at,created)));
    }
    internal void Watch(ILogger log,CancellationToken ct){
        if(!OperatingSystem.IsWindows()||ct.IsCancellationRequested)return;
        try{
            using var session=new TraceEventSession("F5-DeviceOps-WMI-"+Environment.ProcessId);
            session.StopOnDispose=true;
            session.Source.Dynamic.All+=Observe;
            session.EnableProvider(Provider,TraceEventLevel.Informational,ulong.MaxValue,new TraceEventProviderOptions{EventIDsToEnable=[11]});
            using var stop=ct.Register(()=>{try{session.Stop();}catch{}});
            if(!ct.IsCancellationRequested)session.Source.Process();
        }catch(Exception e){if(!ct.IsCancellationRequested)log.LogWarning("WMI shutdown observation unavailable: {Type}",e.GetType().Name);}
    }
    internal static void SelfTest(string folder,RestartEvidence e){
        if(!Shutdown.IsMatch(@"Start IWbemServices::ExecMethod - root\cimv2 : Win32_OperatingSystem=@::Win32Shutdown")||
            Shutdown.IsMatch("ExecMethod Win32_Process::Create")||Shutdown.IsMatch("ExecQuery Win32_OperatingSystem"))
            throw new Exception("WMI shutdown filter");
        var path=Path.Combine(folder,"clients.json");
        var cache=new ShutdownClients(path);
        cache.Record(new(e.At.AddSeconds(-1),4212,"client.exe"));
        var enriched=new ShutdownClients(path).Match([e]).Single();
        if(enriched.WmiClientProcess!="client.exe"||enriched.WmiClientPid!=4212||
            Merge([e],[enriched],e.At).Single()!=enriched||Merge([enriched],[e],e.At).Single()!=enriched||
            cache.Match([e with{BootAt=e.At}])[0].WmiClientPid!=null||
            cache.Match([e,e with{RecordId=55}])[0].WmiClientPid!=null)throw new Exception("WMI shutdown match");
        cache.Record(new(e.At,42,null));
        if(cache.Match([e])[0]!=e)throw new Exception("Ambiguous WMI shutdown");
    }
}
