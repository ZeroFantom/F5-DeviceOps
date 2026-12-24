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
            if(text.Length>65536)throw new DiagnosticFailure("WARP · ответ клиента слишком длинный. Результат не подтверждён.");
            if(p.ExitCode!=0)throw new DiagnosticFailure(arg switch{
                "settings"=>"WARP · клиент не предоставил настройки. Проверьте регистрацию и доступ к клиенту.",
                "status"=>"WARP · клиент не предоставил состояние подключения.",
                _=>"WARP · клиент не подтвердил выполнение команды. Проверьте его состояние на ПК."
            });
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
    // The caller may show these diagnostics alongside the completed first stage.
    // Never copy CLI output, identifiers or local policy contents into the result.
    internal sealed class DiagnosticFailure(string message):InvalidOperationException(message);
    static DiagnosticFailure Unconfirmed(string reason,bool sent)=>new("WARP · "+reason+
        (sent?" Запрос уже отправлен. Подключение в режиме туннеля не подтверждено.":
              " Режим не изменён. Команда подключения не отправлена."));
    static void RequireTunnel(string settings,bool sent){
        if(!WarpConnectionPolicy.TunnelMode(settings,out var reason))throw Unconfirmed(reason!,sent);
    }
    static string RequireState(string status,bool sent){
        var state=WarpConnectionPolicy.State(status,out var reason);
        if(state==null)throw Unconfirmed(reason!,sent);
        if(!sent&&state=="connecting")throw Unconfirmed("Клиент уже устанавливает соединение.",false);
        return state;
    }
    internal static async Task<bool> ObserveTunnel(string? verifiedCli,CancellationToken ct){
        if(WarpConnectionPolicy.State(await QueryOrDisconnect(false,verifiedCli,ct))!="connected")return false;
        return WarpConnectionPolicy.TunnelMode(await Call("settings",ct));
    }
    internal static async Task<string> ConnectPrepared(CancellationToken ct,string? verifiedCli=null){
        Verify(verifiedCli);
        RequireTunnel(await Call("settings",ct),false);
        var state=RequireState(await Call("status",ct),false);
        if(state=="connected")return "WARP уже подключён в туннельном режиме. Вход в Apex не проверен.";
        if(state!="disconnected")throw new InvalidOperationException("Состояние WARP не позволяет безопасно начать подключение. Повторите после проверки администратором.");
        ct.ThrowIfCancellationRequested();Verify(verifiedCli);_ = await Call("connect",ct);
        for(var i=0;i<6;i++){
            await Task.Delay(TimeSpan.FromSeconds(2),ct);
            if(RequireState(await Call("status",ct),true)=="connected"){
                RequireTunnel(await Call("settings",ct),true);
                return "WARP сообщает о подключении в туннельном режиме. Проверьте лобби и матч Apex. Доступность игры не подтверждена автоматически.";
            }
        }
        throw new DiagnosticFailure("WARP принял запрос, но подключение не подтверждено. Проверьте состояние клиента на ПК. Автоматический повтор и отключение не выполняются.");
    }
    internal static void DiagnosticSelfTest(){
        if(!WarpConnectionPolicy.SelfTest())throw new InvalidOperationException("WARP field validation");
        static void Reject(Action action,string reason,bool sent=false){
            try{action();}
            catch(DiagnosticFailure e) when(e.Message.Contains(reason)&&!e.Message.Contains("PRIVATE")&&
                e.Message.Contains(sent?"Запрос уже отправлен":"Команда подключения не отправлена")){return;}
            throw new InvalidOperationException("Missing or unsafe WARP diagnostic");
        }
        Reject(()=>RequireTunnel("Mode: PRIVATE",false),"распознать");
        Reject(()=>RequireTunnel("Mode: DnsOverHttps",false),"DNS");
        Reject(()=>RequireTunnel("Mode: WarpProxy",false),"прокси");
        Reject(()=>RequireTunnel("Mode: TunnelOnly\nMode: PRIVATE",true),"несколько",true);
        Reject(()=>RequireState("Connecting",false),"устанавливает");
        Reject(()=>RequireState("Status: Disconnected\nStatus: PRIVATE",false),"несколько");
        Reject(()=>RequireState("Status: PRIVATE",true),"распознать",true);
    }
}
