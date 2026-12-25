using System.Diagnostics;
using System.Security.Cryptography;
using Microsoft.Win32;
using F5.Shared;

namespace F5.Network;

// Verified Cloudflare client only. Explicit combined commands can select global UDP;
// guest execution requires the approved client and a live station permission.
// No registration changes, automatic terms acceptance or arbitrary arguments.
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
        if(arg is not ("settings" or "status" or "connect" or "disconnect" or "mode-warp"))throw new InvalidOperationException("Unknown WARP operation");
        var si=new ProcessStartInfo(Exe){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,WorkingDirectory=Path.GetDirectoryName(Exe)!};
        if(arg=="mode-warp"){si.ArgumentList.Add("mode");si.ArgumentList.Add("warp");}
        else si.ArgumentList.Add(arg);
        using var p=Process.Start(si)??throw new IOException("Не удалось запустить WARP CLI.");
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromSeconds(12));
        try{
            var output=p.StandardOutput.ReadToEndAsync(timeout.Token);var errors=p.StandardError.ReadToEndAsync(timeout.Token);
            await p.WaitForExitAsync(timeout.Token);var text=await output;_ = await errors;
            if(text.Length>65536)throw new DiagnosticFailure("WARP · ответ клиента слишком длинный. Результат не подтверждён.");
            if(p.ExitCode!=0)throw new DiagnosticFailure(arg switch{
                "settings"=>"WARP · клиент не предоставил настройки. Проверьте регистрацию и доступ к клиенту.",
                "status"=>"WARP · клиент не предоставил состояние подключения.",
                "mode-warp"=>"WARP · клиент не подтвердил выбор глобального режима UDP. Проверьте локальную политику клиента. Команда подключения не отправлена.",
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
    internal static async Task<string> ConnectPrepared(CancellationToken ct,string? verifiedCli=null,bool globalUdp=false,Action? beforeMutation=null){
        Verify(verifiedCli);
        using var locked=File.OpenRead(Exe);
        Verify(verifiedCli);
        Task<string> CheckedCall(string operation){
            ct.ThrowIfCancellationRequested();
            if(operation is "mode-warp" or "connect"){beforeMutation?.Invoke();Verify(verifiedCli);}
            return Call(operation,ct);
        }
        return await ConnectCore(CheckedCall,()=>Task.Delay(TimeSpan.FromSeconds(2),ct),globalUdp);
    }
    // Injectable transport is used by self-tests; production sends only fixed CLI commands above.
    static async Task<string> ConnectCore(Func<string,Task<string>> call,Func<Task> delay,bool globalUdp){
        var settings=await call("settings");
        if(!globalUdp)RequireTunnel(settings,false);
        else if(WarpConnectionPolicy.KnownMode(settings,out var reason)==null)throw Unconfirmed(reason!,false);
        var state=RequireState(await call("status"),false);
        if(globalUdp&&!WarpConnectionPolicy.UdpMode(settings)){
            // The explicit combined command requests global UDP.
            // Do not accept terms, register, disconnect, alter split tunnels or guess any other mode.
            _=await call("mode-warp");
            for(var i=0;i<4;i++){
                settings=await call("settings");
                if(WarpConnectionPolicy.UdpMode(settings))break;
                if(i<3)await delay();
            }
            if(!WarpConnectionPolicy.UdpMode(settings))throw new DiagnosticFailure("WARP · запрос выбора глобального UDP отправлен, но режим не подтверждён. Команда подключения не отправлена.");
            // A mode change may reconnect an already active client by itself.
            state=RequireState(await call("status"),true);
        }
        if(state=="connected"){
            if(globalUdp&&!WarpConnectionPolicy.UdpMode(await call("settings")))throw new DiagnosticFailure("WARP · подключён, но глобальный режим UDP не подтверждён.");
            return globalUdp?"WARP уже подключён в глобальном режиме UDP. Вход в Apex не проверен.":"WARP уже подключён в туннельном режиме. Вход в Apex не проверен.";
        }
        if(state=="disconnected")_ = await call("connect");
        else if(state!="connecting")throw new InvalidOperationException("Состояние WARP не позволяет безопасно начать подключение. Повторите после проверки администратором.");
        for(var i=0;i<6;i++){
            await delay();
            if(RequireState(await call("status"),true)=="connected"){
                settings=await call("settings");
                if(globalUdp){
                    if(!WarpConnectionPolicy.UdpMode(settings))throw new DiagnosticFailure("WARP · подключён, но глобальный режим UDP не подтверждён.");
                    return "WARP подключён в глобальном режиме UDP. Доступность игры не подтверждена автоматически.";
                }
                RequireTunnel(settings,true);
                return "WARP сообщает о подключении в туннельном режиме. Проверьте лобби и матч Apex. Доступность игры не подтверждена автоматически.";
            }
        }
        throw new DiagnosticFailure("WARP принял запрос, но подключение не подтверждено. Проверьте состояние клиента на ПК. Автоматический повтор и отключение не выполняются.");
    }
    internal static async Task ConnectionSelfTest(){
        var calls=new List<string>();
        const string udp="(user set) Mode: Warp",doh="(default) Mode: WarpWithDnsOverHttps",proxy="Mode: WarpProxy on port 40000";
        Task<string> Result(string command,string value){calls.Add(command);return Task.FromResult(value);}
        Task Delay()=>Task.CompletedTask;
        string mode=proxy;bool connected=false;
        Task<string> Changed(string op)=>op switch{
            "settings"=>Result(op,mode),"status"=>Result(op,connected?"Connected":"Disconnected"),
            "mode-warp"=>Result(op,mode=udp),"connect"=>Result(op,(connected=true).ToString()),_=>throw new Exception("Unexpected WARP command")};
        var outcome=await ConnectCore(Changed,Delay,true);
        if(!calls.SequenceEqual(["settings","status","mode-warp","settings","status","connect","status","settings"])||!outcome.Contains("UDP"))throw new Exception("UDP must be selected and verified before connect");
        calls.Clear();await ConnectCore(Changed,Delay,true);
        if(!calls.SequenceEqual(["settings","status","settings"]))throw new Exception("UDP mode should not be changed again");
        calls.Clear();mode=doh;connected=true;bool reconnecting=false;
        Task<string> Reconnecting(string op){
            if(op=="mode-warp"){reconnecting=true;mode=udp;return Result(op,"Accepted");}
            if(op=="settings")return Result(op,mode);
            if(op=="status"){
                var status=reconnecting?"Connecting":"Connected";reconnecting=false;return Result(op,status);
            }
            throw new Exception("Unexpected duplicate connect after mode change");
        }
        await ConnectCore(Reconnecting,Delay,true);
        if(calls.Count(x=>x=="mode-warp")!=1||calls.Contains("connect"))throw new Exception("Mode change auto-reconnect not respected");
        calls.Clear();mode=doh;connected=false;
        Task<string> Unchanged(string op)=>op switch{"settings"=>Result(op,mode),"status"=>Result(op,"Disconnected"),"mode-warp"=>Result(op,"Accepted"),_=>throw new Exception("Unexpected connection without UDP")};
        try{await ConnectCore(Unchanged,Delay,true);throw new Exception("Unconfirmed mode accepted");}catch(DiagnosticFailure){}
        if(calls.Count(x=>x=="mode-warp")!=1||calls.Contains("connect"))throw new Exception("Unconfirmed mode mutation retried");
        calls.Clear();mode=doh;connected=false;await ConnectCore(Changed,Delay,false);
        if(calls.Contains("mode-warp")||!calls.Contains("connect"))throw new Exception("Guest mode changed");
        calls.Clear();mode=proxy;connected=false;
        try{await ConnectCore(Changed,Delay,false);throw new Exception("Guest proxy accepted");}catch(DiagnosticFailure){}
        if(calls.Count!=1)throw new Exception("Guest proxy mode changed");
        calls.Clear();mode="Mode: Warp\nMode: PRIVATE";
        try{await ConnectCore(Changed,Delay,true);throw new Exception("Ambiguous mode accepted");}catch(DiagnosticFailure){}
        if(calls.Count!=1)throw new Exception("Ambiguous mode mutated");
        Console.WriteLine("PASS: global UDP mode change, confirmation, no duplicate connect, guest isolation");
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
