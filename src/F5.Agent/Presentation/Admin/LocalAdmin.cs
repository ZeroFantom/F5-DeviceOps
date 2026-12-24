using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text.Json;
using F5.Shared;
namespace F5.AgentInternal;
internal static class LocalAdmin {
    // Forward a fixed outcome through the elevated process exit code. No server text is trusted as UI.
    static int Outcome(string? status)=>status switch{
        "queued"=>0, "automation-not-ready"=>6, "busy"=>7, "service-offline"=>8, "old-service"=>9, _=>5
    };
    internal static string Describe(int code)=>code switch{
        0=>"Задание принято сервером. Результат появится после выполнения.",
        3=>"Для подтверждения нужны права администратора Windows.",
        6=>"Автозапуск FlaUI недоступен. Проверьте сеанс Windows, обновите службу и Agent, затем проверьте состояние автоматизации.",
        7=>"ПК уже выполняет другое задание. Дождитесь его завершения.",
        8=>"Служба не в сети. Проверьте подключение к серверу.",
        9=>"Для этой команды требуется обновить службу F5.",
        _=>"Задание не принято. Проверьте службу, сервер и разрешения."
    };
    internal static void SelfTest(){
        if(Outcome("queued")!=0||Outcome(null)==0||Outcome("other")==0||
           !Describe(Outcome("automation-not-ready")).Contains("FlaUI")||
           new[]{"automation-not-ready","busy","service-offline","old-service"}.Select(Outcome).Distinct().Count()!=4)
            throw new InvalidOperationException("Local service outcome");
    }
    internal static async Task<int> Run(string kind,string requestId){try{
        if(!Guid.TryParseExact(requestId,"N",out _))return 2;
        if(kind==CommandId.RestartFirmware||MaintenanceJobs.UsbReconnect(kind)||!MaintenanceJobs.Privileged(kind)||!MaintenanceJobs.Valid(kind,null))return 2;
        using var identity=WindowsIdentity.GetCurrent();if(!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))return 3;
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(17));var ct=timeout.Token;
        await using var pipe=new NamedPipeClientStream(".",LocalTransport.PipeName,PipeDirection.InOut,PipeOptions.Asynchronous,TokenImpersonationLevel.Impersonation);
        await pipe.ConnectAsync(2000,ct);await LocalTransport.Write(pipe,new LocalAgentRequest("","","LOCAL",kind,requestId),ct);var reply=await LocalTransport.Read<LocalAgentReply>(pipe,ct);
        if(reply.Status!=200||reply.Body==null)return 4;
        using var result=JsonDocument.Parse(reply.Body);
        int outcome=result.RootElement.ValueKind==JsonValueKind.Array&&result.RootElement.GetArrayLength()==1
            ?Outcome(result.RootElement[0].GetProperty("status").GetString()):5;
        if(outcome==0&&MaintenanceJobs.NeedsAutomation(kind)&&reply.WorkerJob is {} job&&Guid.TryParseExact(job,"N",out _)&&
            result.RootElement[0].GetProperty("jobId").GetString()==job)
            Automation.Program.Launch(job,false);
        return outcome;
    }catch{return 1;}}
}
