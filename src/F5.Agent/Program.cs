using System.Diagnostics;
using System.Text.Json;
using F5.Shared;
record Settings(string Server,string Id,string Token,string? TlsPin=null);
record LocalSoftware(PcSoftware? Sample,SoftwareAssessment[]? Assessments=null);
static class Inventory {
    // Instance and container IDs stay local. Neither is part of Device or an error response.
    sealed record PnpDevice(string Class,string Name,string Status,string InstanceId,int? Problem=null,string? Container=null);
    static Guid? Container(PnpDevice d)=>Guid.TryParse(d.Container,out var id)&&id!=Guid.Empty&&
        id!=new Guid("00000000-0000-0000-ffff-ffffffffffff")?id:null;
    static bool Fault(PnpDevice d)=>d.Problem is >0||d.Status.ToUpperInvariant() is "ERROR" or "DEGRADED";
    static IEnumerable<PnpDevice> Visible(IEnumerable<PnpDevice> source,Func<string,bool> activeAudio){
        var present=source.Where(d=>d.Problem is not (24 or 45)&&!PeripheralNames.AuxiliaryHid(d.Class,d.InstanceId)&&
            (d.Class.Equals("AudioEndpoint",StringComparison.OrdinalIgnoreCase)?activeAudio(d.InstanceId):
                PeripheralLinks.Physical(d.InstanceId,d.Name))).ToArray();
        // A single USB device can have many extra HID collections. Only group by
        // the Windows device container, never by a product name or VID/PID.
        var represented=present.Where(d=>!d.Class.Equals("HIDClass",StringComparison.OrdinalIgnoreCase)||Fault(d))
            .Select(Container).OfType<Guid>().ToHashSet();
        foreach(var d in present){
            if(d.Class.Equals("HIDClass",StringComparison.OrdinalIgnoreCase)&&!Fault(d)&&
                Container(d) is Guid id&&!represented.Add(id))continue;
            yield return d;
        }
    }
    internal static void SelfTest(){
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
    public static async Task<Snapshot> Read(CancellationToken token=default){
        token.ThrowIfCancellationRequested();
        DisplayMode[]? displays=null;
        try{displays=DisplayInventory.Read();}catch{}
        var at=DateTimeOffset.UtcNow;
        try{
            const string script="""
                [Console]::OutputEncoding=[Text.Encoding]::UTF8
                $ErrorActionPreference='Stop'
                $items=@(Get-PnpDevice -PresentOnly |
                    Where-Object { $_.Class -in @('Keyboard','Mouse','AudioEndpoint','MEDIA','HIDClass','Monitor','Display') } |
                    Select-Object -First 500 @{n='Class';e={[string]$_.Class}},@{n='Name';e={[string]$_.FriendlyName}},@{n='Status';e={[string]$_.Status}},@{n='InstanceId';e={[string]$_.InstanceId}},@{n='Problem';e={[int]$_.ConfigManagerErrorCode}},@{n='Container';e={$null}})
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
            using var cts=new CancellationTokenSource(TimeSpan.FromSeconds(20));
            try{await p.WaitForExitAsync(cts.Token).ConfigureAwait(false);}catch(OperationCanceledException){p.Kill(true);throw new TimeoutException();}
            var output=await stdout;
            await stderr;
            if(p.ExitCode!=0)throw new IOException();
            token.ThrowIfCancellationRequested();
            var items=JsonSerializer.Deserialize<PnpDevice[]>(output)??[];
            // HID firmware and composite USB parents may respond slowly. Do not block the Avalonia dispatcher.
            var devices=await Task.Run(()=>{
                var outputs=PeripheralLinks.HeadsetOutputs();
                return Visible(items.Take(500),PeripheralLinks.ActiveAudioEndpoint)
                    .OrderByDescending(d=>PeripheralLinks.IsHeadsetOutput(outputs,d.InstanceId))
                    .Select(d=>{
                        token.ThrowIfCancellationRequested();
                        var label=PeripheralNames.Resolve(d.Class,d.InstanceId,d.Name);
                        if(PeripheralLinks.IsHeadsetOutput(outputs,d.InstanceId))label=PeripheralLinks.HeadsetLabel+label;
                        return new Device(d.Class,string.Concat(label.Take(512)),d.Status);
                    }).ToArray();
            },token);
            return new(Environment.MachineName,Environment.OSVersion.VersionString,devices,null,Displays:displays,InventoryAt:at);
        }catch(OperationCanceledException) when(token.IsCancellationRequested){throw;}
        catch(Exception e){
            var reason=e is TimeoutException?"Инвентаризация превысила 20 секунд":"Не удалось получить устройства Windows ("+e.GetType().Name+")";
            return new(Environment.MachineName,Environment.OSVersion.VersionString,[],reason,Displays:displays,InventoryAt:at);
        }
    }
}
