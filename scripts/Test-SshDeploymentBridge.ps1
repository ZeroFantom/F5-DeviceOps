# CI: parse the fixed embedded SSH script; reject malformed metadata without touching services.
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$source=Get-Content -LiteralPath (Join-Path $root 'src/F5.Server/Services/Deployment/SshDeployment.cs') -Raw
foreach($bridge in @('Bridge','ProbeBridge','DiagnosticBridge','UpdaterTransitionBridge')){
$m=[regex]::Match($source,('(?s)const string '+$bridge+'="""\r?\n(.*?)\r?\n""";'))
if(-not $m.Success){throw 'SSH bridge source missing'}
$script=$m.Groups[1].Value
$tokens=$null;$errors=$null
[System.Management.Automation.Language.Parser]::ParseInput($script,[ref]$tokens,[ref]$errors)|Out-Null
if($errors.Count){throw ($errors -join '; ')}
$start=[Diagnostics.ProcessStartInfo]::new()
$start.FileName=Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
$start.Arguments='-NoLogo -NoProfile -NonInteractive -EncodedCommand '+[Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($script))
$start.UseShellExecute=$false
$start.RedirectStandardInput=$true
$start.RedirectStandardOutput=$true
$start.RedirectStandardError=$true
$p=[Diagnostics.Process]::Start($start)
try{
    $p.StandardInput.WriteLine('invalid-base64')
    $p.StandardInput.Close()
    if(-not $p.WaitForExit(15000)){$p.Kill();throw 'SSH bridge did not reject malformed metadata'}
    if($p.ExitCode -ne 1 -or $p.StandardOutput.ReadToEnd().Contains('F5:IDENTITY')){throw 'Malformed metadata accepted'}
}finally{$p.Dispose()}
Write-Host "PASS: $bridge parses and rejects malformed metadata before side effects"
}
