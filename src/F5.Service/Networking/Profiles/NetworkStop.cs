using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using System.Security.Cryptography;
using System.ServiceProcess;
using F5.Shared;

namespace F5.Network;

// Stop jobs never run package preparation, change service startup settings or approve a new client.
internal static class NetworkStop {
    sealed class Refusal(string message):InvalidOperationException(message);

    internal static Task<string> Run(string kind,Action<string> progress)=>
        Execute(kind,progress,StopWarp,StopZapret);

    static async Task<string> Execute(string kind,Action<string> progress,Func<Task<string>> warp,Func<string> zapret){
        if(kind is not (CommandId.NetworkStopZapret or CommandId.NetworkStopWarp or CommandId.NetworkStopBoth))
            throw new InvalidOperationException("Неизвестная команда отключения.");
        var results=new List<string>();
        bool failed=false;
        async Task Attempt(string product,Func<Task<string>> run){
            progress(product+" · проверка и отключение");
            try{results.Add(product+" · "+await run());}
            catch(Exception e){
                failed=true;
                var reason=e switch {
                    Refusal=>e.Message,
                    OperationCanceledException or System.TimeoutException or System.ServiceProcess.TimeoutException=>
                        "время ожидания истекло. Отключение не подтверждено.",
                    UnauthorizedAccessException=>"нет доступа для проверки или отключения.",
                    _=>"отключение не подтверждено. Проверьте состояние на ПК."
                };
                results.Add(product+" · "+reason);
            }
        }
        // Disconnect the tunnel first, but still try Zapret if WARP is unavailable.
        if(kind!=CommandId.NetworkStopZapret)await Attempt("WARP",warp);
        if(kind!=CommandId.NetworkStopWarp)await Attempt("Zapret",()=>Task.FromResult(zapret()));
        var summary=string.Join(" ",results);
        if(failed)throw new InvalidOperationException(summary);
        return summary;
    }

    static void CheckService(bool approved,bool canStop,int dependents){
        if(!approved)throw new Refusal("служба не утверждена или изменилась. Остановка отменена.");
        if(!canStop||dependents!=0)throw new Refusal("службу нельзя безопасно остановить. Проверьте её состояние и зависимости.");
    }
    static bool StopService(){
        if(!NetworkSetup.HasZapretService)return false;
        using var service=new ServiceController("zapret");
        if(!string.Equals(service.ServiceName,"zapret",StringComparison.OrdinalIgnoreCase))
            throw new Refusal("не удалось подтвердить имя службы.");
        var status=service.Status;
        if(status==ServiceControllerStatus.Stopped)return false;
        if(status!=ServiceControllerStatus.StopPending){
            if(status is not (ServiceControllerStatus.Running or ServiceControllerStatus.Paused))
                throw new Refusal("служба меняет состояние. Повторите позже.");
            var dependencies=service.DependentServices;
            try{CheckService(ApexNetwork.Ready(),service.CanStop,dependencies.Length);}
            finally{foreach(var d in dependencies)d.Dispose();}
            service.Stop(stopDependentServices:false); // no cascade, even if a dependency was just added
        }
        service.WaitForStatus(ServiceControllerStatus.Stopped,TimeSpan.FromSeconds(15));
        service.Refresh();
        if(service.Status!=ServiceControllerStatus.Stopped)throw new Refusal("остановка службы не подтверждена.");
        return true;
    }
    static string StopZapret(){
        var managed=MediaNetwork.StopManaged();
        bool service;
        try{service=StopService();}
        catch(Refusal e)when(managed){throw new Refusal("профиль F5 остановлен, но "+e.Message);}
        var message=(managed,service) switch {
            (true,true)=>"профиль F5 и служба остановлены.",
            (true,false)=>"профиль F5 остановлен.",
            (false,true)=>"служба остановлена.",
            _=>"активных профилей F5 или службы нет."
        };
        if(MediaNetwork.OtherProfileActive())throw new Refusal(message+" Обнаружен сторонний процесс. F5 его не останавливал.");
        return message;
    }

    static async Task<string> StopWarp(){
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var ct=timeout.Token;
        if(!File.Exists(WarpFallback.Exe))throw new Refusal("warp-cli.exe не найден. Состояние подключения неизвестно.");
        LauncherWorkflow.RequireOrdinaryFile(WarpFallback.Exe);
        using var file=File.OpenRead(WarpFallback.Exe);
        if(file.Length is <=0 or >CentralAssets.MaxPackage)throw new Refusal("недопустимый размер warp-cli.exe.");
        string? vendorHash=null;
        if(!NetworkSetup.LocalWarpPolicy){
            vendorHash=Convert.ToHexString(await SHA256.HashDataAsync(file,ct));
            if(!ApexNetworkPolicy.Matches(CloudflareInstaller.Package.RuntimeSha256,vendorHash)&&
               !await CloudflareInstaller.IsCompatibleCli(vendorHash,ct))
                throw new Refusal("версия или подпись Cloudflare не подтверждена.");
        }
        async Task<string> Call(bool disconnect){
            LauncherWorkflow.RequireOrdinaryFile(WarpFallback.Exe);
            if(vendorHash!=null&&NetworkSetup.LocalWarpPolicy)
                throw new Refusal("локальная политика изменилась. Проверьте клиент.");
            try{return await WarpFallback.QueryOrDisconnect(disconnect,vendorHash,ct);}
            catch(InvalidOperationException){throw new Refusal("клиент не утверждён или изменился. Проверьте установленную версию.");}
            catch(IOException){throw new Refusal("клиент не ответил или отклонил команду. Проверьте службу Cloudflare.");}
        }
        return await Disconnect(Call,()=>Task.Delay(TimeSpan.FromSeconds(1),ct));
    }
    static async Task<string> Disconnect(Func<bool,Task<string>> call,Func<Task> wait){
        var initial=WarpConnectionPolicy.State(await call(false));
        if(initial=="disconnected")return "уже отключён.";
        if(initial is not ("connected" or "connecting"))throw new Refusal("состояние клиента неизвестно. Команда не отправлена.");
        _=await call(true);
        for(var i=0;i<8;i++){
            await wait();
            if(WarpConnectionPolicy.State(await call(false))=="disconnected")return "отключён.";
        }
        throw new Refusal("клиент принял команду, но не подтвердил отключение.");
    }

    internal static async Task SelfTest(){
        // Test the production decision paths with scripted responses only. No SCM, file or CLI access.
        var calls=new List<string>();
        Task<string> Warp(){calls.Add("warp");return Task.FromResult("warp-ok");}
        string Zapret(){calls.Add("zapret");return "zapret-ok";}
        foreach(var choice in new[]{"warp","zapret","both"}){
            calls.Clear();
            await Execute("network-stop-"+choice,_=>{},Warp,Zapret);
            if(!calls.SequenceEqual(choice=="both"?["warp","zapret"]:[choice]))throw new Exception("Stop targets");
        }
        calls.Clear();
        try{await Execute("unknown",_=>{},Warp,Zapret);throw new Exception("Unknown stop operation");}
        catch(InvalidOperationException)when(calls.Count==0){}
        try{await Execute(CommandId.NetworkStopBoth,_=>{},()=>throw new Refusal("warp-failed"),Zapret);throw new Exception("Partial failure");}
        catch(InvalidOperationException e)when(e.Message.Contains("warp-failed")&&e.Message.Contains("zapret-ok")){}
        try{await Execute(CommandId.NetworkStopBoth,_=>{},Warp,()=>throw new Refusal("zapret-failed"));throw new Exception("Partial failure");}
        catch(InvalidOperationException e)when(e.Message.Contains("zapret-failed")&&e.Message.Contains("warp-ok")){}
        CheckService(true,true,0);
        foreach(var test in new[]{(false,true,0),(true,false,0),(true,true,1)}){
            try{CheckService(test.Item1,test.Item2,test.Item3);throw new Exception("Unsafe service stop");}
            catch(Refusal){}
        }
        async Task CheckCli(string[] states,int commands,bool success){
            int sent=0,read=0;
            Task<string> Call(bool stop){
                if(stop){sent++;return Task.FromResult("Success");}
                return Task.FromResult(states[Math.Min(read++,states.Length-1)]);
            }
            try{await Disconnect(Call,()=>Task.CompletedTask);if(!success)throw new Exception("Unconfirmed disconnect");}
            catch(Refusal)when(!success){}
            if(sent!=commands||read<states.Length)throw new Exception("Unexpected WARP exchange");
        }
        await CheckCli(["Status update: Disconnected"],0,true);
        await CheckCli(["Connected\nDisconnected"],0,false);
        await CheckCli(["Connecting","Connected","Disconnected"],1,true);
        await CheckCli(["Connected"],1,false);
        Console.WriteLine("PASS: network stop targets, independent outcomes, service approval, WARP status confirmation");
    }
}
