using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Runtime.Versioning;
using F5.Shared;

/// <summary>Локальная SSH-пара сервера, создаваемая мастером без внешних скриптов.</summary>
/// <remarks>Собственная пара F5; неисправная пара сохраняется, новая создаётся в отдельном защищённом каталоге.</remarks>
internal static class DeploymentTrust
{
    static readonly SemaphoreSlim Gate=new(1,1);
    static readonly Lazy<string> FirstRoot=new(SelectRoot);
    static string? recoveredRoot;
    static string LegacyRoot=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"F5-DeviceOps-SshTrust");
    static string Root=>LinuxServerPackage.Bundled?LinuxServer.SshRoot:Volatile.Read(ref recoveredRoot)??FirstRoot.Value;
    internal static string? IdentityPath=>Path.Combine(Root,"id_ed25519");
    internal static string? KnownHostsPath=>Environment.GetEnvironmentVariable(F5.Shared.DeviceOpsDefaults.Variables.SshKnownHostsFile) is {Length:>0} p?p:Path.Combine(Root,"known_hosts");

    // Reuse only F5-owned protected pairs. Never use a user's .ssh, repair foreign ACLs,
    // overwrite a private key, or delete an old identity when recovery is needed.
    static string SelectRoot(){
        var parent=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var scope=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(ServerDataSafety.DataDirectory().ToUpperInvariant())))[..12].ToLowerInvariant();
        var prefix=Path.Combine(parent,"F5-DeviceOps-SshTrust-"+scope);
        if(!OperatingSystem.IsWindows())return prefix;
        bool Valid(string dir){
            try{
                foreach(var name in new[]{"id_ed25519","id_ed25519.pub","known_hosts"})CheckProtectedFile(Path.Combine(dir,name),dir);
                return new FileInfo(Path.Combine(dir,"id_ed25519")).Length is >0 and <=65536
                    && new FileInfo(Path.Combine(dir,"id_ed25519.pub")).Length is >0 and <=1024
                    && new FileInfo(Path.Combine(dir,"known_hosts")).Length<=1024*1024
                    && SshManagement.Validate(new("admin",File.ReadAllText(Path.Combine(dir,"id_ed25519.pub")).Trim()))!=null;
            }catch{return false;}
        }
        // Preserve the original managed pair on upgrade when it is actually valid.
        if(Valid(LegacyRoot))return LegacyRoot;
        string? free=null;
        for(int i=0;i<32;i++){
            var path=i==0?prefix:prefix+"-"+i;
            if(Valid(path))return path;
            if(free==null&&!Directory.Exists(path)&&!File.Exists(path))free=path;
        }
        return free??prefix+"-"+Guid.NewGuid().ToString("N");
    }

    [SupportedOSPlatform("windows")]
    static void CheckAncestors(string path)
    {
        for(string? p=Path.GetFullPath(path);p!=null;p=Path.GetDirectoryName(p))
            if((File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0)throw new IOException("Trust path contains a link");
    }

    [SupportedOSPlatform("windows")]
    static void CheckProtectedDirectory(string path)
    {
        CheckAncestors(path);
        using var identity=WindowsIdentity.GetCurrent();
        var owner=identity.User??throw new InvalidOperationException("No Windows identity");
        var system=new SecurityIdentifier(WellKnownSidType.LocalSystemSid,null);
        var acl=new DirectoryInfo(path).GetAccessControl();
        if(!acl.AreAccessRulesProtected||!owner.Equals(acl.GetOwner(typeof(SecurityIdentifier))))
            throw new UnauthorizedAccessException("Unexpected trust directory ownership");
        foreach(FileSystemAccessRule rule in acl.GetAccessRules(true,true,typeof(SecurityIdentifier)))
            if(rule.AccessControlType==AccessControlType.Allow&&!owner.Equals(rule.IdentityReference)&&!system.Equals(rule.IdentityReference))
                throw new UnauthorizedAccessException("Unexpected trust directory permissions");
    }

    [SupportedOSPlatform("windows")]
    internal static void CheckManagedFile(string path)
    {
        if(!string.Equals(Path.GetDirectoryName(path),Root,StringComparison.OrdinalIgnoreCase))return;
        CheckProtectedFile(path,Root);
    }

    [SupportedOSPlatform("windows")]
    static void CheckProtectedFile(string path,string directory)
    {
        CheckProtectedDirectory(directory);
        CheckAncestors(path);
        using var identity=WindowsIdentity.GetCurrent();
        var owner=identity.User??throw new InvalidOperationException("No Windows identity");
        var system=new SecurityIdentifier(WellKnownSidType.LocalSystemSid,null);
        var acl=new FileInfo(path).GetAccessControl();
        if(!owner.Equals(acl.GetOwner(typeof(SecurityIdentifier))))throw new UnauthorizedAccessException("Unexpected trust file owner");
        foreach(FileSystemAccessRule rule in acl.GetAccessRules(true,true,typeof(SecurityIdentifier)))
            if(rule.AccessControlType==AccessControlType.Allow&&!owner.Equals(rule.IdentityReference)&&!system.Equals(rule.IdentityReference))
                throw new UnauthorizedAccessException("Unexpected trust file permissions");
    }

    [SupportedOSPlatform("windows")]
    static void CreateProtected(string path)
    {
        using var identity=WindowsIdentity.GetCurrent();
        var owner=identity.User??throw new InvalidOperationException("No Windows identity");
        var acl=new DirectorySecurity();
        acl.SetOwner(owner);acl.SetAccessRuleProtection(true,false);
        foreach(var sid in new[]{owner,new SecurityIdentifier(WellKnownSidType.LocalSystemSid,null)})
            acl.AddAccessRule(new FileSystemAccessRule(sid,FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow));
        FileSystemAclExtensions.Create(new DirectoryInfo(path),acl);
        CheckProtectedDirectory(path);
    }

    // Newly generated files can inherit the elevated token's default owner (Administrators).
    // Only files created inside this operation's protected staging directory are normalized.
    [SupportedOSPlatform("windows")]
    static void ProtectNewFile(string path,string directory)
    {
        CheckProtectedDirectory(directory);
        CheckAncestors(path);
        if(!string.Equals(Path.GetDirectoryName(Path.GetFullPath(path)),Path.GetFullPath(directory),StringComparison.OrdinalIgnoreCase))
            throw new IOException("Unexpected staging file path");
        using var identity=WindowsIdentity.GetCurrent();
        var owner=identity.User??throw new InvalidOperationException("No Windows identity");
        var acl=new FileSecurity();
        acl.SetOwner(owner);acl.SetAccessRuleProtection(true,false);
        foreach(var sid in new[]{owner,new SecurityIdentifier(WellKnownSidType.LocalSystemSid,null)})
            acl.AddAccessRule(new FileSystemAccessRule(sid,FileSystemRights.FullControl,AccessControlType.Allow));
        new FileInfo(path).SetAccessControl(acl);
        CheckProtectedFile(path,directory);
    }

    /// <summary>Состояние локальных предпосылок SSH без путей, секретов и сетевых проб.</summary>
    internal static object Status()
    {
        var client=OpenSshClientSetup.State();
        string identity="missing",hostTrust="missing",reason="ready";
        if(OperatingSystem.IsWindows())
        {
            if(Directory.Exists(Root))
                identity=SshDeployment.SuggestedPublicKey()!=null?"available":"review";
            if(identity=="review")reason="managed-key-unavailable";
            else if(identity=="missing"&&client!="ready")reason="openssh-client-missing";
            try
            {
                var path=KnownHostsPath!;
                if(File.Exists(path))
                {
                    CheckManagedFile(Path.GetFullPath(path));
                    var size=new FileInfo(path).Length;
                    hostTrust=size==0?"empty":size<=1024*1024?"configured":"review";
                }
            }
            catch{hostTrust="review";}
        }
        if(LinuxServerPackage.Bundled){
            identity=SshDeployment.SuggestedPublicKey()!=null?"available":Directory.Exists(Root)?"review":"missing";
            hostTrust=identity=="available"?"empty":"missing";
            reason=client!="ready"?"openssh-client-missing":identity=="review"?"managed-key-unavailable":"ready";
        }else if(!OperatingSystem.IsWindows())reason="windows-required";
        return new{client,identity,hostTrust,reason};
    }

    static IResult Conflict(string code,string message)=>Results.Conflict(new{error=message,code});

    /// <summary>Создаёт одну SSH-пару в защищённом каталоге либо возвращает существующий публичный ключ.</summary>
    internal static async Task<IResult> Prepare(bool confirmed,CancellationToken ct)
    {
        if(!confirmed)return Results.BadRequest(new{error="Подтвердите подготовку ключа SSH."});
        if(LinuxServerPackage.Bundled){
            await Gate.WaitAsync(ct);
            try{return await LinuxServer.PrepareSsh(ct);}
            catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
            catch{return Conflict("key-generation-failed","Проверьте OpenSSH Client и права на каталог F5. Существующие ключи сохранены.");}
            finally{Gate.Release();}
        }
        if(!OperatingSystem.IsWindows())return Conflict("windows-required","Подготовка ключа требует F5 Server на Windows.");
        await Gate.WaitAsync(ct);
        string? stage=null;
        try
        {
            if(Directory.Exists(Root)||File.Exists(Root)){
                var existing=SshDeployment.SuggestedPublicKey();
                if(existing!=null)return Results.Ok(new{publicKey=existing,created=false});
                var replacement=SelectRoot();
                Volatile.Write(ref recoveredRoot,replacement);
                if(Directory.Exists(Root)||File.Exists(Root)){
                    existing=SshDeployment.SuggestedPublicKey();
                    if(existing!=null)return Results.Ok(new{publicKey=existing,created=false});
                    return Conflict("managed-key-unavailable","Не удалось выбрать защищённый каталог F5. Повторная подготовка выполняется автоматически.");
                }
            }
            var parent=Path.GetDirectoryName(Root)!;
            if(!Directory.Exists(parent))return Conflict("profile-unavailable","Профиль Windows учётной записи F5 Server недоступен. Проверьте запуск сервера под настроенной учётной записью.");
            CheckAncestors(parent);
            var data=ServerDataSafety.DataDirectory().TrimEnd(Path.DirectorySeparatorChar);
            if(Root.Equals(data,StringComparison.OrdinalIgnoreCase)||Root.StartsWith(data+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
                return Conflict("trust-inside-data","Каталог доверия не должен находиться в каталоге данных F5. Проверьте конфигурацию сервера.");
            var exe=Path.Combine(Environment.SystemDirectory,"OpenSSH","ssh-keygen.exe");
            if(!File.Exists(exe))return Conflict("openssh-client-missing","На компьютере F5 Server запустите «Пуск → F5 DeviceOps Server → Подготовить OpenSSH Client», подтвердите UAC, затем обновите состояние.");
            CheckAncestors(exe);
            stage=Root+".new-"+Guid.NewGuid().ToString("N");
            CreateProtected(stage);
            var key=Path.Combine(stage,"id_ed25519");
            var start=new ProcessStartInfo(exe){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
            foreach(var arg in new[]{"-q","-t","ed25519","-N","","-C","F5-DeviceOps","-f",key})start.ArgumentList.Add(arg);
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromSeconds(20));
            using var process=Process.Start(start)??throw new IOException("Key generation unavailable");
            process.StandardInput.Close();
            try
            {
                var output=process.StandardOutput.ReadToEndAsync(timeout.Token);
                var errors=process.StandardError.ReadToEndAsync(timeout.Token);
                await process.WaitForExitAsync(timeout.Token);_ = await output;_ = await errors;
                if(process.ExitCode!=0)throw new IOException("Key generation failed");
            }
            catch{try{if(!process.HasExited)process.Kill(true);}catch{}throw;}
            if(!File.Exists(key)||new FileInfo(key).Length is <=0 or >65536||!File.Exists(key+".pub")||new FileInfo(key+".pub").Length is <=0 or >1024)
                throw new IOException("Key pair incomplete");
            var pub=SshManagement.Validate(new("admin",File.ReadAllText(key+".pub").Trim())).PublicKey;
            // Preserve already verified host pins only from a protected, F5-owned trust file.
            var known="";
            try{var legacy=Path.Combine(LegacyRoot,"known_hosts");CheckProtectedFile(legacy,LegacyRoot);if(new FileInfo(legacy).Length<=1024*1024)known=File.ReadAllText(legacy);}catch{}
            File.WriteAllText(Path.Combine(stage,"known_hosts"),known);
            ProtectNewFile(key,stage);ProtectNewFile(key+".pub",stage);ProtectNewFile(Path.Combine(stage,"known_hosts"),stage);
            Directory.Move(stage,Root);stage=null;
            CheckProtectedDirectory(Root);CheckManagedFile(IdentityPath!);CheckManagedFile(IdentityPath!+".pub");
            return Results.Ok(new{publicKey=pub,created=true});
        }
        catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
        catch(Exception e)
        {
            Console.Error.WriteLine("SSH identity preparation failed: "+e.GetType().Name);
            return e is UnauthorizedAccessException?Conflict("trust-permissions","Недостаточно прав или владелец SSH-каталога не соответствует учётной записи F5 Server. Не удаляйте ключи и не открывайте доступ всем пользователям."):Conflict("key-generation-failed","Подготовка ключа не подтверждена. Проверьте OpenSSH Client, профиль и журнал F5 Server. Существующие ключи не заменены.");
        }
        finally
        {
            if(stage!=null){try{if(Directory.Exists(stage))Directory.Delete(stage,true);}catch{}}
            Gate.Release();
        }
    }
}
