using F5.Shared;

static partial class Lighting {
    static string MsiCategory(string type)=>type.Trim().ToUpperInvariant() switch{
        "MSI_MB" or "MOTHERBOARD"=>"MB","MSI_VGA"=>"VGA","MSI_GPU"=>"GPU",
        "MSI_FAN"=>"FAN","MSI_LEDSTRIP"=>"LEDSTRIP","MSI_DRAM"=>"DRAM",var other=>other
    };
    static readonly HashSet<string> BoardOnly=["MB","VGA","GPU","FAN","LEDSTRIP"];
    static HashSet<string> MsiTargets(){
        var config=Path.Combine(Sdk,"msi-targets.txt");
        return File.Exists(config)
            ?File.ReadAllLines(config).Select(MsiCategory).Where(x=>x.Length>0&&!x.StartsWith('#')).ToHashSet()
            :new HashSet<string>(BoardOnly){"DRAM"};
    }
    // A fallback to a different controller must respect a station's excluded zones.
    internal static void RequireMsiTargets(string target){
        var targets=MsiTargets();
        if(target!=MaintenanceJobs.MsiRam&&!targets.Contains("MB"))
            throw new InvalidOperationException("Плата исключена настройками станции (msi-targets.txt).");
        if(target!=MaintenanceJobs.MsiBoard&&!targets.Contains("DRAM"))
            throw new InvalidOperationException("Память исключена настройками станции (msi-targets.txt).");
    }
    internal static bool MsiBoardAllowed()=>MsiTargets().Contains("MB");
    internal static bool MsiMemoryAllowed()=>MsiTargets().Contains("DRAM")&&
        !F5.AgentInternal.RgbLocal.ReserveMemory(F5.AgentInternal.RgbLocal.Observe());
}
