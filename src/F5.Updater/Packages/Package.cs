using StationFiles = F5.Shared.DeviceOpsDefaults.Station;
using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text.Json;
using System.Text.RegularExpressions;
using F5.Shared;

/// <summary>Проверка подписанного манифеста, путей архива и состава устанавливаемых компонентов.</summary>
static class Package {
    internal static readonly string[] Parts=["agent","service"];
    internal static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    internal const long MaxArchive=1073741824, MaxExpanded=3221225472;
    internal static bool ValidVersion(string? value)=>ReleaseVersion.UpdateCompatible(value);
    /// <summary>Читает ограниченный локальный текстовый маркер без перехода по ссылке.</summary>
    internal static string ReadText(string path,int maxBytes=65536){
        if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("Linked metadata file");
        using var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
        if(input.Length<1||input.Length>maxBytes)throw new InvalidDataException("Metadata size outside limit");
        using var reader=new StreamReader(input,System.Text.Encoding.UTF8,true);
        return reader.ReadToEnd();
    }
    internal static T Read<T>(string p)=>JsonSerializer.Deserialize<T>(ReadText(p),Json)??throw new InvalidDataException("Invalid JSON");
    /// <summary>Проверяет обязательные поля назначения до каких-либо изменений компонентов.</summary>
    internal static Target ReadTarget(string path){
        using var doc=JsonDocument.Parse(ReadText(path,8192));
        var root=doc.RootElement;
        if(root.ValueKind!=JsonValueKind.Object||
            root.EnumerateObject().GroupBy(p=>p.Name,StringComparer.OrdinalIgnoreCase).Any(g=>g.Count()!=1)||
            !root.TryGetProperty("version",out var version)||version.ValueKind!=JsonValueKind.String||
            !ValidVersion(version.GetString())||
            !root.TryGetProperty("state",out var state)||state.ValueKind!=JsonValueKind.String||
            state.GetString() is not ("queued" or "waiting" or "downloading" or "applying")||
            !root.TryGetProperty("busy",out var busy)||busy.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new InvalidDataException("Invalid rollout target");
        string? repairId=null;
        if(root.TryGetProperty("repairId",out var repair)&&repair.ValueKind!=JsonValueKind.Null){
            if(repair.ValueKind!=JsonValueKind.String||!Guid.TryParseExact(repair.GetString(),"N",out _))throw new InvalidDataException("Invalid repair identifier");
            repairId=repair.GetString();
        }
        DateTimeOffset? since=null;
        if(root.TryGetProperty("applyingSince",out var started)&&started.ValueKind!=JsonValueKind.Null){
            if(state.GetString()!="applying"||repairId!=null||started.ValueKind!=JsonValueKind.String||
               !started.TryGetDateTimeOffset(out var value)||value<=DateTimeOffset.UnixEpoch)
                throw new InvalidDataException("Invalid interrupted rollout timestamp");
            since=value;
        }
        string? attemptId=null;
        if(root.TryGetProperty("attemptId",out var attempt)&&attempt.ValueKind!=JsonValueKind.Null){
            if(attempt.ValueKind!=JsonValueKind.String||!Guid.TryParseExact(attempt.GetString(),"N",out _))throw new InvalidDataException("Invalid update attempt identifier");
            attemptId=attempt.GetString();
        }
        return new(version.GetString()!,state.GetString()!,busy.GetBoolean(),repairId,since,attemptId);
    }
    /// <summary>Проверяет сохранённый терминальный отчёт перед его повторной отправкой.</summary>
    internal static Report ReadTerminalReport(string path){
        var report=Read<Report>(path);
        if(!ValidVersion(report.Version)||report.State is not ("completed" or "failed" or "rolled-back")||
            report.Detail==null||report.Detail.Length>1000||report.RepairId!=null&&!Guid.TryParseExact(report.RepairId,"N",out _)||
            report.AttemptId!=null&&!Guid.TryParseExact(report.AttemptId,"N",out _)||report.Milestone is not (null or "received" or "verified" or "started")||
            report.Milestone=="started"&&report.State!="completed"||report.Milestone=="received"&&report.State!="failed"||
            report.Milestone=="verified"&&report.State is not ("failed" or "rolled-back")||
            report.RollbackVerified&&(report.State!="rolled-back"||report.Milestone!="verified"||report.RepairId!=null||report.AttemptId==null))throw new InvalidDataException("Invalid pending update report");
        return report;
    }
    /// <summary>Проверяет RSA-подпись и соответствие манифеста запрошенной версии и архитектуре.</summary>
    /// <param name="manifest">Исходные байты подписанного манифеста.</param>
    /// <param name="sig">Отдельная RSA-подпись.</param>
    /// <param name="publicKey">Доверенный локальный публичный RSA-ключ в XML.</param>
    /// <param name="version">Ожидаемая совместимая версия релиза.</param>
    /// <returns>Проверенный манифест; ZIP необходимо проверить отдельно по размеру и SHA-256.</returns>
    /// <exception cref="InvalidDataException">Неверная подпись или структура манифеста.</exception>
    /// <exception cref="CryptographicException">Недопустимый ключ или ошибка криптографии.</exception>
    /// <exception cref="JsonException">Повреждённый JSON манифеста.</exception>
    internal static Manifest Verify(byte[] manifest,byte[] sig,string publicKey,string version){
        using var rsa=RSA.Create();rsa.FromXmlString(ReleaseTrust.PublicKey(publicKey));
        if(rsa.KeySize<3072||!rsa.VerifyData(manifest,sig,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1))throw new InvalidDataException("Release signature invalid");
        var m=JsonSerializer.Deserialize<Manifest>(manifest,Json)??throw new InvalidDataException("Missing manifest");
        if(m.Schema!=1||m.Version!=version||!ValidVersion(version)||m.Architecture!="win-x64"||m.Size<=0||m.Size>MaxArchive||m.Sha256 is not {Length:64}||!m.Sha256.All(Uri.IsHexDigit)||m.Components==null||!m.Components.SequenceEqual(Parts))throw new InvalidDataException("Invalid signed manifest");return m;
    }
    /// <summary>Проверяет относительный путь ZIP-записи до извлечения в staging.</summary>
    /// <param name="root">Корень доверенного staging-каталога.</param>
    /// <param name="name">Недоверенное имя ZIP-записи.</param>
    /// <param name="bootstrap">Разрешить компонент updater только в пакете начальной установки.</param>
    /// <returns>Абсолютный путь внутри разрешённого компонента.</returns>
    /// <exception cref="InvalidDataException">Недопустимое имя, компонент или выход за пределы корня.</exception>
    internal static string EntryPath(string root,string name,bool bootstrap=false){
        var n=name.Replace('\\','/');var s=n.TrimEnd('/').Split('/');
        if(n.StartsWith('/')||s.Length<2||(!Parts.Contains(s[0],StringComparer.Ordinal)&&!(bootstrap&&s[0]=="updater"))||s.Any(x=>x.Length==0||x is "." or ".."||x.EndsWith('.')||x.EndsWith(' ')||x.Any(c=>c<32||":*?\"<>|".Contains(c))||Regex.IsMatch(x.Split('.')[0],@"\A(CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³])\z",RegexOptions.IgnoreCase)))throw new InvalidDataException("Invalid ZIP entry");
        var path=Path.GetFullPath(Path.Combine(root,Path.Combine(s)));if(!path.StartsWith(Path.GetFullPath(root)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("ZIP traversal");return path;
    }
    /// <summary>Извлекает проверяемые компоненты в staging с ограничениями размера и путей.</summary>
    /// <param name="archive">Путь к архиву, подпись манифеста и SHA-256 которого уже проверены.</param>
    /// <param name="root">Новый staging-каталог под контролем Updater.</param>
    /// <param name="version">Ожидаемая версия компонентов.</param>
    /// <param name="bootstrap">Разрешить компонент updater только в пакете начальной установки.</param>
    /// <exception cref="InvalidDataException">Недопустимый архив, путь, объём или версия.</exception>
    /// <exception cref="IOException">Ошибка извлечения или отсутствующий обязательный файл.</exception>
    /// <remarks>Не заменяет действующие компоненты; неполный staging должен быть проверен или удалён вызывающим кодом.</remarks>
    internal static void Extract(string archive,string root,string version,bool bootstrap=false){
        Directory.CreateDirectory(root);using var z=ZipFile.OpenRead(archive);long total=0;var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if(z.Entries.Count>30000)throw new InvalidDataException("Too many ZIP entries");
        foreach(var e in z.Entries){var path=EntryPath(root,e.FullName,bootstrap);if(!seen.Add(path)||((e.ExternalAttributes>>16)&0xF000)==0xA000||((e.ExternalAttributes&0x400)!=0))throw new InvalidDataException("Duplicate or linked ZIP entry");checked{total+=e.Length;}if(total>MaxExpanded)throw new InvalidDataException("Expanded archive exceeds limit");if(e.FullName.EndsWith('/')||e.FullName.EndsWith('\\')){Directory.CreateDirectory(path);continue;}Directory.CreateDirectory(Path.GetDirectoryName(path)!);e.ExtractToFile(path,false);}
        foreach(var part in Parts)RequireComponent(Path.Combine(root,part),part,version);
        if(bootstrap)RequireComponent(Path.Combine(root,"updater"),"updater",version,true);
    }
    /// <summary>Проверяет наличие обязательных файлов и версию компонента перед заменой или откатом.</summary>
    /// <param name="path">Каталог проверяемого компонента.</param>
    /// <param name="part">Agent или Service в фиксированном формате манифеста.</param>
    /// <param name="version">Ожидаемая версия сборок.</param>
    /// <exception cref="IOException">Каталог или обязательный файл отсутствует.</exception>
    /// <exception cref="InvalidDataException">Версия или имя сборки не соответствует ожидаемым.</exception>
    /// <remarks>Проверка состава и версии не заменяет проверку SHA-256 всех файлов.</remarks>
    internal static void RequireComponent(string path,string part,string version)=>RequireComponent(path,part,version,false);
    internal static void RequireComponent(string path,string part,string version,bool bootstrap){
        if((!Parts.Contains(part,StringComparer.Ordinal)&&!(bootstrap&&part=="updater"))||!Directory.Exists(path))throw new IOException("Missing component directory: "+part);
        var name=part=="agent"?"F5.Agent":part=="service"?"F5.Service":"F5.Updater";
        foreach(var file in new[]{name+".exe",name+".dll",name+".deps.json",name+".runtimeconfig.json","F5.Shared.dll","coreclr.dll","hostfxr.dll","hostpolicy.dll"})
            if(!File.Exists(Path.Combine(path,file)))throw new IOException("Incomplete component: "+part+"/"+file);
        foreach(var assembly in new[]{name,"F5.Shared"}){
            var metadata=System.Reflection.AssemblyName.GetAssemblyName(Path.Combine(path,assembly+".dll"));
            if(metadata.Name!=assembly||metadata.Version?.ToString(3)!=version)throw new InvalidDataException("Component version mismatch: "+part+"/"+assembly);
        }
    }
    // Only called after verification of the signed archive and extraction into protected staging.
    // A match is evidence for these two files per component, not the entire installation.
    internal static bool CoreFilesMatch(string live,string staged,string part){
        if(!Parts.Contains(part,StringComparer.Ordinal))return false;
        var name=part=="agent"?"F5.Agent":"F5.Service";
        try{
            foreach(var file in new[]{name+".exe",name+".dll"}){
                string a=Path.Combine(live,file),b=Path.Combine(staged,file);
                if((File.GetAttributes(a)&FileAttributes.ReparsePoint)!=0||(File.GetAttributes(b)&FileAttributes.ReparsePoint)!=0)return false;
                using var left=new FileStream(a,FileMode.Open,FileAccess.Read,FileShare.Read);
                using var right=new FileStream(b,FileMode.Open,FileAccess.Read,FileShare.Read);
                if(left.Length!=right.Length||left.Length is <=0 or >268435456||
                    !CryptographicOperations.FixedTimeEquals(SHA256.HashData(left),SHA256.HashData(right)))return false;
            }
            return true;
        }catch(IOException){return false;}catch(UnauthorizedAccessException){return false;}
    }
    static void CoreFilesSelfTest(){
        var root=Path.Combine(Path.GetTempPath(),"f5-core-compare-"+Guid.NewGuid().ToString("N"));
        var live=Path.Combine(root,"live");var staged=Path.Combine(root,"staged");
        try{
            Directory.CreateDirectory(live);Directory.CreateDirectory(staged);
            foreach(var name in new[]{StationFiles.AgentExecutable,"F5.Agent.dll"}){
                File.WriteAllBytes(Path.Combine(live,name),[1,2,3]);File.WriteAllBytes(Path.Combine(staged,name),[1,2,3]);
            }
            if(!CoreFilesMatch(live,staged,"agent")||CoreFilesMatch(live,staged,"updater"))throw new Exception("Core file comparison failed");
            File.WriteAllBytes(Path.Combine(live,"F5.Agent.dll"),[1,2,4]);
            if(CoreFilesMatch(live,staged,"agent"))throw new Exception("Changed core file accepted");
            File.Delete(Path.Combine(live,"F5.Agent.dll"));
            if(CoreFilesMatch(live,staged,"agent"))throw new Exception("Missing core file accepted");
        }finally{Directory.Delete(root,true);}
    }
    static void ProtocolCompatibilitySelfTest(RSA rsa){
        const string future="1.42.7";
        if(!ValidVersion(future)||ReleaseVersion.ServiceCompatible(future)||ReleaseVersion.StableV1(future))throw new Exception("Update protocol must not grant runtime capabilities");
        var good=new Manifest(1,future,"win-x64",1,new string('A',64),Parts);
        foreach(var invalid in new[]{good with{Schema=2},good with{Architecture="win-arm64"},good with{Components=["agent","service","updater"]},good with{Version="2.0.0"}}){
            var bytes=JsonSerializer.SerializeToUtf8Bytes(invalid,Json);
            var signature=rsa.SignData(bytes,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
            bool rejected=false;
            try{Verify(bytes,signature,rsa.ToXmlString(false),invalid.Version);}catch(InvalidDataException){rejected=true;}
            if(!rejected)throw new Exception("Incompatible signed protocol accepted");
        }
        var dir=Path.Combine(Path.GetTempPath(),"f5-protocol-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try{
            var path=Path.Combine(dir,"target.json");
            File.WriteAllText(path,JsonSerializer.Serialize(new Target(future,"queued",false),Json));
            if(ReadTarget(path).Version!=future)throw new Exception("Future compatible assignment rejected");
            File.WriteAllText(path,JsonSerializer.Serialize(new Report(future,"completed","fixture"),Json));
            if(ReadTerminalReport(path).Version!=future)throw new Exception("Future compatible report rejected");
        }finally{Directory.Delete(dir,true);}
        Console.WriteLine("PASS: signed protocol 1 future versions, strict schema/architecture/components and separate runtime capabilities");
    }
    internal static void SelfTest(){CoreFilesSelfTest();var root=Path.Combine(Path.GetTempPath(),"F5-updater-test");_ = EntryPath(root,"agent/F5.Agent.exe");foreach(var bad in new[]{"agent/../bad.exe","/agent/a","service/a:stream","agent/CON.exe","agent/a. ","agent//a","updater/x"}){try{EntryPath(root,bad);throw new Exception("Accepted unsafe path: "+bad);}catch(InvalidDataException){}}using var rsa=RSA.Create(3072);if(!ValidVersion("1.1.3")||!ReleaseVersion.ServiceCompatible("1.1.3")||!MaintenanceJobs.SupportsFullscreen("1.1.3")||!MaintenanceJobs.SupportsSoftwareRefresh("1.1.3")||!MaintenanceJobs.SupportsRestart("1.1.3")||!MaintenanceJobs.SupportsSteamUpdate("1.1.3")||!LauncherReview.Supports("1.1.3")||!DeviceTests.Supports("1.1.3")||!ValidVersion("1.1.2")||!ReleaseVersion.ServiceCompatible("1.1.2")||!MaintenanceJobs.SupportsFullscreen("1.1.2")||!MaintenanceJobs.SupportsSoftwareRefresh("1.1.2")||!MaintenanceJobs.SupportsRestart("1.1.2")||!MaintenanceJobs.SupportsSteamUpdate("1.1.2")||!LauncherReview.Supports("1.1.2")||!DeviceTests.Supports("1.1.2")||!ValidVersion("1.1.1")||!ReleaseVersion.ServiceCompatible("1.1.1")||!MaintenanceJobs.SupportsFullscreen("1.1.1")||!MaintenanceJobs.SupportsSoftwareRefresh("1.1.1")||!MaintenanceJobs.SupportsRestart("1.1.1")||!MaintenanceJobs.SupportsSteamUpdate("1.1.1")||!LauncherReview.Supports("1.1.1")||!DeviceTests.Supports("1.1.1")||!ValidVersion("1.1.0")||!ReleaseVersion.ServiceCompatible("1.1.0")||!MaintenanceJobs.SupportsFullscreen("1.1.0")||!MaintenanceJobs.SupportsSoftwareRefresh("1.1.0")||!MaintenanceJobs.SupportsRestart("1.1.0")||!MaintenanceJobs.SupportsSteamUpdate("1.1.0")||!LauncherReview.Supports("1.1.0")||!DeviceTests.Supports("1.1.0")||!ValidVersion("1.0.0")||!ValidVersion("0.9.9")||!ReleaseVersion.ServiceCompatible("1.0.0")||!MaintenanceJobs.SupportsFullscreen("1.0.0")||!MaintenanceJobs.SupportsSoftwareRefresh("1.0.0")||!MaintenanceJobs.SupportsRestart("1.0.0")||!MaintenanceJobs.SupportsSteamUpdate("1.0.0")||!LauncherReview.Supports("1.0.0")||!DeviceTests.Supports("1.0.0"))throw new Exception("Stable protocol compatibility");foreach(var badVersion in new[]{"0.9.4","0.9.05","0.10.0","2.0.0","1.0.0.0","1.0.0-beta","01.0.0","1.01.4","1.1.0004","1.100000.0","1.1.4 " })if(ValidVersion(badVersion))throw new Exception("Unexpected release version: "+badVersion);var stable=JsonSerializer.SerializeToUtf8Bytes(new Manifest(1,"1.0.0","win-x64",1,new string('A',64),Parts),Json);var stableSig=rsa.SignData(stable,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);Verify(stable,stableSig,rsa.ToXmlString(false),"1.0.0");foreach(var badKey in new[]{rsa.ToXmlString(true),"<!DOCTYPE a [<!ENTITY x SYSTEM 'file:///test'>]><a>&x;</a>"}){var rejected=false;try{Verify(stable,stableSig,badKey,"1.0.0");}catch(InvalidDataException){rejected=true;}catch(System.Xml.XmlException){rejected=true;}if(!rejected)throw new Exception("Accepted invalid release trust key");}foreach(var version in new[]{"1.1.0","1.1.1","1.1.2","1.1.3","1.1.4",ReleaseVersion.Current,"1.2.0","1.99.42"}){var next=JsonSerializer.SerializeToUtf8Bytes(new Manifest(1,version,"win-x64",1,new string('A',64),Parts),Json);Verify(next,rsa.SignData(next,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1),rsa.ToXmlString(false),version);}ProtocolCompatibilitySelfTest(rsa);try{Verify(stable,stableSig,rsa.ToXmlString(false),"0.9.9");throw new Exception("Manifest version substitution accepted");}catch(InvalidDataException){}var data=JsonSerializer.SerializeToUtf8Bytes(new Manifest(1,"0.9.5","win-x64",1,new string('A',64),Parts),Json);var sig=rsa.SignData(data,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);Verify(data,sig,rsa.ToXmlString(false),"0.9.5");sig[0]^=1;try{Verify(data,sig,rsa.ToXmlString(false),"0.9.5");throw new Exception("Accepted invalid signature");}catch(InvalidDataException){}}
}
