using System.Text.Json;
namespace F5.Shared;
public record InstallerRequest(string Id,string Kind,string Sha256,DateTimeOffset Expires);
public record InstallerReply(bool Finished,string Detail);
public static class InstallerProtocol {
    /// <summary>Проверяет идентификатор, разрешённый тип и точный SHA-256 пакета.</summary>
    public static bool Valid(InstallerRequest? r)=>r!=null && Guid.TryParseExact(r.Id,"N",out _) && r.Kind!=null && CentralAssets.KindValid(r.Kind) && r.Sha256 is {Length:64} && r.Sha256.All(Uri.IsHexDigit);
    public static void Write<T>(string path,T value){var tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";File.WriteAllText(tmp,JsonSerializer.Serialize(value));File.Move(tmp,path,true);}
    public static T Read<T>(string path){var value=JsonSerializer.Deserialize<T>(File.ReadAllText(path));if(value is null)throw new InvalidDataException("Invalid installer message");return value;}
}
