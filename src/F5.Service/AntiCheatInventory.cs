using Microsoft.Win32;
using F5.Shared;

// Fixed allow-list; registration evidence only. Never open binaries or change SCM/registry state.
static class AntiCheatInventory {
    static readonly (string Key,string Service)[] Rules=[
        ("vanguard-service","vgc"),("vanguard-driver","vgk"),
        ("eac-legacy","EasyAntiCheat"),("eac-eos","EasyAntiCheat_EOS"),
        ("battleye-service","BEService"),("battleye-driver","BEDaisy"),
        ("ea-javelin-service","EAAntiCheatService")
    ];
    internal static AntiCheatObservation[] Observe(Func<string,bool?> lookup)=>Rules.Select(rule=>{
        bool? found;
        try{found=lookup(rule.Service);}catch{found=null;}
        return new AntiCheatObservation(rule.Key,found switch{true=>"registered",false=>"not-detected",null=>"unknown"});
    }).ToArray();
    public static AntiCheatObservation[] Collect(){
        try{
            using var hive=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64);
            using var services=hive.OpenSubKey(@"SYSTEM\CurrentControlSet\Services",false);
            if(services==null)return Observe(_=>null);
            return Observe(name=>{using var entry=services.OpenSubKey(name,false);return entry!=null;});
        }catch{return Observe(_=>null);}
    }
    internal static void SelfTest(){
        var rows=Observe(name=>name switch{"vgc"=>true,"vgk"=>null,"BEService"=>throw new UnauthorizedAccessException(),_=>false});
        if(rows.Length!=AntiCheatCatalog.Count||rows.Select(x=>x.Key).Distinct().Count()!=rows.Length
            ||rows.Any(x=>!AntiCheatCatalog.IsKnownKey(x.Key)||!AntiCheatCatalog.IsKnownState(x.State))
            ||rows.Single(x=>x.Key=="vanguard-service").State!="registered"
            ||rows.Single(x=>x.Key=="vanguard-driver").State!="unknown"
            ||rows.Single(x=>x.Key=="battleye-service").State!="unknown"
            ||rows.Single(x=>x.Key=="eac-eos").State!="not-detected")
            throw new InvalidOperationException("Anti-cheat inventory contract failed");
    }
}
