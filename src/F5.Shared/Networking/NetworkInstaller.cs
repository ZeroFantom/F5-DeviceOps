namespace F5.Shared;

// Metadata for a fixed product. No registry paths, execution arguments or URLs are accepted.
public record NetworkInstaller(string Product,string Name,string Sha256,string RuntimeSha256,string Signer,long Bytes){
    public static bool InScope(string? job,string product)=>product switch{
        "zapret"=>MaintenanceJobs.NetworkFix(job),
        "warp"=>MaintenanceJobs.WarpFix(job),
        _=>false
    };
    public bool Valid(string product)=>Product==product&&product is "zapret" or "warp"&&
        Name is {Length:>0 and <=100}&&!string.IsNullOrWhiteSpace(Name)&&!Name.Any(char.IsControl)&&
        CentralAssets.HashValid(Sha256)&&CentralAssets.HashValid(RuntimeSha256)&&CentralAssets.HashValid(Signer)&&
        Bytes is >0 and <=536870912;
}
