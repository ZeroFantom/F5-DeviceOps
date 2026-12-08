using System.Diagnostics;
using System.Text;
using System.Text.Json;
namespace F5.Shared;
public static class ManagedSsh {
    static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    public static async Task Run(string root,string mode,string? ip,SshProfile? profile,CancellationToken ct){
        if(!OperatingSystem.IsWindows()||mode is not ("install" or "refresh" or "disable")||(mode!="disable"&&!SshManagement.PrivateIp(ip)))throw new InvalidDataException("Invalid SSH operation");
        if(profile!=null)profile=SshManagement.Validate(profile);
        using var stream=typeof(ManagedSsh).Assembly.GetManifestResourceStream("F5.Shared.ManagedSsh.ps1")??throw new IOException("Missing SSH provisioning script");
        using var reader=new StreamReader(stream);var script=await reader.ReadToEndAsync(ct);
        var exe=Path.Combine(Environment.SystemDirectory,"WindowsPowerShell","v1.0","powershell.exe");
        var start=new ProcessStartInfo(exe){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
        foreach(var a in new[]{"-NoLogo","-NoProfile","-NonInteractive","-EncodedCommand",Convert.ToBase64String(Encoding.Unicode.GetBytes(script))})start.ArgumentList.Add(a);
        using var process=Process.Start(start)??throw new IOException("PowerShell unavailable");
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(mode=="install"?TimeSpan.FromMinutes(15):TimeSpan.FromSeconds(45));
        try{
            var output=process.StandardOutput.ReadToEndAsync(timeout.Token);var errors=process.StandardError.ReadToEndAsync(timeout.Token);
            await process.StandardInput.WriteAsync(JsonSerializer.Serialize(new{mode,ip,profile,root,machine=Environment.MachineName}).AsMemory(),timeout.Token);process.StandardInput.Close();
            await process.WaitForExitAsync(timeout.Token);_ = await output;var err=await errors;
            if(process.ExitCode!=0)throw new IOException("OpenSSH configuration not confirmed: "+(err.Length>1000?err[..1000]:err));
        }catch{try{if(!process.HasExited)process.Kill(true);}catch{}throw;}
    }
}
