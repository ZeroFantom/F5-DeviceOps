using F5.Shared;
using System.IO.Compression;
using System.Security.Cryptography;

// The Windows station kit is data only. Never run its binaries on Linux or
// accept siblings of the server binary as input for the club signing key.
internal sealed class LinuxServerPackage : IDisposable {
    const string Manifest="F5.Linux.Assets";
    internal static readonly bool Bundled=OperatingSystem.IsLinux() &&
        typeof(LinuxServerPackage).Assembly.GetManifestResourceInfo(Manifest)!=null;
    internal static string? Kit { get; private set; }
    readonly DirectoryInfo directory;
    readonly Dictionary<string,string> expected=new(StringComparer.Ordinal);

    LinuxServerPackage(){
        using var source=typeof(LinuxServerPackage).Assembly.GetManifestResourceStream(Manifest)
            ??throw new InvalidDataException("Missing Linux release manifest");
        using var reader=new StreamReader(source);
        while(reader.ReadLine() is {} line){
            if(line.Length<=66||line[64..66]!="  "||!line[..64].All(Uri.IsHexDigit)||
                !expected.TryAdd(line[66..],line[..64]))throw new InvalidDataException("Invalid Linux release manifest");
        }
        if(expected.Count!=3||!File.Exists(Path.Combine(AppContext.BaseDirectory,"wwwroot","react","index.html")))
            throw new InvalidDataException("Incomplete Linux server package");
        directory=Directory.CreateTempSubdirectory("f5-station-");
        try{
            var installer=$"station-installer/F5-DeviceOps-{ReleaseVersion.Current}-win-x64-Updater.exe";
            using(var input=Verified(installer)){
                var path=Path.Combine(directory.FullName,installer);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write);
                input.CopyTo(output);
            }
            // Both the signed archive and its extracted files derive from the same
            // verified, private copy. Do not sign a newly opened, mutable download.
            var bundle=Path.Combine(directory.FullName,"station-bundle.zip");
            using(var input=Verified("station-bundle.zip")){
                using var output=new FileStream(bundle,FileMode.CreateNew,FileAccess.ReadWrite);
                input.CopyTo(output);output.Position=0;Extract(output,["agent/","service/"]);
            }
            using(var input=Verified("updater-bundle.zip"))Extract(input,["updater/"]);
            Kit=directory.FullName;
            if(!RemoteDeployment.ClientKitReady())throw new InvalidDataException("Invalid Windows station kit");
        }catch{Dispose();throw;}
    }

    FileStream Verified(string name){
        var path=Path.Combine(AppContext.BaseDirectory,name);
        for(string? p=path;p!=null;p=Path.GetDirectoryName(p))
            if(File.GetAttributes(p).HasFlag(FileAttributes.ReparsePoint))throw new InvalidDataException("Linked station payload");
        var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        try{
            if(input.Length is <1 or >1073741824||!expected.TryGetValue(name,out var digest)||
               !Convert.ToHexString(SHA256.HashData(input)).Equals(digest,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Windows station payload integrity check failed");
            input.Position=0;return input;
        }catch{input.Dispose();throw;}
    }

    void Extract(Stream input,string[] prefixes){
        using var zip=new ZipArchive(input,ZipArchiveMode.Read,true);
        if(zip.Entries.Count is <1 or >20000)throw new InvalidDataException("Invalid station file count");
        long total=0;
        foreach(var entry in zip.Entries){
            var name=entry.FullName;
            if(!prefixes.Any(p=>name.StartsWith(p,StringComparison.Ordinal))||name.Contains('\\')||
                name.Contains(':')||name.TrimEnd('/').Split('/').Any(s=>s is "" or "." or "..")||
                ((entry.ExternalAttributes>>16)&0xf000)==0xa000||(entry.ExternalAttributes&0x400)!=0||
                entry.Length>1073741824-total)throw new InvalidDataException("Invalid station archive entry");
            total+=entry.Length;
            if(name.EndsWith('/'))continue;
            var path=Path.Combine(directory.FullName,name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            entry.ExtractToFile(path);
        }
    }

    internal static LinuxServerPackage? Load()=>Bundled?new():null;

    public void Dispose(){
        Kit=null;
        try{directory.Delete(true);}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException){
            Console.Error.WriteLine("F5: не удалось очистить временный каталог комплекта станций.");
        }
    }
}
