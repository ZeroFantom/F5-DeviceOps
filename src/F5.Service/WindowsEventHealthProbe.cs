using System.Diagnostics;
using System.Text;
using System.Text.Json;
using F5.Shared;

// Read only; only counts and timestamps leave the station. No message bodies or user data.
internal static class WindowsEventHealthProbe {
    internal const string Script="""
$ErrorActionPreference='Stop'
[Console]::OutputEncoding=[Text.Encoding]::UTF8
$now=[DateTimeOffset]::UtcNow
$cut=$now.UtcDateTime.AddDays(-7)
$day=$now.UtcDateTime.AddDays(-1)
$oldest=$null
try{
    $e=Get-WinEvent -LogName System -Oldest -MaxEvents 1
    if($e.TimeCreated){$oldest=$e.TimeCreated.ToUniversalTime().ToString('o')}
}catch{}
$filters=@(
    @{key='whea';providers=@('Microsoft-Windows-WHEA-Logger');ids=@(1,17,18,19,20,46,47)},
    @{key='display';providers=@('Display');ids=@(4101)},
    @{key='storage';providers=@('disk');ids=@(7,11,51,153,157)},
    @{key='controller';providers=@('storahci','stornvme','storport','Microsoft-Windows-StorPort','iaStorA','iaStorAC','iaStorAVC');ids=@(129)},
    @{key='restart';providers=@('Microsoft-Windows-Kernel-Power');ids=@(41)}
)
$rows=@(foreach($f in $filters){
    $events=@();$failed=$false
    try{
        $provider=($f.providers|ForEach-Object {"Provider[@Name='$_']"}) -join ' or '
        $ids=($f.ids|ForEach-Object {"EventID=$_"}) -join ' or '
        # XPath is constructed exclusively from the constants above.
        $query="*[System[($provider) and ($ids) and TimeCreated[timediff(@SystemTime) <= 604800000]]]"
        $events=@(Get-WinEvent -LogName System -FilterXPath $query -MaxEvents 201)
    }catch{if($_.FullyQualifiedErrorId -notlike 'NoMatchingEventsFound*'){$failed=$true}}
    if($failed){@{key=$f.key;count24h=$null;count7d=$null;latest=$null;capped=$false};continue}
    $latest=if($events.Count -and $events[0].TimeCreated){$events[0].TimeCreated.ToUniversalTime().ToString('o')}else{$null}
    @{key=$f.key;count24h=@($events|Where-Object {$_.TimeCreated.ToUniversalTime() -ge $day}).Count;count7d=$events.Count;latest=$latest;capped=($events.Count -ge 201)}
})
[Console]::WriteLine((@{at=$now.ToString('o');oldest=$oldest;groups=$rows}|ConvertTo-Json -Depth 4 -Compress))
""";
    internal static async Task<WindowsEventHealth?> Read(CancellationToken ct){
        var start=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"WindowsPowerShell","v1.0","powershell.exe")){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=Encoding.UTF8};
        foreach(var a in new[]{"-NoLogo","-NoProfile","-NonInteractive","-EncodedCommand",Convert.ToBase64String(Encoding.Unicode.GetBytes(Script))})start.ArgumentList.Add(a);
        using var p=Process.Start(start)??throw new IOException("Event probe unavailable");
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromSeconds(20));
        try{
            var output=p.StandardOutput.ReadToEndAsync(timeout.Token);var errors=p.StandardError.ReadToEndAsync(timeout.Token);
            await p.WaitForExitAsync(timeout.Token);var raw=await output;_ = await errors;
            if(p.ExitCode!=0||raw.Length>8192)return null;
            return JsonSerializer.Deserialize<WindowsEventHealth>(raw,new JsonSerializerOptions(JsonSerializerDefaults.Web));
        }catch{try{if(!p.HasExited)p.Kill(true);}catch{}if(ct.IsCancellationRequested)throw;return null;}
    }
}
