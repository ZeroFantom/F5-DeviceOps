using Microsoft.Extensions.Logging;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using F5.Shared;
// The only server connection belongs to the service. Agent tokens are scoped to this PC.
// Local interactive Windows users can use the relay, never receive the service token.
internal sealed class LocalWake {
    readonly object gate=new();long version=DateTime.UtcNow.Ticks;TaskCompletionSource<long> changed=new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal void Pulse(){lock(gate){version++;changed.TrySetResult(version);changed=new(TaskCreationOptions.RunContinuationsAsynchronously);}}
    internal async Task<long> Wait(long previous,CancellationToken ct){Task<long> pending;lock(gate){if(previous!=version)return version;pending=changed.Task;}try{return await pending.WaitAsync(TimeSpan.FromSeconds(10),ct);}catch(TimeoutException){lock(gate)return version;}}
}
/// <summary>Передаёт разрешённые запросы Agent на сервер, не раскрывая токен службы.</summary>
internal static class LocalAgentBridge {
    [System.Runtime.InteropServices.DllImport("kernel32.dll",SetLastError=true)]
    static extern bool GetNamedPipeClientProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe,out uint id);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    static extern uint WTSGetActiveConsoleSessionId();
    static bool InstalledAgent(NamedPipeServerStream pipe,bool console=false){
        if(!GetNamedPipeClientProcessId(pipe.SafePipeHandle,out var pid)||pid>int.MaxValue)return false;
        try{
            using var client=System.Diagnostics.Process.GetProcessById((int)pid);
            var expected=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"F5-DeviceOps-Agent","F5.Agent.exe");
            return (!console||client.SessionId>0&&client.SessionId==WTSGetActiveConsoleSessionId())&&string.Equals(client.MainModule?.FileName,expected,StringComparison.OrdinalIgnoreCase);
        }catch(Exception e) when(e is System.ComponentModel.Win32Exception or InvalidOperationException or ArgumentException){return false;}
    }
    internal static async Task Run(Uri server,string id,string serviceToken,HttpClient http,LocalWake wake,CancellationToken stop,ILogger log,Action<string> record){
        var acl=new PipeSecurity();acl.SetAccessRuleProtection(true,false);
        acl.AddAccessRule(new PipeAccessRule(new SecurityIdentifier("S-1-5-2"),PipeAccessRights.FullControl,AccessControlType.Deny));
        foreach(var sid in new[]{"S-1-5-18","S-1-5-32-544"})acl.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(sid),PipeAccessRights.FullControl,AccessControlType.Allow));
        acl.AddAccessRule(new PipeAccessRule(new SecurityIdentifier("S-1-5-4"),PipeAccessRights.ReadWrite,AccessControlType.Allow));
        long nextWarning=0,lastConsoleHeartbeat=0;uint consolePid=0;
        void Warn(string code){var now=Environment.TickCount64;var previous=Interlocked.Read(ref nextWarning);if(now>=previous&&Interlocked.CompareExchange(ref nextWarning,now+60000,previous)==previous){log.LogWarning("Local IPC failure: {Code}",code);record(code.ToLowerInvariant().Replace('_','-'));}}
        async Task Listen(){while(!stop.IsCancellationRequested){try{
            await using var pipe=NamedPipeServerStreamAcl.Create(LocalTransport.PipeName,PipeDirection.InOut,4,PipeTransmissionMode.Byte,PipeOptions.Asynchronous,65536,65536,acl);
            await pipe.WaitForConnectionAsync(stop);using var timeout=CancellationTokenSource.CreateLinkedTokenSource(stop);timeout.CancelAfter(TimeSpan.FromSeconds(15));var ct=timeout.Token;
            var request=await LocalTransport.Read<LocalAgentRequest>(pipe,ct);
            if((request.GameStatus!=null||request.WorkerStart!=null)&&(request.Method!="POST"||request.Path!="heartbeat")){
                await LocalTransport.Write(pipe,new LocalAgentReply(403,null),ct);continue;
            }
            if(request.Method=="RGB"){
                if(!OpenRgbMachine.IsSwitch(request)||!InstalledAgent(pipe,true)||
                    !GetNamedPipeClientProcessId(pipe.SafePipeHandle,out var client)||client!=Volatile.Read(ref consolePid)||
                    Environment.TickCount64-Volatile.Read(ref lastConsoleHeartbeat)>180000||
                    File.Exists(Path.Combine(Operations.Root,"migration.json"))){
                    await LocalTransport.Write(pipe,new LocalAgentReply(403,null),ct);continue;
                }
                timeout.CancelAfter(TimeSpan.FromSeconds(28));
                bool done=false;
                try{done=await MsiLightingServices.Switch(request.Path=="openrgb",ct);}
                catch(Exception e){log.LogWarning("MSI lighting controller switch: {Type}",e.GetType().Name);}
                await LocalTransport.Write(pipe,new LocalAgentReply(done?200:409,null),ct);continue;
            }
            // The installed recorder can only exchange bounded UIA steps for its own station.
            if(request.Method=="RECORD"){
                bool admin=false;
                pipe.RunAsClient(()=>{using var client=WindowsIdentity.GetCurrent(true);admin=client!=null&&new WindowsPrincipal(client).IsInRole(WindowsBuiltInRole.Administrator);});
                if(!admin||!InstalledAgent(pipe,true)||!WorkerLaunch.Available||request.Id!=""||request.Token!=""||
                   request.Path!="recording"||request.GuestToken!=null||request.Body is not {Length:>0 and <=196608}||
                   File.Exists(Path.Combine(Operations.Root,"migration.json"))){
                    await LocalTransport.Write(pipe,new LocalAgentReply(403,null),ct);continue;
                }
                using var capture=new HttpRequestMessage(HttpMethod.Post,$"{server.GetLeftPart(UriPartial.Authority)}/api/v1/service/{id}/recording");
                capture.Headers.Authorization=new("Bearer",serviceToken);
                capture.Content=new StringContent(request.Body,Encoding.UTF8,"application/json");
                using var report=await http.SendAsync(capture,ct);
                await LocalTransport.Write(pipe,new LocalAgentReply((int)report.StatusCode,await report.Content.ReadAsStringAsync(ct)),ct);
                continue;
            }
            // Privileged local actions are limited to the current station and require an elevated Windows identity.
            if(request.Method=="LOCAL"){
                if(MaintenanceJobs.UsbReconnect(request.Path)){await LocalTransport.Write(pipe,new LocalAgentReply(403,null),ct);continue;}
                if(File.Exists(Path.Combine(Operations.Root,"migration.json"))){await LocalTransport.Write(pipe,new LocalAgentReply(409,null),ct);continue;}
                bool elevated=false;try{pipe.RunAsClient(()=>{using var identity=WindowsIdentity.GetCurrent(true);elevated=identity!=null&&new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);});}catch{}
                if(!elevated||request.Path==null||request.Id!=""||request.Token!=""||!Guid.TryParseExact(request.Body,"N",out _)||request.GuestToken!=null||request.Path=="restart-firmware"||!MaintenanceJobs.Privileged(request.Path)||!MaintenanceJobs.Valid(request.Path,null)){await LocalTransport.Write(pipe,new LocalAgentReply(403,null),ct);continue;}
                using var operation=new HttpRequestMessage(HttpMethod.Post,$"{server.GetLeftPart(UriPartial.Authority)}/api/v1/service/{id}/local-job");operation.Headers.Authorization=new("Bearer",serviceToken);operation.Content=new StringContent(System.Text.Json.JsonSerializer.Serialize(new{kind=request.Path,requestId=request.Body}),Encoding.UTF8,"application/json");using var result=await http.SendAsync(operation,ct);var resultBody=await result.Content.ReadAsStringAsync(ct);
                var localStart=result.IsSuccessStatusCode&&InstalledAgent(pipe,true)?WorkerLaunch.LocalStart(request.Path,resultBody):null;
                await LocalTransport.Write(pipe,new LocalAgentReply((int)result.StatusCode,resultBody,WorkerJob:localStart),ct);continue;
            }
            if(request.Id!=id||!LocalTransport.Valid(request)){await LocalTransport.Write(pipe,new LocalAgentReply(403,null),ct);continue;}
            if(request.Method=="WAIT"){var version=await wake.Wait(long.Parse(request.Body!),ct);await LocalTransport.Write(pipe,new LocalAgentReply(200,version.ToString(System.Globalization.CultureInfo.InvariantCulture)),ct);continue;}
            // Only the installed Agent can relay the fixed worker operations using the machine identity.
            bool worker=request.Path is "pool-worker/poll" or "pool-worker/result" or "pool-worker/minecraft";
            if(worker&&!InstalledAgent(pipe)){await LocalTransport.Write(pipe,new LocalAgentReply(403,null),ct);continue;}
            string scope=worker?"service":"agent";
            using var msg=new HttpRequestMessage(new HttpMethod(request.Method),$"{server.GetLeftPart(UriPartial.Authority)}/api/v1/{scope}/{id}/{request.Path}");msg.Headers.Authorization=new("Bearer",worker?serviceToken:request.Token);if(request.GuestToken!=null)msg.Headers.Add(LocalTransport.GuestSessionHeader,request.GuestToken);if(request.Body!=null)msg.Content=new StringContent(request.Body,Encoding.UTF8,"application/json");
            using var response=await http.SendAsync(msg,ct);var body=await response.Content.ReadAsStringAsync(ct);
            // Only a successful authenticated agent heartbeat advertises this session's address.
            var confirmed=request.Method=="POST"&&request.Path=="heartbeat"&&response.IsSuccessStatusCode?server.AbsoluteUri:null;
            bool trusted=confirmed!=null&&request.WorkerAvailable!=null&&InstalledAgent(pipe,true);
            if(trusted&&GetNamedPipeClientProcessId(pipe.SafePipeHandle,out var installedPid)){
                Volatile.Write(ref consolePid,installedPid);Volatile.Write(ref lastConsoleHeartbeat,Environment.TickCount64);
            }
            var launch=trusted?WorkerLaunch.Observe(request.WorkerAvailable==true,request.WorkerDeclined,request.WorkerStart):null;
            var app=trusted?AppDispatch.Observe(request.AppsSupported,request.AppResult,request.AppsStatus,request.GameStatus):null;
            await LocalTransport.Write(pipe,new LocalAgentReply((int)response.StatusCode,body,confirmed,launch,app),ct);
        }catch(OperationCanceledException) when(stop.IsCancellationRequested){break;}catch(Exception e){Warn(e switch{OperationCanceledException=>"IPC_TIMEOUT",InvalidDataException=>"IPC_INVALID_FRAME",EndOfStreamException=>"IPC_TRUNCATED_FRAME",HttpRequestException=>"IPC_UPSTREAM_FAILED",IOException=>"IPC_IO_FAILED",_=>"IPC_UNEXPECTED_FAILURE"});try{await Task.Delay(500,stop);}catch(OperationCanceledException){break;}}}}
        await Task.WhenAll(Listen(),Listen(),Listen(),Listen());
    }
}
