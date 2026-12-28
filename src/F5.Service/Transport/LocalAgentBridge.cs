using StationFiles = F5.Shared.DeviceOpsDefaults.Station;
using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using Microsoft.Extensions.Logging;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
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
    const string NvidiaOpen="NVIDIA App · открываем клиент для проверки Game Ready";
    sealed record NvidiaPoll(Job? ServiceJob,string? CancelJobId);
    sealed record Execution(string Id,DateTimeOffset Started);
    static readonly JsonSerializerOptions WebJson=new(JsonSerializerDefaults.Web);
    // Only the service can read the protected queue. Return a single opaque
    // AppJob ID to the installed tray, never a path, command line or file data.
    static string? NvidiaClientOffer(string body,string queue,DateTimeOffset now){
        if(!body.Contains(CommandId.UpdateNvidiaDriver,StringComparison.Ordinal))return null;
        try{
            var poll=JsonSerializer.Deserialize<NvidiaPoll>(body,WebJson);
            if(poll?.ServiceJob is not {Kind:CommandId.UpdateNvidiaDriver,Origin:F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin,State:"delivered",
                CancelRequested:false,ConfirmNvidiaBundle:true,Progress:NvidiaOpen} job||
                poll.CancelJobId==job.Id||!Guid.TryParseExact(job.Id,"N",out _))return null;
            var prefix=Path.Combine(queue,job.Id);
            if(File.Exists(prefix+".nv-client-open.json"))return null;
            T Read<T>(string suffix) where T:class {
                var file=prefix+suffix;
                LauncherWorkflow.RequireOrdinaryFile(file);
                using var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
                if(stream.Length is <=0 or >4096)throw new InvalidDataException();
                return JsonSerializer.Deserialize<T>(stream)??throw new InvalidDataException();
            }
            var claim=Read<InstallerRequest>(".claimed.json");
            if(!InstallerProtocol.Valid(claim)||!InstallerProtocol.NvidiaClient(claim)||claim.Id!=job.Id||
                claim.Expires<=now||claim.Expires>now.AddMinutes(3)||Read<string>(".progress.json")!=NvidiaOpen)
                return null;
            var execution=Read<Execution>(".execution.json");
            if(execution.Id!=job.Id||execution.Started>now||execution.Started<now.AddMinutes(-3))return null;
            if(File.Exists(prefix+".cancel.json")||File.Exists(prefix+".reply.json"))return null;
            // Consume before delivery, even on IPC failure or a tray restart.
            using var mark=new FileStream(prefix+".nv-client-open.json",FileMode.CreateNew,FileAccess.Write,FileShare.None);
            JsonSerializer.Serialize(mark,now);
            mark.Flush(true);
            return job.Id;
        }catch(Exception e) when(e is not OutOfMemoryException){return null;}
    }
    internal static void NvidiaClientSelfTest(string folder){
        // The caller supplies its private scratch directory. No real queue, CLI or UI.
        var queue=Directory.CreateDirectory(Path.Combine(folder,"nv-client-offer")).FullName;
        var id=Guid.NewGuid().ToString("N");
        var other=Guid.NewGuid().ToString("N");
        var now=DateTimeOffset.UtcNow;
        var prefix=Path.Combine(queue,id);
        var job=new Job(id,CommandId.UpdateNvidiaDriver,now,State:"delivered",Progress:NvidiaOpen,
            Origin:F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin,ConfirmNvidiaBundle:true);
        var claim=new InstallerRequest(id,job.Kind,new string('A',64),now.AddMinutes(2),
            ConfirmNvidiaBundle:true,NvidiaTarget:"621.47");
        string? Offer(Job j,string? cancelled=null)=>NvidiaClientOffer(
            JsonSerializer.Serialize(new NvidiaPoll(j,cancelled),WebJson),queue,now);
        void Deny(){
            if(Offer(job)!=null||File.Exists(prefix+".nv-client-open.json"))throw new Exception("Unverified native NVIDIA offer");
        }
        Deny();
        InstallerProtocol.Write(prefix+".claimed.json",claim);
        InstallerProtocol.Write(prefix+".progress.json",NvidiaOpen);
        Deny();
        InstallerProtocol.Write(prefix+".execution.json",new Execution(other,now));
        Deny();
        InstallerProtocol.Write(prefix+".execution.json",new Execution(id,now));
        foreach(var invalid in new[]{claim with{Id=other},claim with{Expires=now},claim with{NvidiaTarget=null},
            claim with{ConfirmNvidiaBundle=false},claim with{Sha256="bad"}}){
            InstallerProtocol.Write(prefix+".claimed.json",invalid);
            Deny();
        }
        InstallerProtocol.Write(prefix+".claimed.json",claim);
        InstallerProtocol.Write(prefix+".progress.json","other");
        Deny();
        InstallerProtocol.Write(prefix+".progress.json",NvidiaOpen);
        foreach(var suffix in new[]{".cancel.json",".reply.json"}){
            File.WriteAllText(prefix+suffix,"{}");Deny();File.Delete(prefix+suffix);
        }
        if(Offer(job,id)!=null||Offer(job with{Origin="guest"})!=null||Offer(job with{State="queued"})!=null||
           Offer(job with{CancelRequested=true})!=null||Offer(job with{ConfirmNvidiaBundle=false})!=null||
           Offer(job with{Progress="other"})!=null||Offer(job)!=id||Offer(job)!=null)
            throw new Exception("Native NVIDIA acknowledgement scope or replay");
        Console.WriteLine("PASS: NVIDIA app handoff bound to one protected claim and authenticated job");
    }
    [System.Runtime.InteropServices.DllImport("kernel32.dll",SetLastError=true)]
    static extern bool GetNamedPipeClientProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe,out uint id);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    static extern uint WTSGetActiveConsoleSessionId();
    static bool InstalledAgent(NamedPipeServerStream pipe,bool console=false)=>InstalledAgent(pipe,console,out _);
    static bool InstalledAgent(NamedPipeServerStream pipe,bool console,out (uint Pid,long Started) identity){
        identity=default;
        if(!GetNamedPipeClientProcessId(pipe.SafePipeHandle,out var pid)||pid>int.MaxValue)return false;
        try{
            using var client=System.Diagnostics.Process.GetProcessById((int)pid);
            identity=(pid,client.StartTime.ToUniversalTime().Ticks);
            var expected=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"F5-DeviceOps-Agent",StationFiles.AgentExecutable);
            return (!console||client.SessionId>0&&client.SessionId==WTSGetActiveConsoleSessionId())&&string.Equals(client.MainModule?.FileName,expected,StringComparison.OrdinalIgnoreCase);
        }catch(Exception e) when(e is System.ComponentModel.Win32Exception or InvalidOperationException or ArgumentException){return false;}
    }
    internal static async Task Run(Uri server,string id,string serviceToken,HttpClient http,LocalWake wake,GuestConsoleBridge internet,CancellationToken stop,ILogger log,Action<string> record,bool lab){
        var acl=new PipeSecurity();acl.SetAccessRuleProtection(true,false);
        acl.AddAccessRule(new PipeAccessRule(new SecurityIdentifier("S-1-5-2"),PipeAccessRights.FullControl,AccessControlType.Deny));
        foreach(var sid in new[]{"S-1-5-18","S-1-5-32-544"})acl.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(sid),PipeAccessRights.FullControl,AccessControlType.Allow));
        acl.AddAccessRule(new PipeAccessRule(new SecurityIdentifier("S-1-5-4"),PipeAccessRights.ReadWrite,AccessControlType.Allow));
        var preparation=new ClientProcesses.Preparation();
        long nextWarning=0,lastConsoleHeartbeat=0;uint consolePid=0;
        void Warn(string code){var now=Environment.TickCount64;var previous=Interlocked.Read(ref nextWarning);if(now>=previous&&Interlocked.CompareExchange(ref nextWarning,now+60000,previous)==previous){log.LogWarning("Local IPC failure: {Code}",code);record(code.ToLowerInvariant().Replace('_','-'));}}
        async Task Listen(){while(!stop.IsCancellationRequested){try{
            await using var pipe=NamedPipeServerStreamAcl.Create(LocalTransport.PipeName,PipeDirection.InOut,4,PipeTransmissionMode.Byte,PipeOptions.Asynchronous,65536,65536,acl);
            await pipe.WaitForConnectionAsync(stop);using var timeout=CancellationTokenSource.CreateLinkedTokenSource(stop);timeout.CancelAfter(TimeSpan.FromSeconds(15));var ct=timeout.Token;
            var request=await LocalTransport.Read<LocalAgentRequest>(pipe,ct);
            if((request.GameStatus!=null||request.WorkerStart!=null)&&(request.Method!="POST"||request.Path!="heartbeat")){
                await LocalTransport.Write(pipe,new LocalAgentReply(403,null),ct);continue;
            }
            if(request.Method=="PREPARE"){
                if(!InstalledAgent(pipe,true)||!GetNamedPipeClientProcessId(pipe.SafePipeHandle,out var caller)||
                    caller!=Volatile.Read(ref consolePid)||File.Exists(Path.Combine(Operations.Root,"migration.json"))){
                    await LocalTransport.Write(pipe,new LocalAgentReply(403,null),ct);continue;
                }
                timeout.CancelAfter(TimeSpan.FromSeconds(25));
                var prepared=await preparation.Run(caller,request,ct);
                await LocalTransport.Write(pipe,prepared,ct);continue;
            }
            if(request.Method=="RGB"){
                if(!OpenRgbMachine.IsSwitch(request)||!InstalledAgent(pipe,true)||
                    !GetNamedPipeClientProcessId(pipe.SafePipeHandle,out var client)||client!=Volatile.Read(ref consolePid)||
                    Environment.TickCount64-Volatile.Read(ref lastConsoleHeartbeat)>180000||
                    File.Exists(Path.Combine(Operations.Root,"migration.json"))){
                    await LocalTransport.Write(pipe,new LocalAgentReply(403,null),ct);continue;
                }
                bool prepare=request.Path=="prepare";
                timeout.CancelAfter(prepare?TimeSpan.FromSeconds(290):TimeSpan.FromSeconds(82));
                bool done=false;
                try{
                    done=prepare?await StationProvisioning.PrepareFallback(server,lab,record,log,ct):
                        await MsiLightingServices.Switch(request.Path=="openrgb",ct);
                }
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
                if(!elevated||request.Path==null||request.Id!=""||request.Token!=""||!Guid.TryParseExact(request.Body,"N",out _)||request.GuestToken!=null||request.Path==CommandId.RestartFirmware||!MaintenanceJobs.Privileged(request.Path)||!MaintenanceJobs.Valid(request.Path,null)){await LocalTransport.Write(pipe,new LocalAgentReply(403,null),ct);continue;}
                using var operation=new HttpRequestMessage(HttpMethod.Post,$"{server.GetLeftPart(UriPartial.Authority)}/api/v1/service/{id}/local-job");operation.Headers.Authorization=new("Bearer",serviceToken);operation.Content=new StringContent(System.Text.Json.JsonSerializer.Serialize(new{kind=request.Path,requestId=request.Body}),Encoding.UTF8,"application/json");using var result=await http.SendAsync(operation,ct);var resultBody=await result.Content.ReadAsStringAsync(ct);
                var localStart=result.IsSuccessStatusCode&&InstalledAgent(pipe,true)?WorkerLaunch.LocalStart(request.Path,resultBody):null;
                await LocalTransport.Write(pipe,new LocalAgentReply((int)result.StatusCode,resultBody,WorkerJob:localStart),ct);continue;
            }
            if(request.Id!=id||!LocalTransport.Valid(request)){await LocalTransport.Write(pipe,new LocalAgentReply(403,null),ct);continue;}
            if(request.Path==LocalTransport.GuestInternetPath){
                if(!InstalledAgent(pipe,true,out var callerIdentity)||callerIdentity.Pid!=Volatile.Read(ref consolePid)||
                    File.Exists(Path.Combine(Operations.Root,"migration.json"))){
                    await LocalTransport.Write(pipe,new LocalAgentReply(403,null),ct);continue;
                }
                var connection=await internet.Relay(http,server,id,serviceToken,callerIdentity,request,ct);
                await LocalTransport.Write(pipe,connection,ct);
                continue;
            }
            // This policy-only path never enters the normal heartbeat offer/worker dispatch below.
            if(request.Path==LocalTransport.GuestWarmupPath&&(!InstalledAgent(pipe,true)||!GetNamedPipeClientProcessId(pipe.SafePipeHandle,out var warmupClient)||
                warmupClient!=Volatile.Read(ref consolePid)||File.Exists(Path.Combine(Operations.Root,"migration.json")))){
                await LocalTransport.Write(pipe,new LocalAgentReply(403,null),ct);continue;
            }
            if(request.Method=="WAIT"){var version=await wake.Wait(long.Parse(request.Body!),ct);await LocalTransport.Write(pipe,new LocalAgentReply(200,version.ToString(System.Globalization.CultureInfo.InvariantCulture)),ct);continue;}
            // Only the installed Agent can relay the fixed worker operations using the machine identity.
            bool worker=request.Path is "pool-worker/poll" or "pool-worker/result" or "pool-worker/minecraft";
            if(worker&&!InstalledAgent(pipe)){await LocalTransport.Write(pipe,new LocalAgentReply(403,null),ct);continue;}
            string scope=worker?"service":"agent";
            using var msg=new HttpRequestMessage(new HttpMethod(request.Method),$"{server.GetLeftPart(UriPartial.Authority)}/api/v1/{scope}/{id}/{request.Path}");msg.Headers.Authorization=new("Bearer",worker?serviceToken:request.Token);if(request.GuestToken!=null)msg.Headers.Add(LocalTransport.GuestSessionHeader,request.GuestToken);if(request.Body!=null)msg.Content=new StringContent(request.Body,Encoding.UTF8,"application/json");
            var consoleGeneration=internet.Generation;
            using var response=await http.SendAsync(msg,ct);var body=await response.Content.ReadAsStringAsync(ct);
            // Only a successful authenticated agent heartbeat advertises this session's address.
            var confirmed=request.Method=="POST"&&request.Path=="heartbeat"&&response.IsSuccessStatusCode?server.AbsoluteUri:null;
            (uint Pid,long Started) identity=default;
            bool trusted=confirmed!=null&&request.WorkerAvailable!=null&&InstalledAgent(pipe,true,out identity);
            uint installedPid=0;
            if(trusted&&GetNamedPipeClientProcessId(pipe.SafePipeHandle,out installedPid)){
                internet.Observe(identity,request.Token,consoleGeneration,body);
                Volatile.Write(ref consolePid,installedPid);Volatile.Write(ref lastConsoleHeartbeat,Environment.TickCount64);
            }
            ManagedInstallerOffer? offer=null;
            if(trusted&&request.WorkerAvailable==true&&request.WorkerStart!=null&&installedPid!=0){
                try{
                    var poll=JsonSerializer.Deserialize<NvidiaPoll>(body,WebJson);
                    offer=WorkerLaunch.OfferFor(poll?.ServiceJob,poll?.CancelJobId,installedPid,request.WorkerStart,DateTimeOffset.UtcNow);
                }catch(JsonException){/* Do not authorize on an incomplete heartbeat. */}
            }
            var launch=trusted?WorkerLaunch.Observe(request.WorkerAvailable==true,request.WorkerDeclined,request.WorkerStart,offer):null;
            var app=trusted?AppDispatch.Observe(request.AppsSupported,request.AppResult,request.AppsStatus,request.GameStatus,identity):null;
            if(trusted&&request.WorkerAvailable==true&&app==null&&launch==null)
                app=NvidiaClientOffer(body,Path.Combine(Operations.Root,"automation"),DateTimeOffset.UtcNow);
            var hub=trusted&&installedPid!=0&&launch==null&&app==null
                ?GHubClientDispatch.Observe(installedPid,body,request):null;
            if(trusted)preparation.Observe(installedPid,body,hub);
            await LocalTransport.Write(pipe,new LocalAgentReply((int)response.StatusCode,body,confirmed,launch,app,hub),ct);
        }catch(OperationCanceledException) when(stop.IsCancellationRequested){break;}catch(Exception e){Warn(e switch{OperationCanceledException=>"IPC_TIMEOUT",InvalidDataException=>"IPC_INVALID_FRAME",EndOfStreamException=>"IPC_TRUNCATED_FRAME",HttpRequestException=>"IPC_UPSTREAM_FAILED",IOException=>"IPC_IO_FAILED",_=>"IPC_UNEXPECTED_FAILURE"});try{await Task.Delay(500,stop);}catch(OperationCanceledException){break;}}}}
        await Task.WhenAll(Listen(),Listen(),Listen(),Listen());
    }
}
