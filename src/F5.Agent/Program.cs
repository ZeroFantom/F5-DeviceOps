using System.Diagnostics;
using System.Text.Json;
using F5.Shared;
record Settings(string Server,string Id,string Token,string? TlsPin=null);
record LocalSoftware(PcSoftware? Sample,SoftwareAssessment[]? Assessments=null);
static class Inventory {
    // The local instance ID is only used to read descriptors. It is never part of a Device or an error response.
    sealed record PnpDevice(string Class,string Name,string Status,string InstanceId);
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
                    Select-Object -First 500 @{n='Class';e={[string]$_.Class}},@{n='Name';e={[string]$_.FriendlyName}},@{n='Status';e={[string]$_.Status}},@{n='InstanceId';e={[string]$_.InstanceId}})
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
                return items.Take(500).Where(d=>!PeripheralNames.AuxiliaryHid(d.Class,d.InstanceId)&&
                    (d.Class is not ("Keyboard" or "Mouse")||PeripheralLinks.Physical(d.InstanceId,d.Name)))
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
