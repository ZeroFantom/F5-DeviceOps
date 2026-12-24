using System.Diagnostics;
using System.Text.Json;
namespace F5.Shared;
/// <summary>Ошибка подготовки OpenSSH с кодом этапа, пригодным для журнала станции.</summary>
public sealed class SshSetupException(int stage):IOException(InstallationStatus.SshIssueText(InstallationStatus.SshIssue(stage))){
    /// <summary>Код ошибки установки станции для учётной записи, конфликта или общего сбоя SSH.</summary>
    public int Code {get;}=stage is InstallationStatus.SshAccount or InstallationStatus.SshConflict?stage:InstallationStatus.SshSetup;
    /// <summary>Идентификатор причины для журнала и подсказки оператору.</summary>
    public string Issue {get;}=InstallationStatus.SshIssue(stage);
}
/// <summary>Варианты состояния службы после проверки управляемой установки.</summary>
public enum SshResult
{
    /// <summary>Служба OpenSSH находится под управлением F5.</summary>
    Managed,
    /// <summary>Обнаружена работающая установка OpenSSH без маркера управления F5.</summary>
    External,
    /// <summary>После проверки служба OpenSSH не запущена.</summary>
    Stopped
}
/// <summary>Выполняет встроенный сценарий обслуживания OpenSSH с параметрами станции.</summary>
public static class ManagedSsh {
    // A parent pwsh may export incompatible Security and Management modules to Windows PowerShell.
    internal static void UseSystemModules(ProcessStartInfo start){
        var home=Path.GetDirectoryName(start.FileName)??throw new InvalidDataException("Windows PowerShell path");
        start.Environment["PSModulePath"]=Path.Combine(home,"Modules");
    }
    static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    /// <summary>Запускает выбранный режим проверки или обслуживания и преобразует код завершения в состояние службы.</summary>
    public static async Task<SshResult> Run(string root,string mode,string? ip,SshProfile? profile,CancellationToken ct,bool missingOnly=false){
        if(!OperatingSystem.IsWindows()||mode is not ("install" or "refresh" or "disable")||(mode!="disable"&&!SshManagement.PrivateIp(ip)))throw new InvalidDataException("Invalid SSH operation");
        if(mode=="install"&&profile==null)throw new InvalidDataException("Missing SSH policy");
        if(profile!=null)profile=SshManagement.Validate(profile);
        using var stream=typeof(ManagedSsh).Assembly.GetManifestResourceStream("F5.Shared.ManagedSsh.ps1")??throw new IOException("Missing SSH provisioning script");
        using var reader=new StreamReader(stream);var script=await reader.ReadToEndAsync(ct);
        var system=Environment.Is64BitOperatingSystem&&!Environment.Is64BitProcess
            ?Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"Sysnative")
            :Environment.SystemDirectory;
        var exe=Path.Combine(system,"WindowsPowerShell","v1.0","powershell.exe");
        var start=new ProcessStartInfo(exe){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
        UseSystemModules(start);
        // Only the fixed embedded resource is code. Keep the profile and all values
        // on stdin. UTF-16 Base64 would exceed CreateProcess's command-line limit.
        foreach(var a in new[]{"-NoLogo","-NoProfile","-NonInteractive","-Command",script})start.ArgumentList.Add(a);
        using var process=Process.Start(start)??throw new IOException("PowerShell unavailable");
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(mode=="install"?TimeSpan.FromMinutes(15):TimeSpan.FromSeconds(45));
        try{
            var output=process.StandardOutput.ReadToEndAsync(timeout.Token);var errors=process.StandardError.ReadToEndAsync(timeout.Token);
            await process.StandardInput.WriteAsync(JsonSerializer.Serialize(new{mode,ip,profile,root,machine=Environment.MachineName,missingOnly}).AsMemory(),timeout.Token);process.StandardInput.Close();
            await process.WaitForExitAsync(timeout.Token);_ = await output;_=await errors;
            if(mode=="install"&&process.ExitCode==41)return SshResult.External;
            if(mode=="install"&&process.ExitCode==42)return SshResult.Stopped;
            if(mode=="install"&&process.ExitCode!=0)
                throw new SshSetupException(process.ExitCode);
            if(process.ExitCode!=0)throw new IOException("OpenSSH: операция не подтверждена, код "+process.ExitCode);
            return SshResult.Managed;
        }catch{try{if(!process.HasExited)process.Kill(true);}catch{}throw;}
    }
}
