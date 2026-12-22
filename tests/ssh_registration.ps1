# Windows CI only. No listener, login key, change to sshd or machine SSH folder.
$ErrorActionPreference='Stop'
$ProgressPreference='SilentlyContinue'
if($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or $env:OS -ne 'Windows_NT'){
    throw 'Requires an ephemeral hosted Windows runner'
}
$id=[guid]::NewGuid().ToString('N')
$name='F5RegistrationTest'+$id
$r=@{root=Join-Path $env:ProgramFiles $name}
$ssh=Join-Path $r.root 'ssh'
$packageVersion=[version]'10.4.0.0'
$text=[IO.File]::ReadAllText((Join-Path $PSScriptRoot '../src/F5.Shared/ManagedSsh.ps1'))
$tokens=$null; $errors=$null
$ast=[Management.Automation.Language.Parser]::ParseInput($text,[ref]$tokens,[ref]$errors)
if($errors.Count){throw 'Invalid script'}
foreach($fnName in 'NoLink','ProtectFile','ProtectDirectory','TrustedPath','ServiceMatches','Digest','EmptySshFolder','ConfigLines','StageConfig','StagedConfig','MicrosoftFile','FileVersion','AllowedBin','ExpandPackage','FetchPackage','RegisterPackage'){
    $fn=$ast.Find({param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $fnName},$false)
    if(-not $fn){throw "Missing function $fnName"}
    # Only the temporary service name and display name change. Preserve exe names and paths.
    $body=$fn.Extent.Text.Replace('OpenSSH SSH Server',$name) -creplace '\bsshd\b(?![-.])',$name
    . ([ScriptBlock]::Create($body))
}
$null=New-Item -ItemType Directory -Path $r.root
try{
    $bin=FetchPackage
    "Package path valid: $(AllowedBin $bin)"
    StageConfig @{adminUser='test'} '192.168.10.10'
    RegisterPackage $bin
    $svc=Get-CimInstance Win32_Service -Filter "Name='$name'"
    "Registered service: $($svc.State) $($svc.StartMode) $($svc.StartName) $($svc.PathName)"
    if(-not (ServiceMatches $bin)){throw 'Unconfirmed SSH service'}
    Set-Service $name -StartupType Disabled
    Stop-Service $name -ErrorAction Stop
    if(-not (StagedConfig @{adminUser='test'} '192.168.10.10')){throw 'Stage mismatch'}
    Set-Service $name -StartupType Automatic
    if((Get-Service $name).StartType -ne 'Automatic'){throw 'Automatic not set'}
    'PASS: signed package, service identity, disabled registration, protected config and startup type'
}finally{
    if(Get-Service $name -ErrorAction SilentlyContinue){
        & (Join-Path $env:SystemRoot 'System32\sc.exe') delete $name
        if($LASTEXITCODE -ne 0){throw 'Temporary service cleanup failed'}
    }
    if($bin -and (AllowedBin $bin) -and [IO.Path]::GetFileName($bin).StartsWith('F5-OpenSSH-')){[IO.Directory]::Delete($bin,$true)}
    [IO.Directory]::Delete($r.root,$true)
}
