using System.Diagnostics;
using System.Security.Cryptography;
using Microsoft.Win32;
using F5.Shared;

namespace F5.Network;

// Existing locally approved Cloudflare client only; no mode/registration changes,
// automatic acceptance of terms, elevated user command or arbitrary arguments.
internal static class WarpFallback {
    internal static string Exe=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"Cloudflare","Cloudflare WARP","warp-cli.exe");
    const string Key=@"SOFTWARE\F5\DeviceOps\NetworkProfiles\Apex";
    static string Approval(){
        using var root=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64);
        using var key=root.OpenSubKey(Key);
        var sha=key?.GetValue("WarpFallbackSha256") as string;
        if(sha is not {Length:64}||!sha.All(Uri.IsHexDigit)||!File.Exists(Exe))throw new InvalidOperationException("Резервный WARP не утверждён на этом ПК.");
        for(string? p=Exe;p!=null;p=Path.GetDirectoryName(p))
            if((File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0)throw new IOException("Недопустимый путь WARP.");
        return sha;
    }
    // Heartbeats report the installed CLI only if its bytes match the approved build.
    // Always perform an uncached verification before invocation.
    static readonly object readinessGate=new();
    static (string Pin,long Size,DateTime Modified,long Checked,bool Valid)? lastCheck;
    internal static bool Ready(){
        try{
            var expected=Approval();
            var info=new FileInfo(Exe);
            lock(readinessGate){
                if(lastCheck is {} previous&&previous.Pin==expected&&previous.Size==info.Length&&
                   previous.Modified==info.LastWriteTimeUtc&&Environment.TickCount64-previous.Checked<30000)
                    return previous.Valid;
                using var file=File.OpenRead(Exe);
                var valid=ApexNetworkPolicy.Matches(expected,Convert.ToHexString(SHA256.HashData(file)));
                lastCheck=(expected,file.Length,info.LastWriteTimeUtc,Environment.TickCount64,valid);
                return valid;
            }
        }catch{return false;}
    }
    static void Verify(string? verifiedCli){
        var expected=verifiedCli??Approval();
        using var file=File.OpenRead(Exe);var actual=Convert.ToHexString(SHA256.HashData(file));
        if(!ApexNetworkPolicy.Matches(expected,actual))throw new InvalidOperationException("Версия WARP изменилась. Требуется повторное утверждение техником.");
    }
    static async Task<string> Call(string arg,CancellationToken ct){
        if(arg is not ("settings" or "status" or "connect" or "disconnect"))throw new InvalidOperationException("Unknown WARP operation");
        var si=new ProcessStartInfo(Exe){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,WorkingDirectory=Path.GetDirectoryName(Exe)!};
        si.ArgumentList.Add(arg);
        using var p=Process.Start(si)??throw new IOException("Не удалось запустить WARP CLI.");
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromSeconds(12));
        try{
            var output=p.StandardOutput.ReadToEndAsync(timeout.Token);var errors=p.StandardError.ReadToEndAsync(timeout.Token);
            await p.WaitForExitAsync(timeout.Token);var text=await output;_ = await errors;
            if(p.ExitCode!=0||text.Length>65536)throw new IOException("WARP не подтвердил команду. При первом запуске откройте Cloudflare WARP на ПК, завершите регистрацию и проверьте режим туннеля.");
            return text;
        }catch{try{if(!p.HasExited)p.Kill();}catch{}ct.ThrowIfCancellationRequested();throw;}
    }
    // The service holds an open read-only lease on the verified executable for the entire exchange.
    internal static Task<string> QueryOrDisconnect(bool disconnect,string? verifiedCli,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        Verify(verifiedCli);
        return Call(disconnect?"disconnect":"status",ct);
    }
    internal static async Task<string> Run(CancellationToken ct,Func<bool> zapretAllowed){
        _=await Task.Run(()=>ApexNetwork.Run(false,ct,zapretAllowed),ct);
        return await ConnectPrepared(ct);
    }
    internal static async Task<string> ConnectPrepared(CancellationToken ct,string? verifiedCli=null){
        Verify(verifiedCli);
        if(!WarpConnectionPolicy.TunnelMode(await Call("settings",ct)))throw new InvalidOperationException("WARP не находится в подтверждаемом туннельном режиме. Режим не изменён; обратитесь к администратору.");
        var state=WarpConnectionPolicy.State(await Call("status",ct));
        if(state=="connected")return "WARP уже подключён в туннельном режиме. Вход в Apex не проверен.";
        if(state!="disconnected")throw new InvalidOperationException("Состояние WARP не позволяет безопасно начать подключение. Повторите после проверки администратором.");
        ct.ThrowIfCancellationRequested();Verify(verifiedCli);_ = await Call("connect",ct);
        for(var i=0;i<6;i++){
            await Task.Delay(TimeSpan.FromSeconds(2),ct);
            if(WarpConnectionPolicy.State(await Call("status",ct))=="connected"){
                if(!WarpConnectionPolicy.TunnelMode(await Call("settings",ct)))throw new IOException("WARP подключился, но туннельный режим не подтверждён.");
                return "WARP сообщает о подключении в туннельном режиме. Проверьте лобби и матч Apex. Доступность игры не подтверждена автоматически.";
            }
        }
        throw new IOException("WARP принял запрос, но подключение не подтверждено. Проверьте состояние клиента; повторный запуск и отключение автоматически не выполняются.");
    }
}
