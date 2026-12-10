using System.Diagnostics;
using System.Management;
using System.Globalization;

// Read-only WDDM performance counters. A single background query may be outstanding;
// unavailable/expired samples never block Agent heartbeat or become zero readings.
sealed class GpuUsageCollector {
    internal sealed record Reading(double? Gpu,long? Dedicated,long? Shared);
    sealed record Snapshot(long Tick,Dictionary<(int Pid,long Started),Reading> Values);
    Task<Snapshot>? pending;
    bool discardPending;
    internal void Reset(){discardPending=true;}
    internal Dictionary<(int Pid,long Started),Reading> Poll((int Pid,long Started)[] keys){
        Dictionary<(int Pid,long Started),Reading> result=new();
        if(pending is {IsCompleted:true} done){
            if(!discardPending&&done.IsCompletedSuccessfully&&Environment.TickCount64-done.Result.Tick<=25000)
                result=done.Result.Values;
            pending=null;discardPending=false;
        }
        if(pending==null&&keys.Length>0){discardPending=false;pending=Task.Run(()=>Read(keys));}
        return result;
    }
    static int Pid(string? name){
        if(name==null||!name.StartsWith("pid_",StringComparison.OrdinalIgnoreCase))return -1;
        var end=name.IndexOf('_',4);
        return end>4&&int.TryParse(name.AsSpan(4,end-4),NumberStyles.None,CultureInfo.InvariantCulture,out var id)?id:-1;
    }
    static bool Same((int Pid,long Started) key){
        try{using var p=Process.GetProcessById(key.Pid);return p.StartTime.ToUniversalTime().Ticks==key.Started;}catch{return false;}
    }
    static Snapshot Read((int Pid,long Started)[] keys){
        var tick=Environment.TickCount64;
        var wanted=keys.Where(Same).Select(k=>k.Pid).ToHashSet();
        var loads=new Dictionary<int,double>();
        var memory=new Dictionary<int,(long Dedicated,long Shared)>();
        bool enginesOk=false,memoryOk=false;
        try{
            using var search=new ManagementObjectSearcher("root\\cimv2","SELECT Name,UtilizationPercentage FROM Win32_PerfFormattedData_GPUPerformanceCounters_GPUEngine",new System.Management.EnumerationOptions{Timeout=TimeSpan.FromSeconds(4),ReturnImmediately=true});
            using var rows=search.Get();
            foreach(ManagementObject row in rows){using(row){
                var id=Pid(row["Name"] as string);if(!wanted.Contains(id)||row["UtilizationPercentage"]==null)continue;
                var value=Convert.ToDouble(row["UtilizationPercentage"],CultureInfo.InvariantCulture);
                if(double.IsFinite(value)&&value>=0&&value<=100)loads[id]=Math.Max(loads.GetValueOrDefault(id),value);
            }}
            enginesOk=true;
        }catch{/* Unsupported or inaccessible driver counter. */}
        try{
            using var search=new ManagementObjectSearcher("root\\cimv2","SELECT Name,DedicatedUsage,SharedUsage FROM Win32_PerfFormattedData_GPUPerformanceCounters_GPUProcessMemory",new System.Management.EnumerationOptions{Timeout=TimeSpan.FromSeconds(4),ReturnImmediately=true});
            using var rows=search.Get();
            foreach(ManagementObject row in rows){using(row){
                var id=Pid(row["Name"] as string);if(!wanted.Contains(id)||row["DedicatedUsage"]==null||row["SharedUsage"]==null)continue;
                var d=Convert.ToInt64(row["DedicatedUsage"],CultureInfo.InvariantCulture);var s=Convert.ToInt64(row["SharedUsage"],CultureInfo.InvariantCulture);
                if(d<0||s<0)continue;
                var prior=memory.GetValueOrDefault(id);memory[id]=(checked(prior.Dedicated+d),checked(prior.Shared+s));
            }}
            memoryOk=true;
        }catch{/* Preserve independently available engine data. */}
        var values=new Dictionary<(int Pid,long Started),Reading>();
        foreach(var key in keys.Where(k=>wanted.Contains(k.Pid)&&Same(k))){
            double? load=enginesOk&&loads.TryGetValue(key.Pid,out var l)?l:null;
            var hasMemory=memory.TryGetValue(key.Pid,out var m)&&memoryOk;
            values[key]=new(load,hasMemory?m.Dedicated:null,hasMemory?m.Shared:null);
        }
        return new(tick,values);
    }
}
