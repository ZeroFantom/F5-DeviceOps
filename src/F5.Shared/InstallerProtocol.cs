using System.Text.Json;
namespace F5.Shared;
public record InstallerRequest(string Id,string Kind,string Sha256,DateTimeOffset Expires,string? ProfileSha256=null,string? BeforeVersion=null);
public record WorkerDemand(string Id,string Kind,DateTimeOffset Expires){
    public bool Matches(string jobId,DateTimeOffset now)=>Guid.TryParseExact(jobId,"N",out _)&&Id==jobId&&
        Kind!=null&&MaintenanceJobs.NeedsAutomation(Kind)&&Expires>now&&Expires<=now.AddMinutes(50);
}
public record InstallerReply(bool Finished,string Detail);
public static class InstallerProtocol {
    /// <summary>Проверяет идентификатор, разрешённый тип и точный SHA-256 пакета.</summary>
    public static bool Valid(InstallerRequest? r)=>r!=null && Guid.TryParseExact(r.Id,"N",out _) && r.Kind!=null && CentralAssets.KindValid(r.Kind) && r.Sha256 is {Length:64} && r.Sha256.All(Uri.IsHexDigit) && (LauncherWorkflow.FromKind(r.Kind)==null ? r.ProfileSha256==null&&r.BeforeVersion==null : CentralAssets.HashValid(r.ProfileSha256)&&r.BeforeVersion is {Length:>0 and <=256}&&!r.BeforeVersion.Any(char.IsControl));
    public static void Write<T>(string path,T value){var tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";File.WriteAllText(tmp,JsonSerializer.Serialize(value));File.Move(tmp,path,true);}
    public static T Read<T>(string path){var value=JsonSerializer.Deserialize<T>(File.ReadAllText(path));if(value is null)throw new InvalidDataException("Invalid installer message");return value;}
}
