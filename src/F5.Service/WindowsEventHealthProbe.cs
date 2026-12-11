using System.Diagnostics;
using System.Text;
using System.Text.Json;
using F5.Shared;

// Read only: bounded counts and restart metadata. No message bodies, full paths, user names or command lines.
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
$restart=$null;$restartCapped=$null
try{
    $q="*[System[((Provider[@Name='Microsoft-Windows-Kernel-Power'] and EventID=41) or (Provider[@Name='User32'] and EventID=1074) or (Provider[@Name='EventLog'] and EventID=6008) or (Provider[@Name='Microsoft-Windows-WER-SystemErrorReporting'] and EventID=1001)) and TimeCreated[timediff(@SystemTime) <= 604800000]]]"
    $events=@(Get-WinEvent -LogName System -FilterXPath $q -MaxEvents 101)
    $restartCapped=$events.Count -gt 100
    $restart=@($events|Select-Object -First 100|ForEach-Object{
        $e=$_;$proc=$null;$job=$null
        if($e.Id -eq 1074){
            try{
                $xml=[xml]$e.ToXml()
                $p=[string]($xml.Event.EventData.Data|Where-Object {$_.Name -eq 'param1'}|Select-Object -First 1).'#text'
                $comment=[string]($xml.Event.EventData.Data|Where-Object {$_.Name -eq 'param6'}|Select-Object -First 1).'#text'
                if($p -match '(?i)(?:^|[\\/])([a-z0-9_.-]{1,128}\.exe)(?:\s+\([^)]*\))?
""";
    internal static async Task<WindowsEventHealth?> Read(CancellationToken ct){
        var start=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"WindowsPowerShell","v1.0","powershell.exe")){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=Encoding.UTF8};
        foreach(var a in new[]{"-NoLogo","-NoProfile","-NonInteractive","-EncodedCommand",Convert.ToBase64String(Encoding.Unicode.GetBytes(Script))})start.ArgumentList.Add(a);
        using var p=Process.Start(start)??throw new IOException("Event probe unavailable");
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromSeconds(20));
        try{
            var output=p.StandardOutput.ReadToEndAsync(timeout.Token);var errors=p.StandardError.ReadToEndAsync(timeout.Token);
            await p.WaitForExitAsync(timeout.Token);var raw=await output;_ = await errors;
            if(p.ExitCode!=0||raw.Length>65536)return null;
            return JsonSerializer.Deserialize<WindowsEventHealth>(raw,new JsonSerializerOptions(JsonSerializerDefaults.Web));
        }catch{try{if(!p.HasExited)p.Kill(true);}catch{}if(ct.IsCancellationRequested)throw;return null;}
    }
}
){$proc=$Matches[1].ToLowerInvariant()}
                if($proc -eq 'shutdown.exe' -and $comment -cmatch '^F5 DeviceOps job:([a-f0-9]{32})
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
){$job=$Matches[1]}
            }catch{}
        }
        @{recordId=[long]$e.RecordId;at=$e.TimeCreated.ToUniversalTime().ToString('o');provider=[string]$e.ProviderName;eventId=[int]$e.Id;process=$proc;jobId=$job}
    })
}catch{
    if($_.FullyQualifiedErrorId -like 'NoMatchingEventsFound*'){$restart=@();$restartCapped=$false}
}
[Console]::WriteLine((@{at=$now.ToString('o');oldest=$oldest;groups=$rows;restartEvents=$restart;restartEventsCapped=$restartCapped}|ConvertTo-Json -Depth 5 -Compress))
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
