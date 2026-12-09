using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Runtime.Versioning;
using F5.Shared;

/// <summary>Локальная SSH-пара сервера, создаваемая мастером без внешних скриптов.</summary>
/// <remarks>Не ротирует ключи, не создаёт пользователей и не доверяет удалённым хостам автоматически.</remarks>
internal static class DeploymentTrust
{
    static readonly SemaphoreSlim Gate=new(1,1);
    static string Root => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"F5-DeviceOps-SshTrust");
    internal static string? IdentityPath => Environment.GetEnvironmentVariable("F5_SSH_IDENTITY_FILE") is {Length:>0} p?p:Path.Combine(Root,"id_ed25519");
    internal static string? KnownHostsPath => Environment.GetEnvironmentVariable("F5_SSH_KNOWN_HOSTS_FILE") is {Length:>0} p?p:Path.Combine(Root,"known_hosts");
    static bool ExplicitIdentity => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("F5_SSH_IDENTITY_FILE"));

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
        CheckProtectedDirectory(Root);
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

    /// <summary>Состояние локальных предпосылок SSH без путей, секретов и сетевых проб.</summary>
    internal static object Status()
    {
        var client=OpenSshClientSetup.State();
        string identity="missing",hostTrust="missing";
        if(OperatingSystem.IsWindows())
        {
            if(ExplicitIdentity||Directory.Exists(Root))
                identity=SshDeployment.SuggestedPublicKey()!=null?"available":"review";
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
        return new{client,identity,hostTrust};
    }

    /// <summary>Создаёт одну SSH-пару в защищённом каталоге либо возвращает существующий публичный ключ.</summary>
    internal static async Task<IResult> Prepare(bool confirmed,CancellationToken ct)
    {
        if(!confirmed)return Results.BadRequest(new{error="Подтвердите подготовку ключа SSH."});
        if(!OperatingSystem.IsWindows())return Results.Conflict(new{error="Подготовка ключа требует F5 Server на Windows."});
        await Gate.WaitAsync(ct);
        string? stage=null;
        try
        {
            if(ExplicitIdentity||Directory.Exists(Root))
            {
                var existing=SshDeployment.SuggestedPublicKey();
                return existing==null?Results.Conflict(new{error="Существующий SSH-ключ не подтверждён. Автоматическая замена запрещена."}):Results.Ok(new{publicKey=existing,created=false});
            }
            var parent=Path.GetDirectoryName(Root)!;
            CheckAncestors(parent);
            var data=ServerDataSafety.DataDirectory().TrimEnd(Path.DirectorySeparatorChar);
            if(Root.Equals(data,StringComparison.OrdinalIgnoreCase)||Root.StartsWith(data+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
                return Results.Conflict(new{error="Каталог доверия не должен находиться в каталоге данных F5."});
            var exe=Path.Combine(Environment.SystemDirectory,"OpenSSH","ssh-keygen.exe");
            if(!File.Exists(exe))return Results.Conflict(new{error="На сервере нужен штатный компонент Windows OpenSSH Client."});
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
            File.WriteAllText(Path.Combine(stage,"known_hosts"),"");
            Directory.Move(stage,Root);stage=null;
            CheckProtectedDirectory(Root);CheckManagedFile(IdentityPath!);CheckManagedFile(IdentityPath!+".pub");
            return Results.Ok(new{publicKey=pub,created=true});
        }
        catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
        catch(Exception e)
        {
            Console.Error.WriteLine("SSH identity preparation failed: "+e.GetType().Name);
            return Results.Conflict(new{error="Подготовка ключа не подтверждена. Проверьте OpenSSH Client и права текущей учётной записи сервера."});
        }
        finally
        {
            if(stage!=null){try{if(Directory.Exists(stage))Directory.Delete(stage,true);}catch{}}
            Gate.Release();
        }
    }
}
