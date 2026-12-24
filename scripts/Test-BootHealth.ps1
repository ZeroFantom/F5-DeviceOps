# Execute only the production read-only partition inventory on the CI runner.
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$source=Get-Content -LiteralPath (Join-Path $root 'src/F5.Service/Maintenance/Windows/BootHealth.cs') -Raw
$m=[regex]::Match($source,'(?s)const string Probe="""\r?\n(.*?)\r?\n""";')
if(-not $m.Success){throw 'Boot health probe missing'}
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
    if(-not $p.WaitForExit(60000)){$p.Kill();throw 'Boot partition probe timed out'}
    if($p.ExitCode -ne 0){throw 'Boot partition probe failed'}
    $r=$out.GetAwaiter().GetResult()|ConvertFrom-Json
    foreach($key in @('systemPartitions','espPartitions','systemEspPartitions')){
        if($null -eq $r.$key -or $r.$key -lt 0){throw 'Invalid partition count'}
    }
    if($r.systemEspPartitions -gt $r.systemPartitions -or $r.systemEspPartitions -gt $r.espPartitions){throw 'Inconsistent partition counts'}
    Write-Host 'PASS: read-only system partition inventory'
}finally{$p.Dispose()}
