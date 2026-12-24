# CI-only checks: parse fixed embedded scripts and reject malformed input before network activity.
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
foreach($item in @(@{file='src/F5.Server/Services/Deployment/DeploymentPreflight.cs';name='Bridge'},@{file='src/F5.Server/Services/Deployment/SshDeployment.cs';name='ProbeBridge'})){
    $source=Get-Content -LiteralPath (Join-Path $root $item.file) -Raw
    $m=[regex]::Match($source,('(?s)const string '+$item.name+'="""\r?\n(.*?)\r?\n""";'))
    if(-not $m.Success){throw 'Preflight source missing'}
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
        $p.StandardInput.WriteLine('{}')
        $p.StandardInput.Close()
        if(-not $p.WaitForExit(15000)){$p.Kill();throw 'Preflight rejected input too slowly'}
        if($p.ExitCode -ne 1 -or $p.StandardOutput.ReadToEnd().Contains('F5:VERIFIED')){throw 'Invalid input accepted'}
    }finally{$p.Dispose()}
}
Write-Host 'PASS: deployment preflight fixed scripts parse and reject malformed input before network access'
