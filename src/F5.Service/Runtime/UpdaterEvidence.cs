using StationFiles = F5.Shared.DeviceOpsDefaults.Station;
using System.Reflection;
using System.Text.Json;
using F5.Shared;

internal static class UpdaterEvidence {
    sealed record Receipt(int Schema,string Version,string Sha256,string UpdaterHash);
    sealed record Result(int Schema,string Version,string State);
    static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    static bool Present(string path){
        try{
            if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new IOException("Linked updater evidence");
            return true;
        }catch(FileNotFoundException){return false;}catch(DirectoryNotFoundException){return false;}
    }
    static T Read<T>(string path) where T:class{
        if(!Present(path))throw new IOException("Missing updater evidence");
        using var f=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
        if(f.Length<1||f.Length>8192)throw new InvalidDataException("Updater evidence size");
        return JsonSerializer.Deserialize<T>(f,Json)??throw new InvalidDataException("Updater evidence JSON");
    }
    internal static UpdaterObservation Observe(string root){
        string? version=null;
        try{
            if(!Present(root))return new(null,"missing");
            var up=Path.Combine(root,"updater");if(!Present(up))return new(null,"missing");
            var bin=Path.Combine(up,"bin");
            if(Present(bin)){
                var dll=Path.Combine(bin,"F5.Updater.dll");
                if(Present(dll)){
                    var info=AssemblyName.GetAssemblyName(dll);
                    if(info.Name!="F5.Updater"||info.Version==null||info.Version.Build<0)throw new InvalidDataException("Updater assembly identity");
                    version=info.Version.ToString(3);
                    if(!ReleaseVersion.UpdateCompatible(version)){version=null;throw new InvalidDataException("Updater version unsupported");}
                    if(!Present(Path.Combine(bin,StationFiles.UpdaterExecutable)))throw new IOException("Updater executable missing");
                }
            }
            if(Present(Path.Combine(up,"self-repair.json")))return new(version,"recovery-required");
            var self=Path.Combine(up,"self-stage");var pending=Path.Combine(self,"pending");
            UpdaterObservation Terminal(string path){
                var r=Read<Result>(path);var value=new UpdaterObservation(version,r.State,r.Version);
                return r.Schema==1&&r.State is ("completed" or "rolled-back")&&UpdaterObservation.Valid(value)?value:new(version,"unconfirmed");
            }
            if(Present(self)&&Present(pending)){
                var terminal=Path.Combine(pending,"handoff-result.json");
                if(Present(terminal))return Terminal(terminal);
                var r=Read<Receipt>(Path.Combine(pending,"verified.json"));
                if(r.Schema!=1||r.Sha256 is not {Length:64}||r.UpdaterHash is not {Length:64}||!r.Sha256.All(Uri.IsHexDigit)||!r.UpdaterHash.All(Uri.IsHexDigit))
                    throw new InvalidDataException("Updater stage receipt");
                var value=new UpdaterObservation(version,Present(Path.Combine(pending,"attempt.json"))?"attempt-pending":"staged",r.Version);
                return UpdaterObservation.Valid(value)?value:new(version,"unconfirmed");
            }
            if(Present(self)&&Present(Path.Combine(self,"last-result.json")))return Terminal(Path.Combine(self,"last-result.json"));
            return version==null?new(null,"missing"):new(version,"idle");
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or BadImageFormatException or InvalidDataException or JsonException or ArgumentException){return new(version,"unconfirmed");}
    }
    internal static void SelfTest(){
        UpdaterObservation.SelfTest();var root=Path.Combine(Path.GetTempPath(),"f5-updater-evidence-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try{
            if(Observe(root)!=new UpdaterObservation(null,"missing"))throw new Exception("Absent updater evidence");
            var up=Path.Combine(root,"updater");Directory.CreateDirectory(up);
            File.WriteAllText(Path.Combine(up,"self-repair.json"),"{}");
            if(Observe(root)!=new UpdaterObservation(null,"recovery-required"))throw new Exception("Interrupted updater evidence");
            File.Delete(Path.Combine(up,"self-repair.json"));
            var bin=Path.Combine(up,"bin");Directory.CreateDirectory(bin);File.WriteAllText(Path.Combine(bin,"F5.Updater.dll"),"invalid");
            if(Observe(root)!=new UpdaterObservation(null,"unconfirmed"))throw new Exception("Invalid updater assembly evidence");
        }finally{Directory.Delete(root,true);}
        Console.WriteLine("PASS: updater observation and interrupted replacement evidence");
    }
}
