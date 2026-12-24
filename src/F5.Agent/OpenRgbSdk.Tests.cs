using F5.Shared;
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;

namespace F5.AgentInternal;
internal static partial class OpenRgbSdk {
    static async Task PcSelfTest(byte[] descriptor,Device original){
        await PcLighting.SwitchSelfTest();
        var profile=new JsonObject();OpenRgbProfile.Configure(profile);
        if(profile["Detectors"]?["detectors"]?["Logitech G403 HERO"]?.GetValue<bool>()!=false||
            profile["Server"]?["default_host"]?.GetValue<string>()!="127.0.0.1"||
            !OpenRgbProfile.Arguments.Contains("--startminimized --server --server-host 127.0.0.1 --server-port 6742"))
            throw new Exception("OpenRGB tray / G HUB isolation");
        if(PcTarget(original,"all")||PcTarget(original with{Public=original.Public with{Type=6}},"all"))throw new Exception("Mouse in PC group");
        var memory=original with{Public=original.Public with{Type=1}};
        if(!PcTarget(memory,"dram")||PcTarget(memory,"board")||!PcTarget(memory,"all")||PcTarget(memory with{CanSelectDirect=false},"all"))
            throw new Exception("DRAM selection");
        var command=new LocalAgentRequest("","","RGB","openrgb",null);
        if(!OpenRgbMachine.IsSwitch(command)||OpenRgbMachine.IsSwitch(command with{Path="other"})||
           OpenRgbMachine.IsSwitch(command with{Body="file"})||LocalTransport.Valid(command)||
           !MaintenanceJobs.Valid(OpenRgbMachine.Command,"#00A0FF")||MaintenanceJobs.Valid(OpenRgbMachine.Command,"not a colour"))
           throw new Exception("OpenRGB route");
        // Construct a second, currently selected mode. A real device must
        // acknowledge the switch to Direct before the first colour packet.
        var bytes=descriptor.ToArray();
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4),1);
        var modeStart=Array.IndexOf(bytes,(byte)'D')-2;
        var modeEnd=modeStart+2+"Direct".Length+1+4+4+36+4+2;
        var alt=bytes[modeStart..modeEnd];"Static"u8.CopyTo(alt.AsSpan(2));
        var inactive=bytes[..modeEnd].Concat(alt).Concat(bytes[modeEnd..]).ToArray();
        BinaryPrimitives.WriteInt32LittleEndian(inactive,inactive.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(inactive.AsSpan(modeStart-6),2);
        BinaryPrimitives.WriteInt32LittleEndian(inactive.AsSpan(modeStart-4),1);
        var chosen=Parse(0,inactive);
        if(chosen.Public.Direct||!chosen.CanSelectDirect)throw new Exception("Cannot enter Direct");
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(5));var ct=limit.Token;
        using var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();
        using var client=new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback,((IPEndPoint)listener.LocalEndpoint).Port,ct);
        using var peer=await listener.AcceptTcpClientAsync(ct);
        async Task Serve(){
            var remote=peer.GetStream();
            foreach(uint packet in new uint[]{0,1,1100,1}){
                var header=new byte[16];await remote.ReadExactlyAsync(header,ct);
                if(U32(header,8)!=packet||U32(header,12)!=(packet==1?4:0))throw new Exception("Unexpected SDK request");
                if(packet==1)await remote.ReadExactlyAsync(new byte[4],ct);
                if(packet==1100){BinaryPrimitives.WriteInt32LittleEndian(inactive.AsSpan(modeStart-4),0);continue;}
                await Send(remote,0,packet,packet==0?Word(1):inactive,ct);
            }
        }
        var serve=Serve();
        var direct=await SelectDirect(client.GetStream(),chosen,()=>true,ct);await serve;
        if(!direct.Public.Direct)throw new Exception("Unconfirmed Direct mode");
        Console.WriteLine("PASS: OpenRGB tray, G HUB isolation, PC selection, RGB IPC and Direct readback");
    }
}

internal static partial class PcLighting {
    static async Task CloseSelfTest(){
        if(OperatingSystem.IsWindows()){
            using var pin=OpenProcess(QueryLimitedInformation|Synchronize,false,Environment.ProcessId);
            if(pin.IsInvalid||Exited(pin)||!StringComparer.OrdinalIgnoreCase.Equals(ImagePath(pin),Environment.ProcessPath))
                throw new Exception("Read-only RGB process identity");
        }
        var requests=0;var stops=0;var exited=false;
        Task Run(Func<string> verify,Func<bool> request)=>CloseVerified("FURYCTRL",()=>exited,verify,
            ()=>{requests++;return request();},()=>{stops++;exited=true;},_=>Task.CompletedTask);
        async Task Reject(Func<string> verify,Func<bool> request,string expected){
            try{await Run(verify,request);throw new Exception("Unsafe RGB process transition");}
            catch(InvalidOperationException e)when(e.Message.Contains(expected,StringComparison.Ordinal)){}
            if(stops!=0)throw new Exception("RGB stop after failed validation");
        }
        foreach(var (raised,same,session) in new[]{(true,true,1),(false,false,1),(false,true,2)})
            await Reject(()=>{RequireOwner("FURYCTRL",raised,same,session,1);return "app";},()=>true,"FURYCTRL");
        await Reject(()=>throw new System.ComponentModel.Win32Exception(5),()=>true,"проверка процесса");
        if(requests!=0)throw new Exception("RGB request before token check");
        await Reject(()=>"app",()=>throw new UnauthorizedAccessException(),"штатное закрытие окна");
        var reads=0;
        await Reject(()=>++reads==1?"app":"other",()=>false,"изменился процесс");
        reads=0;
        await Reject(()=>{RequireOwner("FURYCTRL",++reads>1,true,1,1);return "app";},()=>true,"повышенными");
        reads=0;
        await Run(()=>{reads++;return "app";},()=>exited=true);
        if(reads!=1||stops!=0)throw new Exception("Normal window close escalated");
        exited=false;reads=0;
        await Run(()=>{reads++;return "app";},()=>false);
        if(reads!=2||stops!=1)throw new Exception("Tray process not revalidated");
        Task Broken()=>Task.FromException(new IOException("rollback failure"));
        var primary=new InvalidOperationException("initial failure");
        try{await WithRollback(()=>Task.FromException<JobResult>(primary),Broken);throw new Exception("Masked RGB failure");}
        catch(InvalidOperationException e)when(e.InnerException==primary&&e.Message.StartsWith(primary.Message)&&e.Message.Contains("rollback failure")){}
        var failed=await WithRollback(()=>Task.FromResult(new JobResult("failed",primary.Message)),Broken);
        if(failed.State!="failed"||!failed.Summary.StartsWith(primary.Message)||!failed.Summary.Contains("rollback failure"))
            throw new Exception("Masked RGB settings result");
        var success=await WithRollback(()=>Task.FromResult(new JobResult("completed","ok")),Broken);
        if(success.Summary!="ok")throw new Exception("Unexpected RGB rollback");
        Console.WriteLine("PASS: limited RGB process handle, access denial, token checks and original failure on rollback");
    }
    internal static async Task SwitchSelfTest(){
        await CloseSelfTest();
        var actions=new List<string>();
        Task Record(string action){actions.Add(action);return Task.CompletedTask;}
        Task Run(bool open,bool active=false,bool blocked=false)=>Handoff(open,active,Record,
            pause=>Record(pause?"pause":"resume"),()=>{
                actions.Add("check");if(blocked)throw new InvalidOperationException();
            },()=>Record("server"));
        await Run(true);
        if(!actions.Contains("DCv2")||actions.Contains("lghub")||!actions.TakeLast(3).SequenceEqual(["pause","check","server"]))
            throw new Exception("OpenRGB before MSI stop");
        if(!actions.Contains("FURYCTRL")||FuryApps.Any(app=>!actions.Contains(app)||!PauseStartup(app,true)))
            throw new Exception("OpenRGB must exclude FURY CTRL");
        actions.Clear();await Run(true,true);
        if(actions.Contains("OpenRGB")||actions.Contains("server"))throw new Exception("Existing server restarted");
        actions.Clear();await Run(false,true);
        if(!actions.TakeLast(3).SequenceEqual(["OpenRGB","check","resume"])||actions.Contains("DCv2"))
            throw new Exception("MSI resumed before OpenRGB stopped");
        if(FuryApps.Any(app=>actions.Contains(app)||PauseStartup(app,false))||
           !actions.Contains("SignalRgb")||!PauseStartup("SignalRGB",false)||!PauseStartup("OpenRGB",false))
            throw new Exception("MSI must leave DRAM to FURY CTRL and exclude global controllers");
        actions.Clear();
        try{await Run(true,blocked:true);throw new Exception("Unexpected handoff");}
        catch(InvalidOperationException){}
        if(actions.Contains("server"))throw new Exception("OpenRGB started with a conflict");
        Console.WriteLine("PASS: ordered MSI and OpenRGB handoff, tray reuse and failed stop");
    }
}
