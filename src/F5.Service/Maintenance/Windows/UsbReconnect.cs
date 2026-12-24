using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using F5.Shared;

// Only a local, single-purpose USB function may be removed. Never target its
// composite parent, USB hub, driver package, or any identifier sent by a client.
internal static class UsbReconnect {
    const string Headset=CommandId.UsbReconnectHeadset,Mouse=CommandId.UsbReconnectMouse,Keyboard=CommandId.UsbReconnectKeyboard;
    const int Limit=3;
    static readonly Regex UsbId=new(@"\AUSB\\VID_[0-9A-F]{4}&PID_[0-9A-F]{4}(?:&MI_[0-9A-F]{2})?\\[A-Z0-9_.&-]{1,150}\z",RegexOptions.CultureInvariant);
    sealed record Node(string Id,string Class,string Service,string[] Compatible,bool Ok,string Model="");
    sealed record Target(string Id,string Parent,string Driver,string[] Children,bool Ready);
    [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern uint CM_Locate_DevNodeW(out uint device,string id,uint flags);
    [DllImport("cfgmgr32.dll",ExactSpelling=true)]
    static extern uint CM_Get_Parent(out uint parent,uint node,uint flags);
    [DllImport("cfgmgr32.dll",ExactSpelling=true)]
    static extern uint CM_Get_Child(out uint child,uint node,uint flags);
    [DllImport("cfgmgr32.dll",ExactSpelling=true)]
    static extern uint CM_Get_Sibling(out uint next,uint node,uint flags);
    [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern uint CM_Get_Device_IDW(uint node,StringBuilder id,uint length,uint flags);
    static string Id(uint node){
        var buf=new StringBuilder(512);
        return CM_Get_Device_IDW(node,buf,512,0)==0?buf.ToString().ToUpperInvariant():"";
    }
    static string Label(string kind)=>kind switch{Headset=>"Гарнитура",Keyboard=>"Клавиатура",Mouse=>"Мышь",_=>throw new ArgumentException()};
    static bool Eligible(string kind,Node n,Node parent,Node[] children,bool audio){
        if(!UsbId.IsMatch(n.Id)||parent.Class!="USB"||!parent.Ok||
           !(parent.Service is "USBHUB" or "USBHUB3"&&parent.Id.StartsWith(@"USB\",StringComparison.Ordinal)||
             parent.Service=="USBCCGP"&&UsbId.IsMatch(parent.Id)&&n.Id.Contains("&MI_")&&
             n.Id.Split('&')[1]==parent.Id.Split('&')[1].Split('\\')[0]&&n.Id.Split('&')[0]==parent.Id.Split('&')[0]))return false;
        if(kind==Headset)return audio&&n is {Class:"MEDIA",Service:"USBAUDIO" or "USBAUDIO2"}&&
            n.Compatible.Contains(@"USB\CLASS_01")&&children.Length is >0 and <=8&&
            children.All(c=>c.Class=="AUDIOENDPOINT"&&c.Id.StartsWith(@"SWD\MMDEVAPI\",StringComparison.Ordinal));
        // Combo keyboards and gaming mice can also expose synthetic controls
        // for macros. Select only the dedicated boot-protocol input function.
        if(n is not {Class:"HIDCLASS",Service:"HIDUSB"}||children is not [var hid]||
           n.Id.StartsWith(@"USB\VID_3554&PID_FA09",StringComparison.Ordinal)||
           Regex.IsMatch(n.Model,@"RECEIVER|DONGLE|ПРИ[ЕЁ]МНИК",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant)||
           !hid.Id.StartsWith(@"HID\"+n.Id.Split('\\')[1]+@"\",StringComparison.Ordinal))return false;
        return kind switch{
            Mouse=>n.Compatible.Contains(@"USB\CLASS_03&SUBCLASS_01&PROT_02")&&hid is {Class:"MOUSE",Service:"MOUHID"},
            Keyboard=>n.Compatible.Contains(@"USB\CLASS_03&SUBCLASS_01&PROT_01")&&hid is {Class:"KEYBOARD",Service:"KBDHID"},
            _=>false
        };
    }
    static Target[] Discover(string kind){
        var rows=new Dictionary<string,Node>(StringComparer.Ordinal);
        using var query=new ManagementObjectSearcher(@"root\CIMV2",
            "SELECT PNPDeviceID,PNPClass,Service,CompatibleID,ConfigManagerErrorCode FROM Win32_PnPEntity WHERE Present=TRUE AND "+
            "(PNPClass='USB' OR PNPClass='Mouse' OR PNPClass='Keyboard' OR PNPClass='Media' OR PNPClass='AudioEndpoint' OR PNPClass='HIDClass')");
        query.Options.Timeout=TimeSpan.FromSeconds(6);
        using var list=query.Get();
        foreach(ManagementObject item in list)using(item){
            string Read(string key)=>(item[key] as string??"").ToUpperInvariant();
            var id=Read("PNPDeviceID");
            if(id.Length is 0 or >512||rows.Count>=1024)throw new InvalidDataException();
            var compatible=(item["CompatibleID"] as string[]??[]).Select(s=>s.ToUpperInvariant()).ToArray();
            var model=Read("Service")=="HIDUSB"&&UsbId.IsMatch(id)?PeripheralNames.Resolve("HIDClass",id,""):"";
            rows.Add(id,new(id,Read("PNPClass"),Read("Service"),compatible,item["ConfigManagerErrorCode"] is uint code&&code==0,model));
        }
        var audio=kind==Headset?PeripheralLinks.UsbHeadsetInterfaces():null;
        var result=new List<Target>();
        foreach(var n in rows.Values.Where(n=>n.Class is "HIDCLASS" or "MEDIA"&&UsbId.IsMatch(n.Id))){
            if(CM_Locate_DevNodeW(out var handle,n.Id,0)!=0||CM_Get_Parent(out var p,handle,0)!=0||
               !rows.TryGetValue(Id(p),out var parent))continue;
            var children=new List<Node>();
            var status=CM_Get_Child(out var child,handle,0);
            while(status==0&&children.Count<9){
                if(!rows.TryGetValue(Id(child),out var node))break;
                children.Add(node);
                status=CM_Get_Sibling(out var next,child,0);
                child=next;
            }
            // CR_NO_SUCH_DEVNODE denotes the end of the sibling list.
            if(status!=0x0d||!Eligible(kind,n,parent,children.ToArray(),audio?.Contains(n.Id)==true))continue;
            result.Add(new(n.Id,parent.Id,n.Service,children.Select(x=>x.Id).Order().ToArray(),n.Ok&&children.All(x=>x.Ok)));
        }
        return result.OrderBy(t=>t.Id,StringComparer.Ordinal).ToArray();
    }
    // Windows may recreate the two software audio endpoints with fresh GUIDs.
    // Retain the exact USB function, parent, driver and multiset of endpoint roles.
    // A changed HID instance or any unrecognised child still fails the check.
    static string AudioRole(string id){
        const string playback=@"SWD\MMDEVAPI\{0.0.0.00000000}.",recording=@"SWD\MMDEVAPI\{0.0.1.00000000}.";
        if(id.Length==playback.Length+38&&Guid.TryParseExact(id.AsSpan(playback.Length),"B",out _)){
            if(id.StartsWith(playback,StringComparison.Ordinal))return playback;
            if(id.StartsWith(recording,StringComparison.Ordinal))return recording;
        }
        return id;
    }
    static bool Same(Target a,Target b)=>a.Id==b.Id&&a.Parent==b.Parent&&a.Driver==b.Driver&&
        (a.Children.SequenceEqual(b.Children)||a.Driver is "USBAUDIO" or "USBAUDIO2"&&
         a.Children.Select(AudioRole).Order().SequenceEqual(b.Children.Select(AudioRole).Order()));
    static async Task<int> Pnp(params string[] args){
        var start=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"pnputil.exe")){
            UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Environment.SystemDirectory,
            RedirectStandardOutput=true,RedirectStandardError=true
        };
        foreach(var arg in args)start.ArgumentList.Add(arg);
        using var process=Process.Start(start)??throw new IOException();
        var drain=Task.WhenAll(process.StandardOutput.BaseStream.CopyToAsync(Stream.Null),process.StandardError.BaseStream.CopyToAsync(Stream.Null));
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(25));
        try{
            await process.WaitForExitAsync(limit.Token);
            await drain.WaitAsync(limit.Token);
            return process.ExitCode;
        }catch(OperationCanceledException){
            if(!process.HasExited)process.Kill();
            throw new TimeoutException();
        }
    }
    // Once removal starts, cancellation, callback failure or a nonzero exit must
    // not suppress rediscovery. Only the next device may be cancelled.
    static async Task<bool> Cycle(Target t,Func<string[],Task<int>> invoke,Func<Task<bool>> returned){
        int removed,scan;
        try{removed=await invoke(["/remove-device",t.Id]);}
        finally{scan=await invoke(["/scan-devices","/instanceid",t.Parent]);}
        var ready=await returned();
        return removed==0&&scan==0&&ready;
    }
    internal static async Task<JobResult> Run(Job job,Action<string> progress,CancellationToken cancel){
        if(!MaintenanceJobs.UsbReconnect(job.Kind)||job.Origin!=F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin||job.Color!=null||
           job.Created<DateTimeOffset.UtcNow.AddMinutes(-2)||job.Created>DateTimeOffset.UtcNow.AddMinutes(2))
            return new("declined","Для переподключения USB нужна свежая подтверждённая команда из панели.");
        if(!OperatingSystem.IsWindowsVersionAtLeast(10,0,19041))return new("declined","Требуется Windows 10 версии 2004 или новее.");
        var kind=job.Kind;
        var label=Label(kind);
        int done=0;
        try{
            if(job.CancelRequested||cancel.IsCancellationRequested)return new("cancelled","Действие отменено до отключения USB.");
            progress(label+" · поиск отдельных USB-интерфейсов");
            var targets=Discover(kind);
            if(targets.Length==0)return new("declined",label+" · подходящий USB-интерфейс не найден. Проверьте подключение и тип устройства.");
            if(targets.Length>Limit)return new("declined",label+" · найдено больше трёх устройств. Требуется проверка на ПК.");
            foreach(var target in targets){
                var current=Discover(kind);
                if(current.Length!=targets.Length||!targets.Zip(current).All(pair=>Same(pair.First,pair.Second)))
                    return new("failed",label+" · состав устройств изменился. Дальнейшее отключение отменено.");
                if(cancel.IsCancellationRequested)return new("cancelled",$"{label} · переподключено {done} из {targets.Length}. Остальные устройства не затронуты.");
                progress($"{label} · переподключение {done+1} из {targets.Length}");
                async Task<bool> Returned(){
                    // AudioEndpointBuilder publishes playback and recording after USB PnP returns.
                    var waiting=Stopwatch.StartNew();
                    while(waiting.Elapsed<TimeSpan.FromSeconds(kind==Headset?32:12)){
                        await Task.Delay(650);
                        try{
                            if(Discover(kind).Any(other=>other.Ready&&Same(other,target)))return true;
                        }catch(IOException) when(kind==Headset){ /* MMDevices is being rebuilt */ }
                    }
                    return false;
                }
                if(!await Cycle(target,Pnp,Returned))
                    return new("failed",$"{label} · переподключено {done} из {targets.Length}. Windows не подтвердила переподключение следующего устройства. Проверьте его на ПК.");
                done++;
            }
            return new("completed",$"{label} · переподключено {done} из {targets.Length}. Windows повторно обнаружила те же интерфейсы без ошибок PnP.");
        }catch(Exception e) when(e is not OutOfMemoryException){
            return new("failed",$"{label} · переподключение не подтверждено. Проверено устройств: {done}. Проверьте диспетчер устройств на ПК.");
        }
    }
    internal static void SelfTest(){
        var usb=new Node(@"USB\VID_1234&PID_5678&MI_00\6&1111&0&0000","HIDCLASS","HIDUSB",[@"USB\CLASS_03&SUBCLASS_01&PROT_02"],true);
        var parent=new Node(@"USB\VID_1234&PID_5678\ABC","USB","USBCCGP",[],true);
        var mouse=new Node(@"HID\VID_1234&PID_5678&MI_00\XYZ","MOUSE","MOUHID",[],true);
        var audio=usb with{Class="MEDIA",Service="USBAUDIO",Compatible=[@"USB\CLASS_01"]};
        var endpoint=new Node(@"SWD\MMDEVAPI\{test}","AUDIOENDPOINT","",[],true);
        var keyboard=usb with{Compatible=[@"USB\CLASS_03&SUBCLASS_01&PROT_01"],Model="Gaming Keyboard"};
        var key=mouse with{Class="KEYBOARD",Service="KBDHID"};
        if(!Eligible(Keyboard,keyboard,parent,[key],false)||Eligible(Keyboard,keyboard with{Model="2.4G Wireless Receiver"},parent,[key],false)||
           !Eligible(Mouse,usb,parent,[mouse],false)||Eligible(Keyboard,usb,parent,[mouse],false)||
           Eligible(Mouse,usb,parent,[mouse,endpoint],false)||Eligible(Mouse,usb with{Service="USBSTOR"},parent,[mouse],false)||
           Eligible(Mouse,usb with{Class="NET"},parent,[mouse],false)||Eligible(Mouse,usb with{Id="*"},parent,[mouse],false)||
           Eligible(Mouse,usb,parent with{Service="BTHUSB"},[mouse],false)||Eligible(Mouse,parent,parent,[mouse],false)||
           !Eligible(Headset,audio,parent,[endpoint],true)||Eligible(Headset,audio,parent,[endpoint],false)||
           Eligible(Headset,audio,parent,[mouse],true))throw new Exception("USB device scope");
        var t=new Target(usb.Id,parent.Id,usb.Service,[mouse.Id],true);
        const string render=@"SWD\MMDEVAPI\{0.0.0.00000000}.",capture=@"SWD\MMDEVAPI\{0.0.1.00000000}.";
        string Old(string role)=>role+"{11111111-1111-1111-1111-111111111111}";
        string New(string role)=>role+"{22222222-2222-2222-2222-222222222222}";
        var headset=t with{Driver="USBAUDIO",Children=[Old(render),Old(capture)]};
        if(!Same(headset,headset with{Children=[New(render),New(capture)]})||
           Same(headset,headset with{Children=[New(render),Old(render)]})||
           Same(headset,headset with{Children=[New(render)]})||
           Same(headset,headset with{Id="changed"})||Same(t,t with{Children=[mouse.Id+"2"]}))
            throw new Exception("Rebuilt audio endpoint roles and physical USB identity");
        var calls=new List<string>();
        Task<int> Invoke(string[] argv){calls.Add(string.Join(" ",argv));return Task.FromResult(0);}
        if(!Cycle(t,Invoke,()=>Task.FromResult(true)).GetAwaiter().GetResult()||
           !calls.SequenceEqual(["/remove-device "+usb.Id,"/scan-devices /instanceid "+parent.Id])||
           Cycle(t,Invoke,()=>Task.FromResult(false)).GetAwaiter().GetResult()||Same(t,t with{Parent="changed"}))
            throw new Exception("USB return identity");
        calls.Clear();
        try{Cycle(t,args=>args[0]=="/remove-device"?throw new IOException():Invoke(args),()=>Task.FromResult(false)).GetAwaiter().GetResult();throw new Exception("Removal error lost");}
        catch(IOException){}
        if(calls.Count!=1||!calls[0].StartsWith("/scan-devices ",StringComparison.Ordinal))throw new Exception("Rescan omitted");
        Console.WriteLine("PASS: USB function scope, identity, no driver removal and mandatory rediscovery");
    }
}
