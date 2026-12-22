# Windows CI only. Loopback only, no login key or change to the installed sshd service.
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
foreach($fnName in 'NoLink','ProtectFile','ProtectDirectory','TrustedPath','ServiceMatches','Digest','EmptySshFolder','ConfigLines','StageConfig','StagedConfig','MicrosoftFile','FileVersion','AllowedBin','ExpandPackage','FetchPackage','RegisterPackage','ServicePrivileges','ConfirmService','ChangeImage','OwnsListener','StartVerified'){
    $fn=$ast.Find({param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $fnName},$false)
    if(-not $fn){throw "Missing function $fnName"}
    # Only the temporary service name and display name change. Preserve exe names and paths.
    $body=$fn.Extent.Text.Replace('OpenSSH SSH Server',$name) -creplace '\bsshd\b(?![-.])',$name
    . ([ScriptBlock]::Create($body))
}
$null=New-Item -ItemType Directory -Path $r.root
try{
    $bin=FetchPackage
    if(-not (TrustedPath $bin $true) -or -not (TrustedPath (Join-Path $bin 'sshd.exe') $true)){throw 'Package ACL'}
    "Package path valid: $(AllowedBin $bin)"
    StageConfig @{adminUser='test'} '192.168.10.10'
    RegisterPackage $bin
    ConfirmService $bin
    ServicePrivileges
    $svc=Get-CimInstance Win32_Service -Filter "Name='$name'"
    "Registered service: $($svc.State) $($svc.StartMode) $($svc.StartName) $($svc.PathName)"
    if(-not (ServiceMatches $bin)){throw 'Unconfirmed SSH service'}
    Set-Service $name -StartupType Disabled
    Stop-Service $name -ErrorAction Stop
    if(-not (StagedConfig @{adminUser='test'} '192.168.10.10')){throw 'Stage mismatch'}
    # Launch only our test service, with its own ephemeral key and a loopback-only
    # port. No account is allowed to log in. Never start the machine's sshd.
    $socket=[Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,0)
    $socket.Start()
    try{$port=$socket.LocalEndpoint.Port}finally{$socket.Stop()}
    $hostKey=Join-Path $ssh 'ci_host_key'
    & (Join-Path $bin 'ssh-keygen.exe') -q -t ed25519 -N '""' -f $hostKey
    if($LASTEXITCODE -ne 0){throw 'Test host key generation failed'}
    ProtectFile $hostKey
    $cfg=Join-Path $ssh 'sshd_config'
    $lines=ConfigLines @{adminUser='test'} '192.168.10.10'
    $lines[0]="Port $port"
    $lines+=@('ListenAddress 127.0.0.1','DenyUsers *',('HostKey "'+$hostKey.Replace('\','/')+'"'),('PidFile "'+$ssh.Replace('\','/')+'/test.pid"'))
    [IO.File]::WriteAllLines($cfg,[string[]]$lines,[Text.UTF8Encoding]::new($false))
    & (Join-Path $bin 'sshd.exe') -t -f $cfg
    if($LASTEXITCODE -ne 0){throw 'Test config rejected'}
    $image=$svc.PathName+' -f "'+$cfg+'"'
    ChangeImage $svc.PathName $image
    if((Get-CimInstance Win32_Service -Filter "Name='$name'").PathName -cne $image){throw 'Test config missing'}
    Set-Service $name -StartupType Automatic
    if((Get-Service $name).StartType -ne 'Automatic'){throw 'Automatic not set'}
    StartVerified $port
    $svc=Get-CimInstance Win32_Service -Filter "Name='$name'"
    $listeners=@(Get-NetTCPConnection -State Listen -OwningProcess $svc.ProcessId)
    if($listeners.Count -ne 1 -or $listeners[0].LocalAddress -ne '127.0.0.1' -or $listeners[0].LocalPort -ne $port){throw 'Missing test listener'}
    & {
        function Get-NetTCPConnection {throw 'NetTCPIP unavailable'}
        if(-not (OwnsListener $svc.ProcessId $port) -or (OwnsListener 0 $port)){throw 'Listener ownership fallback failed'}
    }
    'PASS: isolated SSH Server started using loopback only'
    $report=& (Join-Path $PSScriptRoot '../scripts/Test-F5SshService.ps1')
    if($report -like 'Diagnostic incomplete*' -or -not ($report -like 'SCM recent events*')){throw "Installed service diagnostic failed: $report"}
    'PASS: read-only service report'
    'PASS: signed package, service identity, disabled registration, protected config and startup type'
}finally{
    if(Get-Service $name -ErrorAction SilentlyContinue){
        if((Get-Service $name).Status -ne 'Stopped'){Stop-Service $name -ErrorAction Stop}
        & (Join-Path $env:SystemRoot 'System32\sc.exe') delete $name
        if($LASTEXITCODE -ne 0){throw 'Temporary service cleanup failed'}
    }
    if($bin -and (AllowedBin $bin) -and [IO.Path]::GetFileName($bin).StartsWith('F5-OpenSSH-')){[IO.Directory]::Delete($bin,$true)}
    [IO.Directory]::Delete($r.root,$true)
}
