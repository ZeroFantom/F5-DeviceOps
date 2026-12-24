# CI: only inspect Windows state; do not repair, restart or modify the runner.
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$source=Get-Content -LiteralPath (Join-Path $root 'src/F5.Service/Maintenance/Windows/WindowsHealth.cs') -Raw
$m=[regex]::Match($source,'(?s)const string Probe="""\r?\n(.*?)\r?\n""";')
if(-not $m.Success){throw 'Windows health probe missing'}
$probe=$m.Groups[1].Value
$tokens=$null;$errors=$null
[System.Management.Automation.Language.Parser]::ParseInput($probe,[ref]$tokens,[ref]$errors)|Out-Null
if($errors.Count){throw ($errors -join '; ')}
$start=[Diagnostics.ProcessStartInfo]::new()
$start.FileName=Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
$start.Arguments='-NoLogo -NoProfile -NonInteractive -EncodedCommand '+[Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($probe))
$start.UseShellExecute=$false
$start.RedirectStandardOutput=$true
$start.RedirectStandardError=$true
$p=[Diagnostics.Process]::Start($start)
try{
    $out=$p.StandardOutput.ReadToEndAsync()
    $err=$p.StandardError.ReadToEndAsync()
    if(-not $p.WaitForExit(75000)){$p.Kill();throw 'Windows health probe timed out'}
    if($p.ExitCode -ne 0){throw 'Windows health probe returned an error'}
    $raw=$out.GetAwaiter().GetResult()
    if($raw.Length -gt 4096){throw 'Unexpected diagnostic output'}
    $r=$raw|ConvertFrom-Json
    # ProfileList is classified locally by WindowsHealth.ProfileMarkers and tested
    # in WindowsHealth.SelfTest. Only the event log status comes from PowerShell.
    $keys=@('disk','space','dirty','updates','updateConfig','updatePolicy','updateEvents','profileEvents','dcomEvents','tpm','secureBoot','vbs','hvci','hags')
    $states=@('ok','attention','unknown','enabled','disabled','not-configured','not-supported')
    if(@($r.PSObject.Properties).Count -ne $keys.Count){throw 'Unexpected diagnostic fields'}
    foreach($key in $keys){if($r.$key -notin $states){throw "Invalid or missing status: $key"}}
    if($r.space -notin @('ok','attention')){throw 'System drive free space was not measured'}
    Write-Host 'PASS: read-only Windows health probe executed and returned bounded status fields'
}finally{$p.Dispose()}
