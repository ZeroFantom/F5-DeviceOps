using System.Diagnostics;
using System.Text.Json;
using F5.Shared;
record Settings(string Server,string Id,string Token,string? TlsPin=null);
record LocalSoftware(PcSoftware? Sample,SoftwareAssessment[]? Assessments=null);
static class Inventory {
    public static async Task<Snapshot> Read(){DisplayMode[]? displays=null;try{displays=DisplayInventory.Read();}catch{}var at=DateTimeOffset.UtcNow;try{
        using var p=new Process{StartInfo=new ProcessStartInfo("powershell.exe","-NoLogo -NoProfile -NonInteractive -Command \"[Console]::OutputEncoding=[Text.Encoding]::UTF8; $ErrorActionPreference='Stop'; @(Get-PnpDevice -PresentOnly | Where-Object { $_.Class -in @('Keyboard','Mouse','AudioEndpoint','MEDIA','HIDClass','Monitor','Display') } | Select-Object @{n='Class';e={[string]$_.Class}},@{n='Name';e={[string]$_.FriendlyName}},@{n='Status';e={[string]$_.Status}}) | ConvertTo-Json -AsArray -Compress\""){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=System.Text.Encoding.UTF8,StandardErrorEncoding=System.Text.Encoding.UTF8}};
        // Windows PowerShell 5.1 does not implement -AsArray; serialize the array using -InputObject instead.
        p.StartInfo.Arguments=p.StartInfo.Arguments.Replace("@(Get-PnpDevice","$items=@(Get-PnpDevice").Replace(") | ConvertTo-Json -AsArray -Compress", "); ConvertTo-Json -InputObject $items -Compress");
        p.Start();var stdout=p.StandardOutput.ReadToEndAsync();var stderr=p.StandardError.ReadToEndAsync();using var cts=new CancellationTokenSource(TimeSpan.FromSeconds(20));try{await p.WaitForExitAsync(cts.Token);}catch(OperationCanceledException){p.Kill(true);throw new TimeoutException("Инвентаризация превысила 20 секунд");}var output=await stdout;var err=await stderr;if(p.ExitCode!=0)throw new Exception("Get-PnpDevice: "+err.Trim());var devices=JsonSerializer.Deserialize<Device[]>(output)??[];return new(Environment.MachineName,Environment.OSVersion.VersionString,devices.Take(500).ToArray(),null,Displays:displays,InventoryAt:at);
    }catch(Exception e){return new(Environment.MachineName,Environment.OSVersion.VersionString,[],e.Message,Displays:displays,InventoryAt:at);}}
}
