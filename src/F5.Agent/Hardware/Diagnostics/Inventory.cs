using Defaults = F5.Shared.DeviceOpsDefaults.Agent.Inventory;
using System.Diagnostics;
using System.Text.Json;
using F5.Shared;

/// <summary>Читает локальные устройства и публикует только сведения, разрешённые для инвентаризации ПК.</summary>
static class Inventory {
    // Instance and container IDs stay local. Neither is part of Device or an error response.
    /// <summary>Локальная запись PnP с идентификаторами для сопоставления устройств.</summary>
    sealed record PnpDevice(string Class,string Name,string Status,string InstanceId,int? Problem=null,string? Container=null);
    /// <summary>Исключает пустые и зарезервированные идентификаторы общих контейнеров Windows.</summary>
    static Guid? Container(PnpDevice d)=>Guid.TryParse(d.Container,out var id)&&id!=Guid.Empty&&
        id!=new Guid("00000000-0000-0000-ffff-ffffffffffff")?id:null;
    /// <summary>Учитывает код неисправности и текстовое состояние устройства.</summary>
    static bool Fault(PnpDevice d)=>d.Problem is >0||d.Status.ToUpperInvariant() is "ERROR" or "DEGRADED";
    /// <summary>Возвращает контейнер только для исправной клавиатуры.</summary>
    static Guid? KeyboardContainer(PnpDevice d)=>d.Class.Equals("Keyboard",StringComparison.OrdinalIgnoreCase)&&!Fault(d)?Container(d):null;
    // Only the resolved product distinguishes this auxiliary collection from a real mouse.
    /// <summary>Оставляет публичное имя, класс и состояние, исключая вспомогательную мышь клавиатуры.</summary>
    static Device? Project(PnpDevice d,string label)=>PeripheralNames.KeyboardMouse(d.Class,d.InstanceId,label)
        ?null:new Device(d.Class,string.Concat(label.Take(Defaults.LabelLength)),d.Status);
    /// <summary>Отфильтровывает неактивные аудиовыходы и вспомогательные HID-интерфейсы.</summary>
    static IEnumerable<PnpDevice> Visible(IEnumerable<PnpDevice> source,Func<string,bool> activeAudio){
        var present=source.Where(d=>d.Problem is not (24 or 45)&&!PeripheralNames.AuxiliaryHid(d.Class,d.InstanceId)&&
            (d.Class.Equals("AudioEndpoint",StringComparison.OrdinalIgnoreCase)?activeAudio(d.InstanceId):
                PeripheralLinks.Physical(d.InstanceId,d.Name))).ToArray();
        // A single USB device can have many extra HID collections. Only group by
        // the Windows device container, never by a product name or VID/PID.
        var represented=present.Where(d=>!d.Class.Equals("HIDClass",StringComparison.OrdinalIgnoreCase)||Fault(d))
            .Select(Container).OfType<Guid>().ToHashSet();
        // Match Service's representative independently of enumeration order. Keep
        // an interface reporting a fault visible with its own name and status.
        var keyboards=present.Where(d=>KeyboardContainer(d)!=null)
            .GroupBy(d=>KeyboardContainer(d)!.Value)
            .ToDictionary(g=>g.Key,g=>g.OrderBy(d=>d.Problem!=0).ThenBy(d=>d.InstanceId,StringComparer.OrdinalIgnoreCase).First());
        foreach(var d in present){
            if(KeyboardContainer(d) is Guid device){
                if(!keyboards.TryGetValue(device,out var primary)||!ReferenceEquals(primary,d))continue;
                keyboards.Remove(device);
            }
            if(d.Class.Equals("HIDClass",StringComparison.OrdinalIgnoreCase)&&!Fault(d)&&
                Container(d) is Guid id&&!represented.Add(id))continue;
            yield return d;
        }
    }
    /// <summary>Включает отпечаток только для единственной исправной ELF после повторного чтения контейнера тем же способом, что у службы.</summary>
    static string? ElfInstance(IEnumerable<(PnpDevice Local, Device? Public)> rows, Func<string, Guid?> readContainer){
        var keys=rows.Where(r=>r.Local.Class.Equals("Keyboard",StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        if(keys.Length!=1||keys[0].Public is not {Status:"OK",Name:PeripheralNames.ElfModel or PeripheralNames.ElfCandidate})
            return null;
        var key=keys[0].Local;
        if(Fault(key)||readContainer(key.InstanceId) is not {} actual||Container(key) is {} prior&&actual!=prior)
            return null;
        return PeripheralNames.ElfStamp(key.InstanceId,actual);
    }
    /// <summary>Проверяет видимые устройства по искусственным данным PnP.</summary>
    internal static void SelfTest(){
        KeyboardContainerSelfTest();
        var auxiliary=new PnpDevice("Mouse","HID-compliant mouse","OK",@"HID\VID_258A&PID_0049&MI_01&COL02\A");
        if(Project(auxiliary,"Gaming Keyboard")!=null||Project(auxiliary,"2.4G Wireless Receiver")==null||
           Project(auxiliary with{Class="Keyboard"},"Gaming Keyboard")==null||
           Project(auxiliary with{InstanceId=@"HID\VID_046D&PID_C08F&MI_00\A"},"Logitech G403 HERO")==null)
            throw new Exception("Mouse inventory after HID product resolution");
        const string a="11111111-2222-3333-4444-555555555555",b="11111111-2222-3333-4444-666666666666";
        var key=new PnpDevice("Keyboard","Gaming Keyboard","OK",@"USB\VID_258A&PID_010C&MI_00\A",0,a);
        var hid=key with{Class="HIDClass",InstanceId=@"USB\VID_258A&PID_010C&MI_01\A"};
        var custom=hid with{Container=b,InstanceId=@"USB\VID_258A&PID_010C&MI_00\B"};
        var fault=hid with{Problem=43,Status="Error"};
        var speakers=new PnpDevice("AudioEndpoint","USB Audio","OK",@"SWD\MMDEVAPI\active");
        var actual=Visible([hid,key,custom,custom with{InstanceId=custom.InstanceId+"2"},fault,
            key with{Container=b,Problem=45},key with{Problem=24},key with{InstanceId=@"ROOT\RDP_KBD\0"},
            hid with{Name="Logitech Virtual HID",Container=null},speakers,speakers with{InstanceId=@"SWD\MMDEVAPI\gone"}],
            id=>id==speakers.InstanceId).ToArray();
        if(!actual.SequenceEqual([key,custom,fault,speakers]))throw new Exception("Peripheral inventory visibility");
        Console.WriteLine("PASS: present peripherals, HID containers, active audio and hardware faults");
    }
    /// <summary>Исключает смешивание отдельных устройств и интерфейсов одной клавиатуры.</summary>
    static void KeyboardContainerSelfTest(){
        const string a="11111111-2222-3333-4444-555555555555",b="11111111-2222-3333-4444-666666666666";
        var primary=new PnpDevice("Keyboard","Gaming Keyboard","OK",@"USB\VID_258A&PID_010C&MI_00\A",0,a);
        var alias=primary with{Class="keyboard",InstanceId=@"USB\VID_258A&PID_010C&MI_02\A",Name="Secondary"};
        var other=primary with{Container=b,InstanceId=@"USB\VID_258A&PID_010C&MI_00\B"};
        var mouse=alias with{Class="Mouse",InstanceId=@"USB\VID_258A&PID_010C&MI_03\A"};
        var auxiliary=primary with{InstanceId=@"USB\VID_258A&PID_010C&MI_01\A"};
        var fault=alias with{Status="Error",Problem=43};
        static PnpDevice[] View(params PnpDevice[] rows)=>Visible(rows,_=>false).ToArray();
        if(!View(alias,auxiliary,primary,other,mouse).SequenceEqual([primary,other,mouse])||
           !View(primary,alias).SequenceEqual([primary])||
           !View(primary with{Problem=null},alias).SequenceEqual([alias])||
           !View(primary,fault).SequenceEqual([primary,fault])||
           !View(primary with{Problem=45},alias).SequenceEqual([alias]))throw new Exception("Keyboard container selection");
        foreach(var unknown in new[]{null,"invalid",Guid.Empty.ToString(),"00000000-0000-0000-ffff-ffffffffffff"})
            if(View(primary with{Container=unknown},alias with{Container=unknown}).Length!=2)
                throw new Exception("Unconfirmed keyboard group");
        var elf=primary with{InstanceId=@"HID\VID_258A&PID_0049&MI_00\7&1234&0&0000"};
        var label=Project(elf,PeripheralNames.ElfCandidate);
        var stamp=PeripheralNames.ElfStamp(elf.InstanceId,Guid.Parse(a));
        if(stamp==null||ElfInstance([(elf,label)],_=>Guid.Parse(a))!=stamp||
            ElfInstance([(elf,Project(elf,PeripheralNames.ElfModel))],_=>Guid.Parse(a))!=stamp||
            ElfInstance([(elf,label)],_=>Guid.Parse(b))!=null||ElfInstance([(elf,label)],_=>null)!=null||
            ElfInstance([(elf,label),(other,Project(other,other.Name))],_=>Guid.Parse(a))!=null||
            ElfInstance([(elf with{Problem=43},label)],_=>Guid.Parse(a))!=null||
            ElfInstance([(elf,Project(elf,"Gaming Keyboard"))],_=>Guid.Parse(a))!=null)
            throw new Exception("ELF inventory evidence");
    }
    /// <summary>Возвращает снимок станции или явное состояние ошибки инвентаризации.</summary>
    public static async Task<Snapshot> Read(CancellationToken token=default){
        token.ThrowIfCancellationRequested();
        DisplayMode[]? displays=null;
        try{displays=DisplayInventory.Read();}catch{}
        var at=DateTimeOffset.UtcNow;
        var versions=await Task.Run(MinecraftVersions.Installed,token);
        try{
            var script = $$$"""
                [Console]::OutputEncoding=[Text.Encoding]::UTF8
                $ErrorActionPreference='Stop'
                $items=@(Get-PnpDevice -PresentOnly |
                    Where-Object { $_.Class -in @('Keyboard','Mouse','AudioEndpoint','MEDIA','HIDClass','Monitor','Display') } |
                    Select-Object -First {{{Defaults.DeviceLimit}}} @{n='Class';e={[string]$_.Class}},@{n='Name';e={[string]$_.FriendlyName}},@{n='Status';e={[string]$_.Status}},@{n='InstanceId';e={[string]$_.InstanceId}},@{n='Problem';e={[int]$_.ConfigManagerErrorCode}},@{n='Container';e={$null}})
                $ids=@($items | Where-Object { $_.Class -in @('Keyboard','Mouse','HIDClass','MEDIA','AudioEndpoint') } | ForEach-Object { $_.InstanceId })
                if($ids.Count){
                    $containers=@{}
                    try {
                        Get-PnpDeviceProperty -InstanceId $ids -KeyName 'DEVPKEY_Device_ContainerId' -ErrorAction SilentlyContinue |
                            ForEach-Object { $containers[$_.InstanceId]=[string]$_.Data }
                    } catch {}
                    foreach($item in $items){$item.Container=$containers[$item.InstanceId]}
                }
                ConvertTo-Json -InputObject $items -Compress
                """;
            var start=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"WindowsPowerShell","v1.0","powershell.exe")){
                UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,
                StandardOutputEncoding=System.Text.Encoding.UTF8,StandardErrorEncoding=System.Text.Encoding.UTF8
            };
            foreach(var arg in new[]{"-NoLogo","-NoProfile","-NonInteractive","-Command",script})start.ArgumentList.Add(arg);
            token.ThrowIfCancellationRequested();
            using var p=Process.Start(start)??throw new IOException();
            var stdout=p.StandardOutput.ReadToEndAsync();
            var stderr=p.StandardError.ReadToEndAsync();
            using var cts=new CancellationTokenSource(TimeSpan.FromSeconds(Defaults.TimeoutSeconds));
            try{await p.WaitForExitAsync(cts.Token).ConfigureAwait(false);}catch(OperationCanceledException){p.Kill(true);throw new TimeoutException();}
            var output=await stdout;
            await stderr;
            if(p.ExitCode!=0)throw new IOException();
            token.ThrowIfCancellationRequested();
            var items=JsonSerializer.Deserialize<PnpDevice[]>(output)??[];
            // HID firmware and composite USB parents may respond slowly. Do not block the Avalonia dispatcher.
            var (devices,elfInstance)=await Task.Run(()=>{
                var outputs=PeripheralLinks.HeadsetOutputs();
                var rows=Visible(items.Take(Defaults.DeviceLimit),PeripheralLinks.ActiveAudioEndpoint)
                    .OrderByDescending(d=>PeripheralLinks.IsHeadsetOutput(outputs,d.InstanceId))
                    .Select(d=>{
                        token.ThrowIfCancellationRequested();
                        var label=PeripheralNames.Resolve(d.Class,d.InstanceId,d.Name);
                        if(PeripheralLinks.IsHeadsetOutput(outputs,d.InstanceId))label=PeripheralLinks.HeadsetLabel+label;
                        return (Local:d,Public:Project(d,label));
                    }).ToArray();
                var stamp=items.Length<Defaults.DeviceLimit?ElfInstance(rows,PeripheralNames.ContainerId):null;
                return (rows.Select(r=>r.Public).OfType<Device>().ToArray(),stamp);
            },token);
            return new(Environment.MachineName,Environment.OSVersion.VersionString,devices,null,Displays:displays,InventoryAt:at,MinecraftVersions:versions,ElfInstance:elfInstance);
        }catch(OperationCanceledException) when(token.IsCancellationRequested){throw;}
        catch(Exception e){
            var reason=e is TimeoutException?$"Инвентаризация превысила {Defaults.TimeoutSeconds} секунд":"Не удалось получить устройства Windows ("+e.GetType().Name+")";
            return new(Environment.MachineName,Environment.OSVersion.VersionString,[],reason,Displays:displays,InventoryAt:at,MinecraftVersions:versions);
        }
    }
}
