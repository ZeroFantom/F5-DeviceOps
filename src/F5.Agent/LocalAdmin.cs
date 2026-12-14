using System.IO.Pipes;
using System.Security.Principal;
using System.Text.Json;
using F5.Shared;
namespace F5.AgentInternal;
internal static class LocalAdmin {
    internal static async Task<int> Run(string kind,string requestId){try{
        if(!Guid.TryParseExact(requestId,"N",out _))return 2;
        if(kind=="restart-firmware"||!MaintenanceJobs.Privileged(kind)||!MaintenanceJobs.Valid(kind,null))return 2;
        using var identity=WindowsIdentity.GetCurrent();if(!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))return 3;
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(17));var ct=timeout.Token;
        await using var pipe=new NamedPipeClientStream(".",LocalTransport.PipeName,PipeDirection.InOut,PipeOptions.Asynchronous,TokenImpersonationLevel.Impersonation);
        await pipe.ConnectAsync(2000,ct);await LocalTransport.Write(pipe,new LocalAgentRequest("","","LOCAL",kind,requestId),ct);var reply=await LocalTransport.Read<LocalAgentReply>(pipe,ct);
        if(reply.Status!=200||reply.Body==null)return 4;using var result=JsonDocument.Parse(reply.Body);return result.RootElement.ValueKind==JsonValueKind.Array&&result.RootElement.GetArrayLength()==1&&result.RootElement[0].GetProperty("status").GetString()=="queued"?0:5;
    }catch{return 1;}}
}
