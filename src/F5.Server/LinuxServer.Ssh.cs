using F5.Shared;
using System.Diagnostics;

internal static partial class LinuxServer {
    const string Keygen="/usr/bin/ssh-keygen";
    internal static string SshRoot=>Path.Combine(Identity(ServerDataSafety.DataDirectory()),"ssh");
    internal static bool OpenSshAvailable=>File.Exists(Keygen)&&File.Exists("/usr/bin/ssh");

    internal static void VerifySshFiles(){
        var folder=SshRoot;
        if(!Directory.Exists(folder))throw new DirectoryNotFoundException();
        EnsurePrivate(folder);
        foreach(var name in new[]{"id_ed25519","id_ed25519.pub","known_hosts"})
            VerifyPrivateFile(Path.Combine(folder,name));
    }

    // Only the system key generator and the F5 installation's private key
    // are used here. No shell, external command input or network access.
    static async Task<string> KeygenOutput(string[] args,CancellationToken ct){
        var start=new ProcessStartInfo(Keygen){
            UseShellExecute=false,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true
        };
        foreach(var arg in args)start.ArgumentList.Add(arg);
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(15));
        using var process=Process.Start(start)??throw new IOException("SSH key generation unavailable");
        process.StandardInput.Close();
        try{
            var output=process.StandardOutput.ReadToEndAsync(limit.Token);
            var errors=process.StandardError.ReadToEndAsync(limit.Token);
            await process.WaitForExitAsync(limit.Token);
            _=await errors;var text=await output;
            if(process.ExitCode!=0||text.Length>1024)throw new IOException("SSH key generation failed");
            return text;
        }catch{try{if(!process.HasExited)process.Kill();}catch{}throw;}
    }

    internal static async Task<string?> VerifySsh(CancellationToken ct){
        if(!OpenSshAvailable)return null;
        var expected=SshDeployment.SuggestedPublicKey();
        if(expected==null)return null;
        var derived=await KeygenOutput(["-y","-P","","-f",DeploymentTrust.IdentityPath!],ct);
        return expected==SshDeployment.SuggestedPublicKey()?SshDeployment.PublicKeyFingerprint(expected,derived):null;
    }

    internal static async Task<IResult> PrepareSsh(CancellationToken ct){
        if(!OperatingSystem.IsLinux()||!OpenSshAvailable)
            return Results.Conflict(new{code="openssh-client-missing",error="Установите OpenSSH Client с /usr/bin/ssh и /usr/bin/ssh-keygen на сервере."});
        var root=SshRoot;bool created=false;
        if(!Directory.Exists(root)){
            var stage=EnsurePrivate(root+".new-"+Guid.NewGuid().ToString("N"));
            try{
                var key=Path.Combine(stage,"id_ed25519");
                await KeygenOutput(["-q","-t","ed25519","-N","","-C","F5-DeviceOps","-f",key],ct);
                File.WriteAllText(Path.Combine(stage,"known_hosts"),"");
                foreach(var name in new[]{"id_ed25519","id_ed25519.pub","known_hosts"})
                    File.SetUnixFileMode(Path.Combine(stage,name),PrivateFile);
                var pub=SshManagement.Validate(new("admin",File.ReadAllText(key+".pub").Trim())).PublicKey;
                var derived=await KeygenOutput(["-y","-P","","-f",key],ct);
                if(SshDeployment.PublicKeyFingerprint(pub,derived)==null)throw new InvalidDataException("Invalid SSH key pair");
                Directory.Move(stage,root);created=true;
            }finally{if(Directory.Exists(stage))Directory.Delete(stage,true);}
        }
        var publicKey=SshDeployment.SuggestedPublicKey();
        if(publicKey==null||await VerifySsh(ct)==null)
            return Results.Conflict(new{code="managed-key-unavailable",error="Проверьте пару SSH и права 0600. Существующие ключи сохранены."});
        return Results.Ok(new{publicKey,created});
    }
}
