using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;

internal static partial class UcalSoftware {
    internal sealed class PendingSetup:IOException {}
    internal interface ISetup:IDisposable {
        Task<int?> Start(CancellationToken cancel);
    }
    // A service started as a local administrator, or a worker impersonating
    // another account, must not install into that user's profile.
    internal static bool ServiceContext(){
        if(!OperatingSystem.IsWindows()||!Environment.Is64BitProcess)return false;
        using var thread=WindowsIdentity.GetCurrent(true);
        using var identity=WindowsIdentity.GetCurrent();
        using var current=Process.GetCurrentProcess();
        return thread==null&&identity.IsSystem&&current.SessionId==0;
    }
    const string SystemSid="S-1-5-18",Admins="S-1-5-32-544";
    const string TrustedInstaller="S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464";
    static bool Trusted(string? sid)=>sid is SystemSid or Admins or TrustedInstaller;
    static bool SafeAcl(FileSystemSecurity acl){
        var descriptor=new RawSecurityDescriptor(acl.GetSecurityDescriptorBinaryForm(),0);
        if(!Trusted(descriptor.Owner?.Value)||descriptor.DiscretionaryAcl==null)return false;
        const FileSystemRights write=FileSystemRights.Write|FileSystemRights.Delete|FileSystemRights.DeleteSubdirectoriesAndFiles|
            FileSystemRights.ChangePermissions|FileSystemRights.TakeOwnership;
        foreach(GenericAce ace in descriptor.DiscretionaryAcl){
            if((ace.AceFlags&AceFlags.InheritOnly)!=0)continue;
            if(ace is not CommonAce entry)return false;
            if(entry.AceQualifier!=AceQualifier.AccessAllowed||Trusted(entry.SecurityIdentifier.Value))continue;
            // Include generic write / all masks even on an unmapped descriptor.
            if((entry.AccessMask&((int)write|0x50000000))!=0)return false;
        }
        return true;
    }
    internal static void ProtectedFolder(string path){
        RequireFolder(path);
        if(new DriveInfo(Path.GetPathRoot(path)!).DriveType!=DriveType.Fixed||
           !SafeAcl(new DirectoryInfo(path).GetAccessControl()))throw new UnauthorizedAccessException();
    }
    static void ProtectedFile(string path){
        if((File.GetAttributes(path)&(FileAttributes.Directory|FileAttributes.ReparsePoint|FileAttributes.Device))!=0||
           !SafeAcl(new FileInfo(path).GetAccessControl()))throw new UnauthorizedAccessException();
    }
    // The cache command and installation never share an executable path.
    // Reject tampering, even if an official replacement could be downloaded.
    static async Task<byte[]> PackageBytes(Package pin,CancellationToken ct){
        var dir=Operations.Root;
        try{
            foreach(var folder in new[]{"cache","redragon"}){
                dir=Path.Combine(dir,folder);
                ProtectedFolder(dir);
            }
            var zip=Path.Combine(dir,pin.Archive);
            ProtectedFile(zip);
            await using var file=new FileStream(zip,FileMode.Open,FileAccess.Read,FileShare.Read);
            SingleFile(file);
            if(file.Length!=pin.ZipBytes)throw new InvalidDataException();
            return await ReadBounded(file,pin.ZipBytes,ct);
        }catch(Exception ex) when(ex is FileNotFoundException or DirectoryNotFoundException){
            // No local package: use the same fixed, HTTPS-only source and pins.
            return await Download(pin,ct);
        }
    }
    // This private path is intentionally fixed. An abandoned staging directory
    // blocks another launch after a timeout, a crash or a service restart.
    static string Workspace=>Path.Combine(Operations.Root,"ucal-install");
    static void CheckRoot(){
        if(!ServiceContext())throw new UnauthorizedAccessException();
        var pf=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if(string.IsNullOrEmpty(pf)||!string.Equals(Path.GetDirectoryName(Operations.Root),pf,StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException();
        ProtectedFolder(pf);
        ProtectedFolder(Operations.Root);
    }
    static void CreateWorkspace(){
        try{File.GetAttributes(Workspace);throw new PendingSetup();}
        catch(FileNotFoundException){}
        var acl=new DirectorySecurity();
        acl.SetAccessRuleProtection(true,false);
        acl.SetOwner(new SecurityIdentifier(SystemSid));
        foreach(var sid in new[]{SystemSid,Admins})
            acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid),FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow));
        new DirectoryInfo(Workspace).Create(acl);
        ProtectedFolder(Workspace);
        if(Directory.EnumerateFileSystemEntries(Workspace).Any())throw new IOException();
    }
    static ProcessStartInfo StartInfo(Package pin){
        var info=new ProcessStartInfo(Path.Combine(Workspace,pin.Installer)){
            UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Workspace
        };
        info.Environment["TEMP"]=info.Environment["TMP"]=Workspace;
        // Inno Setup: deselect the optional desktop icon if the package exposes
        // this task. Never remove a link or alter an interactive desktop here.
        foreach(var arg in new[]{"/SILENT","/NORESTART","/RESTARTEXITCODE=3010","/SP-","/NOCLOSEAPPLICATIONS",
            "/NORESTARTAPPLICATIONS","/MERGETASKS=!desktopicon"})info.ArgumentList.Add(arg);
        return info;
    }
    static void ConfirmSetup(FileStream file,Package pin){
        SingleFile(file);
        file.Position=0;
        if(file.Length!=pin.SetupBytes||Convert.ToHexString(SHA256.HashData(file))!=pin.SetupSha)
            throw new InvalidDataException();
    }
    sealed class Setup(Package pin):ISetup {
        FileStream? held;
        bool preserve,created,started;
        readonly string path=Path.Combine(Workspace,pin.Installer);
        internal void Write(byte[] bytes){
            CreateWorkspace();
            using(var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                created=true;
                SingleFile(output);
                output.Write(bytes);
                output.Flush(true);
            }
            ProtectedFile(path);
            held=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
            ConfirmSetup(held,pin);
        }
        public async Task<int?> Start(CancellationToken cancel){
            if(held==null||started)throw new InvalidOperationException();
            started=true;
            CheckRoot();
            ProtectedFolder(Workspace);
            ProtectedFile(path);
            if(!Directory.EnumerateFileSystemEntries(Workspace).SequenceEqual(new[]{path},StringComparer.OrdinalIgnoreCase))
                throw new IOException();
            ConfirmSetup(held,pin);
            var info=StartInfo(pin);
            cancel.ThrowIfCancellationRequested();
            using var process=Process.Start(info)??throw new IOException();
            preserve=true;
            // Do not abort a running installer. Leave the protected staging area
            // untouched if process completion could not be established.
            try{await process.WaitForExitAsync().WaitAsync(TimeSpan.FromMinutes(3));}
            catch(TimeoutException){return null;}
            var code=process.ExitCode;
            preserve=false;
            return code;
        }
        public void Dispose(){
            held?.Dispose();
            held=null;
            if(preserve||!created)return;
            created=false;
            try{
                CheckRoot();
                ProtectedFolder(Workspace);
                ProtectedFile(path);
                File.Delete(path);
                Directory.Delete(Workspace,false);
            }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or System.Security.SecurityException){
                // No recursive removal, no touching unrecognised files.
            }
        }
    }
    internal static async Task<ISetup> Stage(bool elf,CancellationToken cancel){
        var pin=elf?Elf:Vendor;
        CheckRoot();
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(TimeSpan.FromSeconds(60));
        await Gate.WaitAsync(limit.Token);
        try{
            var bytes=await Verify(await PackageBytes(pin,limit.Token),pin,limit.Token);
            limit.Token.ThrowIfCancellationRequested();
            CheckRoot();
            var setup=new Setup(pin);
            try{setup.Write(bytes);return setup;}
            catch{setup.Dispose();throw;}
        }finally{Gate.Release();}
    }

    internal static void InstallSelfTest(){
        if(!OperatingSystem.IsWindows())return;
        var info=StartInfo(Vendor);
        if(info.UseShellExecute||!info.CreateNoWindow||info.FileName!=Path.Combine(Workspace,Member)||
           info.WorkingDirectory!=Workspace||info.Environment["TEMP"]!=Workspace||info.Environment["TMP"]!=Workspace||
           !info.ArgumentList.SequenceEqual(new[]{"/SILENT","/NORESTART","/RESTARTEXITCODE=3010","/SP-",
            "/NOCLOSEAPPLICATIONS","/NORESTARTAPPLICATIONS","/MERGETASKS=!desktopicon"}))
            throw new InvalidOperationException("Unsafe UCAL launch options");
        static bool Trust(string sddl){
            var acl=new DirectorySecurity();acl.SetSecurityDescriptorSddlForm(sddl);return SafeAcl(acl);
        }
        if(!Trust("O:SYD:P(A;;FA;;;SY)(A;;FR;;;BU)")||Trust("O:BUD:P(A;;FA;;;SY)")||
           Trust("O:SYD:P(A;;FW;;;BU)")||Trust("O:BAD:P(A;;DC;;;WD)")||Trust("O:SYD:P(A;;GA;;;AU)"))
            throw new InvalidOperationException("Unsafe UCAL ACL");
        var path=Path.Combine(Path.GetTempPath(),Path.GetRandomFileName());
        using var file=new FileStream(path,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None);
        try{
            var data="inert fixture"u8.ToArray();
            file.Write(data);
            var pin=Vendor with{SetupBytes=data.Length,SetupSha=Convert.ToHexString(SHA256.HashData(data))};
            ConfirmSetup(file,pin);
            file.Position=0;file.WriteByte(0);
            try{ConfirmSetup(file,pin);throw new Exception("Changed UCAL setup accepted");}
            catch(InvalidDataException){}
        }finally{file.Dispose();File.Delete(path);}
    }
}
