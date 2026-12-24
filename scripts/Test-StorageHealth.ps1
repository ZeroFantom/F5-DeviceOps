# Windows CI: run the exact read-only storage counter probe, never CHKDSK or repair.
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$source=Get-Content -LiteralPath (Join-Path $root 'src/F5.Service/Maintenance/Windows/StorageHealth.cs') -Raw
$m=[regex]::Match($source,'(?s)const string Probe="""\r?\n(.*?)\r?\n""";')
if(-not $m.Success){throw 'Storage probe missing'}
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
    if(-not $p.WaitForExit(90000)){$p.Kill();throw 'Storage probe timed out'}
    if($p.ExitCode -ne 0){throw 'Storage probe failed'}
    $raw=$out.GetAwaiter().GetResult()
    if($raw.Length -gt 16384){throw 'Unexpected report length'}
    $r=$raw|ConvertFrom-Json
    if($null -eq $r.disks -or $r.disks.Count -gt 8 -or $r.total -lt $r.disks.Count){throw 'Invalid disk count'}
    foreach($d in $r.disks){
        if($d.health -notin @('Healthy','Warning','Unhealthy','Unknown')){throw 'Invalid health'}
        foreach($k in @('size','temperature','wear','powerOnHours','readErrorsUncorrected','writeErrorsUncorrected')){
            if($null -eq $d.PSObject.Properties[$k]){throw "Missing $k"}
            if($null -ne $d.$k -and $d.$k -lt 0){throw "Invalid $k"}
        }
    }
    Write-Host 'PASS: read-only storage probe returned bounded device counters (hardware availability varies)'
}finally{$p.Dispose()}
