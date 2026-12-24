using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using F5.Shared;

// Opt-in by an administrator provisioning the exact local directory with restrictive ACL.
// Only a bounded, non-secret marker. No binaries, credentials, guest data or ACL changes.
internal static class StationStateProbe {
    static bool TrustedOwner(string? sid)=>sid is "S-1-5-18" or "S-1-5-32-544";
    static bool SafeAcl(FileSystemSecurity acl){
        if(!TrustedOwner(acl.GetOwner(typeof(SecurityIdentifier))?.Value))return false;
        foreach(FileSystemAccessRule rule in acl.GetAccessRules(true,true,typeof(SecurityIdentifier)))
            if(rule.AccessControlType==AccessControlType.Allow&&!TrustedOwner(rule.IdentityReference.Value))return false;
        return true;
    }
    static bool SafePath(string path){
        for(string? p=Path.GetFullPath(path);p!=null;p=Path.GetDirectoryName(p))
            if((File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0)return false;
        return true;
    }
    static bool Canonical(string? id)=>Guid.TryParseExact(id,"N",out var guid)&&id==guid.ToString("N");
    internal static StationStateObservation Parse(string contents,string stationId){
        var parts=contents.Split('|');
        if(parts.Length!=2||!Canonical(parts[0])||!Canonical(parts[1]))return new("unavailable");
        return parts[0]!=stationId?new("foreign-marker"):new("marker-present",parts[1]);
    }
    internal static StationStateObservation Read(string stationId){
        if(!OperatingSystem.IsWindows()||!Canonical(stationId))return new("unavailable");
        try{
            var parent=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),"F5-DeviceOps");
            var directory=Path.Combine(parent,"StationState");
            if(!Directory.Exists(directory))return new("not-configured");
            if(new DriveInfo(Path.GetPathRoot(directory)!).DriveType!=DriveType.Fixed||!SafePath(directory)||
               !SafeAcl(new DirectoryInfo(parent).GetAccessControl())||!SafeAcl(new DirectoryInfo(directory).GetAccessControl()))return new("unavailable");
            var path=Path.Combine(directory,"station-marker.txt");
            if(!File.Exists(path)){
                // Never overwrite, repair or adopt another station's marker.
                try{
                    using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
                    var bytes=Encoding.ASCII.GetBytes(stationId+"|"+Guid.NewGuid().ToString("N"));output.Write(bytes);output.Flush(true);
                }catch(IOException) when(File.Exists(path)){}
            }
            if(!SafePath(path)||!SafeAcl(new FileInfo(path).GetAccessControl()))return new("unavailable");
            using var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
            if(input.Length!=65)return new("unavailable");
            var data=new byte[65];input.ReadExactly(data);
            if(input.ReadByte()!=-1||data.Any(b=>b>127))return new("unavailable");
            return Parse(Encoding.ASCII.GetString(data),stationId);
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException or InvalidOperationException){
            return new("unavailable");
        }
    }
    internal static void SelfTest(){
        var station=new string('a',32);var marker=new string('b',32);
        if(Parse(station+"|"+marker,station)!=new StationStateObservation("marker-present",marker)||
           Parse(station+"|"+marker,new string('c',32)).State!="foreign-marker"||
           Parse(station+"|"+marker+"\n",station).State!="unavailable"||Parse("broken",station).State!="unavailable")
            throw new InvalidOperationException("StationState marker parsing");
    }
}
