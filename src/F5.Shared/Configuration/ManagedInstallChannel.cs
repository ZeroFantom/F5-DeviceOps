using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;

namespace F5.Shared;

/// <summary>Полномочия установки, передаваемые только в унаследованный канал stdin.</summary>
public sealed record ManagedInstallGrant(string Machine,string Server,string Id,string ServiceToken,
    string AgentUser,string AgentToken,string? ReleasePublicKey,string? TlsPin,SshProfile? Ssh=null);

/// <summary>Канал передачи параметров регистрации дочернему установщику без секретов в аргументах запуска.</summary>
public static class ManagedInstallChannel {
    const int MaxBytes=8192;
    /// <summary>Имя маркера незавершённой первичной установки, позволяющего продолжить регистрацию.</summary>
    public const string PendingFile="first-install.pending";
    // No grants or tokens on disk. A matching marker resumes an interrupted first install.
    /// <summary>Проверяет, можно ли продолжить прерванную первичную установку для этого идентификатора.</summary>
    public static bool Pending(string root,string id){
        var file=Path.Combine(root,PendingFile);
        if(!File.Exists(file))return false;
        if(!Guid.TryParseExact(id,"N",out _)||(File.GetAttributes(file)&FileAttributes.ReparsePoint)!=0||
            new FileInfo(file).Length!=32||File.ReadAllText(file)!=id)
            throw new InstallationFailure("Не удалось проверить журнал первого подключения. Проверьте прежнюю установку F5.");
        return true;
    }
    static bool Token(string? value)=>value is {Length:64}&&value.All(Uri.IsHexDigit);

    /// <summary>Проверяет допустимость имени локальной учётной записи Windows.</summary>
    public static bool LocalAccountName(string? name)=>name is {Length:>0 and <=20}&&
        System.Text.RegularExpressions.Regex.IsMatch(name,@"\A[\p{L}\p{Nd}_-](?:[\p{L}\p{Nd}_. -]*[\p{L}\p{Nd}_-])?\z");

    /// <summary>Проверяет назначение, разные токены ролей и допустимый сетевой адрес.</summary>
    public static bool Valid(ManagedInstallGrant? grant,string machine)=>grant!=null&&
        string.Equals(grant.Machine,machine,StringComparison.OrdinalIgnoreCase)&&
        !string.IsNullOrWhiteSpace(machine)&&BootstrapPairing.Origin(grant.Server)!=null&&
        Guid.TryParseExact(grant.Id,"N",out _)&&Token(grant.ServiceToken)&&Token(grant.AgentToken)&&
        !string.Equals(grant.ServiceToken,grant.AgentToken,StringComparison.OrdinalIgnoreCase)&&
        LocalAccountName(grant.AgentUser)&&
        LocalTls.ValidPin(grant.TlsPin)&&
        (grant.ReleasePublicKey==null||grant.ReleasePublicKey.Length<=4096)&&ValidSsh(grant.Ssh);
    static bool ValidSsh(SshProfile? ssh){try{if(ssh!=null)_=SshManagement.Validate(ssh);return true;}catch{return false;}}

    /// <summary>Отправляет один ограниченный по размеру кадр, не создавая регистрационный файл.</summary>
    public static async Task WriteAsync(Stream output,ManagedInstallGrant grant,CancellationToken ct){
        if(!Valid(grant,grant.Machine))throw new InvalidDataException("Invalid managed installation grant");
        var data=JsonSerializer.SerializeToUtf8Bytes(grant);
        try{
            if(data.Length>MaxBytes)throw new InvalidDataException("Managed installation grant too large");
            var header=new byte[4];BinaryPrimitives.WriteInt32LittleEndian(header,data.Length);
            await output.WriteAsync(header,ct);await output.WriteAsync(data,ct);await output.FlushAsync(ct);
        }finally{CryptographicOperations.ZeroMemory(data);}
    }

    /// <summary>Читает ровно один кадр и проверяет его до запуска установки.</summary>
    public static async Task<ManagedInstallGrant> ReadAsync(Stream input,string machine,CancellationToken ct){
        var header=new byte[4];await input.ReadExactlyAsync(header,ct);
        var length=BinaryPrimitives.ReadInt32LittleEndian(header);
        if(length<=0||length>MaxBytes)throw new InvalidDataException("Invalid managed installation frame");
        var data=new byte[length];
        try{
            await input.ReadExactlyAsync(data,ct);
            var grant=JsonSerializer.Deserialize<ManagedInstallGrant>(data);
            if(!Valid(grant,machine))throw new InvalidDataException("Invalid managed installation grant");
            return grant!;
        }finally{CryptographicOperations.ZeroMemory(data);}
    }

    /// <summary>Проверяет передачу полномочий, отклонение повреждённых сообщений и повторный запуск установки.</summary>
    public static async Task SelfTestAsync(){
        var grant=new ManagedInstallGrant("PC-01","https://f5.test:5275/",Guid.NewGuid().ToString("N"),
            new string('A',64),"USER",new string('B',64),null,new string('C',64));
        if(!Valid(grant with{AgentUser="Иван Петров"},"pc-01")||
            new[]{"","domain\\user","..","test.","guest ","user\n","a/b","123456789012345678901"}.Any(LocalAccountName))
            throw new InvalidOperationException("Managed local account validation failed");
        if(!Valid(grant,"pc-01")||Valid(grant,"PC-02")||Valid(grant with{AgentToken=grant.ServiceToken.ToLowerInvariant()},"PC-01")||
            Valid(grant with{Server="http://f5.test/"},"PC-01")||Valid(grant with{TlsPin="bad"},"PC-01"))
            throw new InvalidOperationException("Managed grant validation failed");
        var root=Directory.CreateTempSubdirectory("f5-incomplete-");
        try{
            if(Pending(root.FullName,grant.Id))throw new Exception("Stale pending grant");
            File.WriteAllText(Path.Combine(root.FullName,PendingFile),grant.Id);
            if(!Pending(root.FullName,grant.Id))throw new Exception("Missed incomplete installation");
            try{Pending(root.FullName,Guid.NewGuid().ToString("N"));throw new Exception("Another grant accepted");}
            catch(InstallationFailure){}
        }finally{root.Delete(true);}
        using var frame=new MemoryStream();await WriteAsync(frame,grant,CancellationToken.None);frame.Position=0;
        if(await ReadAsync(frame,"PC-01",CancellationToken.None)!=grant)throw new InvalidOperationException("Managed grant roundtrip failed");
        frame.Position=0;
        try{await ReadAsync(frame,"PC-02",CancellationToken.None);throw new InvalidOperationException("Wrong machine accepted");}catch(InvalidDataException){}
        foreach(var length in new[]{0,-1,MaxBytes+1}){
            var header=new byte[4];BinaryPrimitives.WriteInt32LittleEndian(header,length);
            using var invalid=new MemoryStream(header);
            try{await ReadAsync(invalid,"PC-01",CancellationToken.None);throw new InvalidOperationException("Bad grant frame accepted");}catch(InvalidDataException){}
        }
        using var truncated=new MemoryStream(frame.ToArray()[..^1]);
        try{await ReadAsync(truncated,"PC-01",CancellationToken.None);throw new InvalidOperationException("Truncated grant accepted");}catch(EndOfStreamException){}
        Console.WriteLine("PASS: fileless managed installation, role separation, machine binding and bounded frame");
    }
}
