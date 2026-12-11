using F5.Shared;
using System.Security.Principal;
using System.Text.Json;

static class ManagedEnrollment {
    static string Source=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"F5-DeviceOps-AgentEnrollment","enrollment.json");
    internal static void Import(string folder){
        var path=Source;if(!File.Exists(path))return;
        if(new FileInfo(path).Length>8192)throw new InvalidDataException("Регистрация слишком большая");
        using var doc=JsonDocument.Parse(File.ReadAllText(path));var e=doc.RootElement;
        using var identity=WindowsIdentity.GetCurrent();
        if(e.GetProperty("schema").GetInt32()!=1||e.GetProperty("role").GetString()!="agent"||!string.Equals(e.GetProperty("machine").GetString(),Environment.MachineName,StringComparison.OrdinalIgnoreCase)||e.GetProperty("userSid").GetString()!=identity.User?.Value||e.GetProperty("expiresUtc").GetDateTimeOffset()<=DateTimeOffset.UtcNow)throw new InvalidDataException("Регистрация не соответствует пользователю, ПК или сроку действия");
        var server=e.GetProperty("server").GetString();var id=e.GetProperty("id").GetString();var token=e.GetProperty("token").GetString();
        if(!Uri.TryCreate(server,UriKind.Absolute,out var uri)||uri.Scheme!="https"||uri.IsLoopback||uri.AbsolutePath!="/"||uri.UserInfo.Length!=0||uri.Query.Length!=0||uri.Fragment.Length!=0||!Guid.TryParseExact(id,"N",out _)||token is not {Length:64}||!token.All(Uri.IsHexDigit))throw new InvalidDataException("Некорректная регистрация");
        var pin=e.TryGetProperty("tlsPin",out var trust)?trust.GetString():null;if(!LocalTls.ValidPin(pin))throw new InvalidDataException("Invalid server TLS pin");
        var settings=Path.Combine(folder,"settings.json");var expected=new Settings(uri.GetLeftPart(UriPartial.Authority),id!,token,pin);
        if(File.Exists(settings)){var current=JsonSerializer.Deserialize<Settings>(File.ReadAllText(settings));if(current!=expected)throw new InvalidDataException("У пользователя уже есть другое подключение. Требуется ручная проверка.");}
        else{var temp=Path.Combine(folder,Guid.NewGuid().ToString("N")+".tmp");try{File.WriteAllText(temp,JsonSerializer.Serialize(expected));File.Move(temp,settings);}finally{File.Delete(temp);}}
        // Settings are already committed. A transient delete failure must not block heartbeat.
        try{File.Delete(path);}catch(IOException){}catch(UnauthorizedAccessException){}
    }
}
