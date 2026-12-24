# Windows CI: execute the exact production read-only probe, no event creation or log clearing.
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$source=Get-Content -LiteralPath (Join-Path $root 'src/F5.Service/Maintenance/Windows/WindowsEventHealthProbe.cs') -Raw
$m=[regex]::Match($source,'(?s)const string Script="""\r?\n(.*?)\r?\n""";')
if(-not $m.Success){throw 'Event health probe missing'}
$script=$m.Groups[1].Value
$tokens=$null;$errors=$null
[System.Management.Automation.Language.Parser]::ParseInput($script,[ref]$tokens,[ref]$errors)|Out-Null
if($errors.Count){throw ($errors -join '; ')}
$start=[Diagnostics.ProcessStartInfo]::new()
$start.FileName=Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
$start.Arguments='-NoLogo -NoProfile -NonInteractive -EncodedCommand '+[Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($script))
$start.UseShellExecute=$false
$start.RedirectStandardOutput=$true
$start.RedirectStandardError=$true
$p=[Diagnostics.Process]::Start($start)
try{
    $out=$p.StandardOutput.ReadToEndAsync()
    $err=$p.StandardError.ReadToEndAsync()
    if(-not $p.WaitForExit(20000)){$p.Kill();throw 'Event probe timed out'}
    if($p.ExitCode -ne 0){throw 'Event probe failed'}
    $raw=$out.GetAwaiter().GetResult()
    if($raw.Length -gt 65536){throw 'Unexpected report length'}
    $r=$raw|ConvertFrom-Json
    if($r.restartEvents.Count -gt 100){throw 'Unbounded restart history'}
    foreach($event in $r.restartEvents){
        if($null -ne $event.reasonCode -and $event.eventId -ne 1074){throw 'Unexpected User32 reason'}
        if($null -ne $event.bugCheckCode -and $event.eventId -ne 41){throw 'Unexpected bugcheck'}
    }
    if($r.groups.Count -ne 5 -or @($r.groups.key|Sort-Object -Unique).Count -ne 5){throw 'Invalid categories'}
    if($null -eq $r.oldest){throw 'System log retention not read'}
    foreach($g in $r.groups){
        if($g.key -notin @('whea','display','storage','controller','restart')){throw 'Unexpected event category'}
        if($null -eq $g.count7d -or $null -eq $g.count24h){throw ('Event query failed: '+$g.key)}
        if($g.count7d -lt 0 -or $g.count7d -gt 201 -or $g.count24h -lt 0 -or $g.count24h -gt $g.count7d){throw 'Invalid count'}
        if(($g.count7d -eq 201) -ne $g.capped){throw 'Invalid cap'}
        if(($g.count7d -eq 0) -ne ($null -eq $g.latest)){throw 'Invalid timestamp'}
    }
    Write-Host 'PASS: read-only System event log probe returned five bounded categories'
}finally{$p.Dispose()}
