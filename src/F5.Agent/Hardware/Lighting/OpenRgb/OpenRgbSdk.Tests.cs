using F5.Shared;
using FlaUI.Core.Definitions;
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;

namespace F5.AgentInternal;
internal static partial class OpenRgbSdk {
    static async Task GroupSelfTest(Device sample){
        const uint rgb=0x00332211;
        Device Item(string key,int type)=>sample with{Identity=key,Public=sample.Public with{Type=type},Colors=[rgb]};
        var board=Item("board",0);var memory=Item("ram",1);var other=Item("ram2",1);
        Device[] inventory=[board,memory,other,Item("gpu",2),Item("led",4),Item("keyboard",5),sample];
        if(PcLighting.Zone(OpenRgbMachine.Ram,"all")!="dram"||PcLighting.Zone(OpenRgbMachine.Both,"all")!="both"||
           PcLighting.Zone(OpenRgbMachine.Board,"all")!="board"||PcLighting.Zone(OpenRgbMachine.Command,"case")!="case"||
           !MaintenanceJobs.Valid(OpenRgbMachine.Ram,"#112233")||!MaintenanceJobs.Valid(OpenRgbMachine.Both,"#112233")||
           !Group(inventory,"dram").SequenceEqual([memory,other])||!Group(inventory,"both").SequenceEqual([board,memory,other])||
           Complete([memory],"both")||Complete([board],"both")||Complete([memory,other with{CanSelectDirect=false}],"dram"))
            throw new Exception("OpenRGB exact group scope");
        async Task Check(string zone,string fault,int expected){
            using var stop=new CancellationTokenSource();
            var writes=new List<string>();int directs=0,reads=0;
            var selected=Group(inventory,zone);
            Task<Device[]> Scan(){
                reads++;
                var rows=inventory.ToArray();
                if(fault=="removed"&&reads==2)rows=rows.Where(d=>d!=memory).ToArray();
                if(fault=="mode"&&reads==2)rows[1]=memory with{Public=memory.Public with{Direct=false}};
                if(fault=="changed"&&reads==3)rows[1]=memory with{Colors=[0]};
                return Task.FromResult(rows);
            }
            Task<Device> Select(Device d){
                directs++;
                if(fault=="direct"&&d==memory)throw new IOException();
                return Task.FromResult(d);
            }
            Task Write(Device d,Action sending){
                if(directs!=selected.Length||reads<2)throw new Exception("OpenRGB wrote before preflight");
                sending();writes.Add(d.Identity);
                if(fault=="write"&&writes.Count==2)throw new IOException();
                if(fault=="cancel")stop.Cancel();
                return Task.CompletedTask;
            }
            try{
                await WriteGroup(zone,selected,rgb,Select,Scan,Write,()=>true,stop.Token);
                if(fault!=""||reads!=3)throw new Exception("Unconfirmed OpenRGB success");
            }catch(Exception e) when(e is InvalidOperationException or IOException){
                if(fault==""||e.Message.Contains("частичная запись")!=(expected>0))throw;
            }
            if(!writes.SequenceEqual(selected.Take(expected).Select(d=>d.Identity)))throw new Exception("OpenRGB unexpected write");
        }
        await Check("both","",3);await Check("dram","",2);await Check("board","",1);
        var unsupported=board with{CanSelectDirect=false};
        if(Complete(Group([board,unsupported],"board"),"board"))
            throw new Exception("OpenRGB partial motherboard group");
        await Check("both","direct",0);await Check("both","mode",0);await Check("both","removed",0);
        await Check("both","write",2);await Check("both","cancel",1);await Check("both","changed",3);
        Console.WriteLine("PASS: OpenRGB DRAM and board preflight, scoped writes, complete readback and partial failures");
    }
    static async Task PcSelfTest(byte[] descriptor,Device original){
        await GroupSelfTest(original);
        await PcLighting.SwitchSelfTest();
        var profile=new JsonObject();OpenRgbProfile.Configure(profile);
        if(profile["Detectors"]?["detectors"]?["Logitech G403 HERO"]?.GetValue<bool>()!=false||
            profile["Detectors"]?["detectors"]?["Sinowealth Keyboard"]?.GetValue<bool>()!=false||
            profile["Server"]?["default_host"]?.GetValue<string>()!="127.0.0.1"||
            !OpenRgbProfile.Arguments.Contains("--startminimized --server --server-host 127.0.0.1 --server-port 6742"))
            throw new Exception("OpenRGB tray / G HUB isolation");
        if(PcTarget(original,"all")||PcTarget(original with{Public=original.Public with{Type=5}},"all"))throw new Exception("Peripheral in PC group");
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
            if(!NativeTray(true,1,1,1,0)||NativeTray(true,1,1,2,0)||NativeTray(true,1,1,1,1)||
               NativeTray(false,1,1,1,0)||NativeTray(true,0,0,1,0)||NativeTray(true,2,1,1,0)||NativeTray(true,1,1,1,null))
                throw new Exception("Unsplit tray scope");
            foreach(var name in new[]{"FURYCTRL","LEDKeeper2","DCv2","OpenRGB"}){
                var known=TrayRelease(name)!.Value;
                if(!KnownRelease(name,known.File,_=>known.Hash)||KnownRelease(name,known.File,_=>"bad")||
                   KnownRelease(name,known.File+".exe",_=>known.Hash)||KnownRelease("x",known.File,_=>known.Hash))
                    throw new Exception("Controller release verification");
            }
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
    static async Task RoutingSelfTest(){
        if(!OpenRgbMachine.IsMsiMaintenance(@"C:\MSI\MSI Center\Updates\worker.exe")||
            !OpenRgbMachine.IsMsiMaintenance("MSISetup.exe")||!OpenRgbMachine.IsMsiMaintenance("unins000.exe")||
            !OpenRgbMachine.IsMsiMaintenance("firmware_update.exe")||OpenRgbMachine.IsMsiMaintenance("LEDKeeper2.exe")||
            OpenRgbMachine.IsMsiMaintenance("DCv2.exe"))throw new Exception("MSI updater handoff guard");
        if(!ShouldPrepare("dram","ready",true)||!ShouldPrepare("both","driver",true)||ShouldPrepare("board","ready",true)||
            !ShouldPrepare("board","failed",false)||ShouldPrepare("dram","reboot",true))
            throw new Exception("OpenRGB on-demand package preparation");
        var calls=new List<string>();
        const string color="#114477";
        Task<string> Record(string kind){
            calls.Add(kind);
            return Task.FromResult(kind);
        }
        foreach(var (native,open,code) in new[]{
            (MaintenanceJobs.MsiBoard,OpenRgbMachine.Board,"board"),
            (MaintenanceJobs.MsiRam,OpenRgbMachine.Ram,"memory"),
            (MaintenanceJobs.MsiBoth,OpenRgbMachine.Both,"board-memory")
        }){
            foreach(var kind in new[]{native,open}){
                calls.Clear();
                if(await Auto(kind,color,null,()=>{},Record)!=native||!calls.SequenceEqual([native]))
                    throw new Exception("MSI priority");
                foreach(var fault in new[]{"missing","elevated","absent","board-only","board-incomplete","unknown"}){
                    calls.Clear();
                    var result=await Auto(kind,color,null,()=>{},async k=>{
                        await Record(k);
                        return k==native?LightingSetup.ConfirmColor(k,color,fault):k;
                    });
                    if(!result.StartsWith(open)||!calls.SequenceEqual([native,open]))throw new Exception("Wrong fallback zone");
                }
            }
            if(!LightingSetup.ConfirmColor(native,color,code).StartsWith("MSI Center · "))throw new Exception("MSI summary");
        }
        if(Primary("rgb-pc",null)!=MaintenanceJobs.MsiBoth||Primary(OpenRgbMachine.Command,"case")!=OpenRgbMachine.Command||
            Primary(OpenRgbMachine.Command,"board")!=MaintenanceJobs.MsiBoard)
            throw new Exception("Legacy PC colour scope");
        calls.Clear();
        foreach(var (kind,hex) in new[]{("rgb-mouse",color),(MaintenanceJobs.MsiRam,"#xyz")})
            try{await Auto(kind,hex,null,()=>{},Record);throw new Exception("Invalid colour job");}
            catch(InvalidDataException){}
        if(calls.Count!=0)throw new Exception("Controller touched before validation");
        foreach(bool revoked in new[]{false,true}){
            calls.Clear();
            try{
                await Auto(MaintenanceJobs.MsiBoard,color,null,()=>{
                    if(revoked&&calls.Count>0)throw new OperationCanceledException();
                },async k=>{
                    await Record(k);
                    if(revoked)throw new IOException();
                    throw new OperationCanceledException();
                });
                throw new Exception("Cancellation ignored");
            }catch(OperationCanceledException){}
            if(calls.Count!=1)throw new Exception("Replay on revoked session");
        }
        try{
            await Auto("rgb-pc",color,null,()=>{},k=>throw new IOException(k));
            throw new Exception("Missing RGB failure");
        }catch(InvalidOperationException e)when(e.Message.Contains(MaintenanceJobs.MsiBoth)&&e.Message.Contains(OpenRgbMachine.Both)){}
        const string run=@"C:\Program Files\SignalRGB\SignalRgb.exe";
        if(RunImage(run+" --tray")!=run||RunImage("\""+run+"\" --tray")!=run||RunImage(run+".invalid")!=null||
            RunImage("\""+run)!=null||RunImage("\""+run+"\"bad")!=null||
            !StorePackage("KingstonTechnologyCompany.FURYCTRL_2.0.66.0_neutral__5myjd26we8sq4",FuryName,FuryPublisher)||
            StorePackage("KingstonTechnologyCompany.FURYCTRL_2.0.66.0_neutral__other",FuryName,FuryPublisher)||
            PauseStartup("MSIAfterburner",true)||PauseStartup("lghub",false)||PauseStartup("msiexec",true))
            throw new Exception("Startup handling out of scope");
        Console.WriteLine("PASS: MSI-first zone routing, selected fallback, cancellation, dual failure and startup scope");
    }
    internal static async Task SwitchSelfTest(){
        if(Alternative(MaintenanceJobs.MsiBoard)!=OpenRgbMachine.Board||Alternative(MaintenanceJobs.MsiRam)!=OpenRgbMachine.Ram||
           Alternative(MaintenanceJobs.MsiBoth)!=OpenRgbMachine.Both||Alternative("rgb-pc")!=OpenRgbMachine.Both||
           Alternative(OpenRgbMachine.Both)!=null||Alternative("rgb-setup-msi")!=null||Alternative("rgb-mouse")!=null)
            throw new Exception("MSI handoff changed target");
        await RoutingSelfTest();
        await CloseSelfTest();
        var actions=new List<string>();
        Task Record(string action){actions.Add(action);return Task.CompletedTask;}
        Task Run(bool open,bool active=false,bool blocked=false)=>Handoff(open,active,Record,
            pause=>Record(pause?"pause":"resume"),()=>{
                actions.Add("check");if(blocked)throw new InvalidOperationException();
            },()=>Record("server"));
        await Run(true);
        if(!actions.Contains("DCv2")||actions.Contains("lghub")||!actions.TakeLast(4).SequenceEqual(["pause","check","server","check"]))
            throw new Exception("OpenRGB before MSI stop");
        if(FuryApps.Any(app=>actions.Contains(app)||PauseStartup(app,true)))
            throw new Exception("OpenRGB must not close FURY CTRL or change its startup");
        if(global::F5.AgentInternal.MsiSettings.ZoneBlock(false,[ToggleState.Off])!=null||
            global::F5.AgentInternal.MsiSettings.ZoneBlock(true,[ToggleState.Off])!="zone-linked"||
            global::F5.AgentInternal.MsiSettings.ZoneBlock(false,[ToggleState.On])!="zone-linked"||
            global::F5.AgentInternal.MsiSettings.ZoneBlock(false,[])!="zone-unknown"||
            global::F5.AgentInternal.MsiSettings.ZoneBlock(false,[ToggleState.Off,ToggleState.Off])!="zone-unknown"||
            global::F5.AgentInternal.MsiSettings.ZoneBlock(false,[ToggleState.Indeterminate])!="zone-unknown")
            throw new Exception("Mystic Light single-zone isolation");
        int attempts=0;
        try{
            await Auto(MaintenanceJobs.MsiBoard,"#114477",null,()=>{},kind=>{
                attempts++;
                return Task.FromResult(LightingSetup.ConfirmColor(kind,"#114477","zone-linked"));
            });
            throw new Exception("Linked zones accepted");
        }catch(LightingSetup.LinkedZones) when(attempts==1){}
        CheckMemory(false,"board",true);
        CheckMemory(false,null,true);
        CheckMemory(true,"dram",false);
        foreach(var (open,zone) in new[]{(true,"board"),(true,"dram"),(false,"dram"),(false,"both")}){
            try{CheckMemory(open,zone,true);throw new Exception("Reserved memory was taken over");}
            catch(InvalidOperationException e) when(e.Message.Contains("FURY CTRL")){}
        }
        actions.Clear();await Run(true,true);
        if(actions.Contains("OpenRGB")||actions.Contains("server"))throw new Exception("Existing server restarted");
        actions.Clear();await Run(false,true);
        if(!actions.TakeLast(3).SequenceEqual(["OpenRGB","check","resume"])||actions.Contains("DCv2"))
            throw new Exception("MSI resumed before OpenRGB stopped");
        if(FuryApps.Any(app=>actions.Contains(app)||PauseStartup(app,false))||
           !actions.Contains("SignalRgb")||!PauseStartup("SignalRGB",false)||!PauseStartup("OpenRGB",false))
            throw new Exception("MSI must leave FURY CTRL intact and exclude global controllers");
        actions.Clear();
        try{await Run(true,blocked:true);throw new Exception("Unexpected handoff");}
        catch(InvalidOperationException){}
        if(actions.Contains("server"))throw new Exception("OpenRGB started with a conflict");
        actions.Clear();
        try{
            await Handoff(true,false,Record,_=>Record("pause"),()=>{
                if(actions.Contains("server"))throw new InvalidOperationException("MSI restarted");
            },()=>Record("server"));
            throw new Exception("MSI restart during OpenRGB startup was not detected");
        }catch(InvalidOperationException e)when(e.Message=="MSI restarted"){}
        Console.WriteLine("PASS: ordered MSI and OpenRGB handoff, tray reuse, failed stop and MSI restart");
    }
}
