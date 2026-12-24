using StationFiles = F5.Shared.DeviceOpsDefaults.Station;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace F5.Shared;

/// <summary>Separate signed transport artifact for an administrative Updater migration.</summary>
public static class UpdaterTransitionKit {
    /// <summary>Предельный размер загружаемого архива Updater в байтах.</summary>
    public const long MaxArchive=1073741824;
    /// <summary>Предельный суммарный размер распакованных файлов Updater в байтах.</summary>
    public const long MaxExpanded=2147483648;
    /// <summary>Состав и контрольные значения комплекта перехода на новую версию Updater.</summary>
    public sealed record Manifest(int Schema,string Purpose,string Version,string Architecture,long Size,string Sha256,string UpdaterHash);
    static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    static bool Hash(string? x)=>x is {Length:64}&&x.All(Uri.IsHexDigit);
    /// <summary>Сверяет подписанный манифест с ожидаемой версией комплекта.</summary>
    public static Manifest VerifyManifest(byte[] bytes,byte[] signature,string key,string version){
        if(bytes.Length is <=0 or >16384||signature.Length is <=0 or >1024)throw new InvalidDataException("Transition metadata size");
        using var rsa=RSA.Create();rsa.FromXmlString(ReleaseTrust.PublicKey(key));
        if(!rsa.VerifyData(bytes,signature,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1))throw new InvalidDataException("Transition signature");
        using var parsed=JsonDocument.Parse(bytes);
        if(parsed.RootElement.ValueKind!=JsonValueKind.Object||parsed.RootElement.EnumerateObject().GroupBy(p=>p.Name,StringComparer.OrdinalIgnoreCase).Any(g=>g.Count()!=1))throw new InvalidDataException("Transition metadata fields");
        var m=JsonSerializer.Deserialize<Manifest>(bytes,Json);
        if(m is not {Schema:1,Purpose:"f5-updater-transition",Architecture:"win-x64",Size:>0 and <=MaxArchive}||
            m.Version!=version||!ReleaseVersion.UpdateCompatible(version)||!Hash(m.Sha256)||!Hash(m.UpdaterHash))throw new InvalidDataException("Transition manifest");
        return m;
    }
    /// <summary>Проверяет структуру и содержимое архива до извлечения.</summary>
    public static void VerifyArchive(Stream input,Manifest m,CancellationToken ct=default){
        if(!input.CanSeek||input.Position!=0||input.Length!=m.Size)throw new InvalidDataException("Transition archive size");
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);var buffer=new byte[131072];int read;
        while((read=input.Read(buffer))>0){ct.ThrowIfCancellationRequested();hash.AppendData(buffer,0,read);}
        if(!Convert.ToHexString(hash.GetHashAndReset()).Equals(m.Sha256,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Transition archive digest");
        input.Position=0;using(var z=new ZipArchive(input,ZipArchiveMode.Read,true)){
            long total=0;var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);var updater=new List<(string Path,ZipArchiveEntry Entry)>();
            if(z.Entries.Count is <=0 or >30000)throw new InvalidDataException("Transition entry count");
            foreach(var e in z.Entries){
                ct.ThrowIfCancellationRequested();var n=e.FullName;var segments=n.Split('/');
                if(segments.Length<2||segments[0] is not ("agent" or "updater")||segments.Any(s=>s.Length==0||s is "." or ".."||s.EndsWith('.')||s.EndsWith(' ')||s.Any(c=>c<32||"\\:*?\"<>|".Contains(c))||System.Text.RegularExpressions.Regex.IsMatch(s.Split('.')[0],@"\A(CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³])\z",System.Text.RegularExpressions.RegexOptions.IgnoreCase))||
                    !seen.Add(n)||((e.ExternalAttributes>>16)&0xF000)==0xA000||(e.ExternalAttributes&0x410)!=0)throw new InvalidDataException("Unsafe transition entry");
                checked{total+=e.Length;}if(total>MaxExpanded)throw new InvalidDataException("Transition expanded size");
                if(segments[0]=="updater")updater.Add((string.Join('/',segments.Skip(1)),e));
            }
            foreach(var part in new[]{"agent","updater"}){
                var name=part=="agent"?"F5.Agent":"F5.Updater";
                foreach(var f in new[]{name+".exe",name+".dll",name+".deps.json",name+".runtimeconfig.json","F5.Shared.dll","coreclr.dll","hostfxr.dll","hostpolicy.dll"})
                    if(!seen.Contains(part+"/"+f))throw new InvalidDataException("Missing transition component");
            }
            // Matches Setup.UpdaterHash: ordinal relative Windows paths, slash-normalized bytes.
            using var tree=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            foreach(var e in updater.OrderBy(x=>x.Path.Replace('/','\\'),StringComparer.Ordinal)){
                ct.ThrowIfCancellationRequested();tree.AppendData(Encoding.UTF8.GetBytes(e.Path+"\0"));
                using var f=e.Entry.Open();tree.AppendData(SHA256.HashData(f));
            }
            if(!Convert.ToHexString(tree.GetHashAndReset()).Equals(m.UpdaterHash,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Transition updater tree digest");
        }input.Position=0;
    }
    // The verified ZIP is the only source of the executable handoff kit.
    // Reverify both the archive and every extracted byte; no extra DLLs are allowed.
    /// <summary>Сверяет распакованные компоненты с ранее проверенным манифестом.</summary>
    public static void VerifyExtracted(Stream archive,Manifest manifest,string directory,CancellationToken ct=default){
        VerifyArchive(archive,manifest,ct);
        var root=Path.GetFullPath(directory);
        void NoLink(string path){if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new IOException("Linked transition kit");}
        NoLink(root);var actual=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pending=new Stack<string>();pending.Push(root);
        while(pending.Count>0){
            ct.ThrowIfCancellationRequested();var current=pending.Pop();
            foreach(var path in Directory.EnumerateFileSystemEntries(current)){
                NoLink(path);
                if(Directory.Exists(path)){pending.Push(path);continue;}
                if(!actual.Add(Path.GetRelativePath(root,path).Replace('\\','/'))||actual.Count>30000)throw new InvalidDataException("Unexpected kit files");
            }
        }
        using(var z=new ZipArchive(archive,ZipArchiveMode.Read,true)){
            foreach(var e in z.Entries){
                ct.ThrowIfCancellationRequested();if(!actual.Remove(e.FullName))throw new InvalidDataException("Missing extracted file");
                var path=Path.Combine(root,e.FullName.Replace('/',Path.DirectorySeparatorChar));
                using var f=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
                using var original=e.Open();
                if(f.Length!=e.Length||!CryptographicOperations.FixedTimeEquals(SHA256.HashData(f),SHA256.HashData(original)))throw new InvalidDataException("Extracted kit digest");
            }
        }
        if(actual.Count!=0)throw new InvalidDataException("Extra executable kit files");
        archive.Position=0;
    }
    /// <summary>Извлекает проверенный комплект и контролирует результат на диске.</summary>
    public static void ExtractVerified(Stream archive,Manifest manifest,string directory,CancellationToken ct=default){
        VerifyArchive(archive,manifest,ct);
        if(Directory.Exists(directory)||File.Exists(directory))throw new IOException("Transition extraction target exists");
        Directory.CreateDirectory(directory);
        using(var z=new ZipArchive(archive,ZipArchiveMode.Read,true)){
            foreach(var e in z.Entries){
                ct.ThrowIfCancellationRequested();
                var path=Path.Combine(directory,e.FullName.Replace('/',Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using var source=e.Open();using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
                var buffer=new byte[131072];long count=0;int n;
                while((n=source.Read(buffer))>0){ct.ThrowIfCancellationRequested();count+=n;if(count>e.Length)throw new InvalidDataException("Expanded entry length");output.Write(buffer,0,n);}
                if(count!=e.Length)throw new InvalidDataException("Expanded entry length");
                output.Flush(true);
            }
        }
        archive.Position=0;VerifyExtracted(archive,manifest,directory,ct);
    }
    /// <summary>Проверяет целостность комплекта и отказ при недопустимой структуре архива.</summary>
    public static void SelfTest(){
        using var rsa=RSA.Create(3072);using var stream=new MemoryStream();
        using(var z=new ZipArchive(stream,ZipArchiveMode.Create,true)){
            foreach(var part in new[]{"agent","updater"}){
                var n=part=="agent"?"F5.Agent":"F5.Updater";
                foreach(var name in new[]{n+".exe",n+".dll",n+".deps.json",n+".runtimeconfig.json","F5.Shared.dll","coreclr.dll","hostfxr.dll","hostpolicy.dll"}){
                    var e=z.CreateEntry(part+"/"+name);e.ExternalAttributes=0;using var f=e.Open();f.WriteByte(42);
                }
            }
        }
        var archive=stream.ToArray();using var tree=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach(var name in new[]{StationFiles.UpdaterExecutable,"F5.Updater.dll","F5.Updater.deps.json","F5.Updater.runtimeconfig.json","F5.Shared.dll","coreclr.dll","hostfxr.dll","hostpolicy.dll"}.OrderBy(x=>x,StringComparer.Ordinal)){
            tree.AppendData(Encoding.UTF8.GetBytes(name+"\0"));tree.AppendData(SHA256.HashData(new byte[]{42}));
        }
        var m=new Manifest(1,"f5-updater-transition",ReleaseVersion.Current,"win-x64",archive.Length,Convert.ToHexString(SHA256.HashData(archive)),Convert.ToHexString(tree.GetHashAndReset()));
        var bytes=JsonSerializer.SerializeToUtf8Bytes(m,Json);var sig=rsa.SignData(bytes,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
        using var input=new MemoryStream(archive);VerifyArchive(input,VerifyManifest(bytes,sig,rsa.ToXmlString(false),m.Version));
        var extracted=Path.Combine(Path.GetTempPath(),"f5-transition-"+Guid.NewGuid().ToString("N"));
        try{
            ExtractVerified(input,m,extracted);VerifyExtracted(input,m,extracted);
            var file=Path.Combine(extracted,"agent","F5.Agent.dll");
            File.WriteAllBytes(file,[43]);bool changed=false;
            try{VerifyExtracted(input,m,extracted);}catch(InvalidDataException){changed=true;}
            if(!changed)throw new Exception("Altered extracted executable accepted");
            input.Position=0;File.WriteAllBytes(file,[42]);var extra=Path.Combine(extracted,"agent","extra.dll");File.WriteAllBytes(extra,[42]);changed=false;
            try{VerifyExtracted(input,m,extracted);}catch(InvalidDataException){changed=true;}
            if(!changed)throw new Exception("Extra DLL accepted");
        }finally{if(Directory.Exists(extracted))Directory.Delete(extracted,true);}
        bool rejected=false;try{VerifyManifest(bytes,sig,rsa.ToXmlString(false),"2.0.0");}catch(InvalidDataException){rejected=true;}if(!rejected)throw new Exception("Wrong transition version accepted");
        input.Position=0;archive[0]^=1;rejected=false;try{VerifyArchive(input,m);}catch(InvalidDataException){rejected=true;}if(!rejected)throw new Exception("Tampered transition archive accepted");
        Console.WriteLine("PASS: signed full updater transition kit, tree digest and tamper rejection");
    }
}
