# CI-only: clean disposable Windows runner. No destructive job is enqueued.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') { throw 'Requires a disposable GitHub-hosted Windows runner' }
$root = Split-Path $PSScriptRoot -Parent
$version = ([xml](Get-Content (Join-Path $root 'Directory.Build.props') -Raw)).Project.PropertyGroup.Version
$svc = 'F5DeviceOpsService'
$serviceRoot = Join-Path $env:ProgramFiles 'F5-DeviceOps-Service'
if ((Test-Path $serviceRoot) -or (Get-Service -Name $svc,'F5DeviceOpsServer' -ErrorAction SilentlyContinue)) { throw 'Existing F5 installation: refusing test' }
& (Join-Path $PSScriptRoot 'Test-GuestInternetWitness.ps1')
$logs = Join-Path $env:RUNNER_TEMP "f5-kit-$version\service"
$null = New-Item -ItemType Directory -Force -Path $logs
$server = $null; $created = $false; $ownedRoot = $false
$url = 'http://127.0.0.1:5275'
$env:F5_LAN_DISCOVERY = 'false'; $env:F5_VENDOR_CATALOG = 'false'
$env:F5_DATA_DIR = Join-Path $logs 'data'
$env:F5_ADMIN_KEY = [guid]::NewGuid().ToString('N') + [guid]::NewGuid().ToString('N')
function Admin([string]$path,[string]$method='GET',$body=$null) {
    $request = @{ Uri="$url/api/v1/admin/$path"; Method=$method; Headers=@{Authorization="Bearer $env:F5_ADMIN_KEY"}; TimeoutSec=5 }
    if ($null -ne $body) { $request.ContentType='application/json'; $request.Body=ConvertTo-Json -InputObject $body -Compress }
    $response = Invoke-RestMethod @request
    if ($response -is [array]) { foreach ($row in $response) { Write-Output $row } }
    else { Write-Output $response }
}
function Require($condition,[string]$message) { if (-not $condition) { throw $message } }
function Read-Full([IO.Stream]$stream,[byte[]]$buffer,[Threading.CancellationToken]$ct) {
    $offset=0
    while ($offset -lt $buffer.Length) {
        $read=$stream.ReadAsync($buffer,$offset,$buffer.Length-$offset,$ct).GetAwaiter().GetResult()
        if ($read -le 0) { throw 'Unexpected end of IPC frame' }
        $offset+=$read
    }
}
function PipeCall([string]$id,[string]$token,[string]$method,[string]$path,$body=$null) {
    $pipe = [IO.Pipes.NamedPipeClientStream]::new('.', 'F5.DeviceOps.Agent.v1', ([IO.Pipes.PipeAccessRights]::ReadWrite -bor [IO.Pipes.PipeAccessRights]::Synchronize), [IO.Pipes.PipeOptions]::Asynchronous, [Security.Principal.TokenImpersonationLevel]::Identification, [IO.HandleInheritability]::None)
    $cts = [Threading.CancellationTokenSource]::new([TimeSpan]::FromSeconds(15))
    try {
        $pipe.Connect(3000)
        $json = ConvertTo-Json -InputObject @{Id=$id;Token=$token;Method=$method;Path=$path;Body=$body} -Compress
        $bytes = [Text.Encoding]::UTF8.GetBytes($json)
        $size = [BitConverter]::GetBytes([int]$bytes.Length)
        [void]$pipe.WriteAsync($size,0,4,$cts.Token).GetAwaiter().GetResult()
        [void]$pipe.WriteAsync($bytes,0,$bytes.Length,$cts.Token).GetAwaiter().GetResult()
        [void]$pipe.FlushAsync($cts.Token).GetAwaiter().GetResult()
        $header = [byte[]]::new(4)
        Read-Full $pipe $header $cts.Token
        $n = [BitConverter]::ToInt32($header,0)
        Require ($n -gt 0 -and $n -le 2097152) 'Invalid IPC reply size'
        $reply = [byte[]]::new($n)
        Read-Full $pipe $reply $cts.Token
        [Text.Encoding]::UTF8.GetString($reply) | ConvertFrom-Json
    } finally { $cts.Dispose(); $pipe.Dispose() }
}
try {
    & node (Join-Path $root 'tests/initialized_fixture.mjs') $env:F5_DATA_DIR CI
    Require ($LASTEXITCODE -eq 0) 'Synthetic initialized test data failed'
    $server = Start-Process -FilePath (Join-Path $root 'out/server/F5.Server.exe') -WorkingDirectory (Join-Path $root 'out/server') -ArgumentList '--urls',$url -PassThru -RedirectStandardOutput (Join-Path $logs 'server.log') -RedirectStandardError (Join-Path $logs 'server-error.log')
    $ready = $false
    for ($i=0; $i -lt 30; $i++) {
        try { $h=Invoke-RestMethod "$url/api/health" -TimeoutSec 2; if ($h.status -eq 'ok' -and $h.version -eq $version) { $ready=$true; break } } catch { Start-Sleep -Seconds 1 }
        if ($server.HasExited) { throw 'Server exited before health check' }
    }
    Require $ready 'Server did not start'
    $null=Admin 'server-club' 'POST' @{name='CI';confirm=$true}
    $a=Admin 'agents' 'POST' @{name='CI-LOCAL';club='CI'}
    $b=Admin 'agents' 'POST' @{name='CI-OTHER';club='CI'}
    $null=New-Item -ItemType Directory -Path $serviceRoot; $ownedRoot=$true
    # Mirror Setup.Protect(Root): only SYSTEM and Administrators may access service data.
    $serviceAcl=[Security.AccessControl.DirectorySecurity]::new()
    $serviceAcl.SetAccessRuleProtection($true,$false)
    $serviceAcl.SetOwner([Security.Principal.SecurityIdentifier]::new('S-1-5-32-544'))
    foreach($sid in @('S-1-5-18','S-1-5-32-544')){
        $serviceAcl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new([Security.Principal.SecurityIdentifier]::new($sid),'FullControl','ContainerInherit,ObjectInherit','None','Allow'))
    }
    Set-Acl -LiteralPath $serviceRoot -AclObject $serviceAcl
    # No real registration or credentials: both test PCs and tokens are created on this loopback server.
    @{Server=$url;Id=$a.id;Token=$a.serviceToken;AllowInsecureLab=$true;IncludeProcessNames=$false} | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $serviceRoot 'settings.json') -Encoding utf8
    $bin=Join-Path $root 'out/service/F5.Service.exe'
    $null=New-Service -Name $svc -BinaryPathName ('"'+$bin+'"') -StartupType Manual; $created=$true
    & sc.exe failure $svc reset= 86400 actions= restart/5000/restart/30000/none/0 | Out-Null
    Require ($LASTEXITCODE -eq 0) 'SCM recovery configuration failed'
    & sc.exe failureflag $svc 1 | Out-Null
    Require ($LASTEXITCODE -eq 0) 'SCM recovery flag failed'
    Start-Service $svc
    $online=$false
    for ($i=0;$i -lt 45;$i++) {
        $pc=@(Admin 'agents' | Where-Object id -eq $a.id)
        if ($pc.Count -eq 1 -and $pc[0].serviceOnline -and $pc[0].serviceVersion -eq $version) { $online=$true; break }
        Start-Sleep -Seconds 1
    }
    Require $online 'Real client service heartbeat missing'
    Require ((Get-Service $svc).Status -eq 'Running') 'Client service is not running'
    $controller = Get-Service -Name $svc
    try {
        $handle = $controller.ServiceHandle
        try { Require ([F5GuestInternetWitnessScmFixture]::AcceptsSessionEvents($handle.DangerousGetHandle())) 'Running F5 service omitted SCM session-change notifications' }
        finally { $handle.Dispose() }
    } finally { $controller.Dispose() }
    Require ((PipeCall $a.id $a.token 'GET' 'software').Status -eq 200) 'Read-only IPC request failed'
    Require ((PipeCall $a.id $b.token 'GET' 'software').Status -eq 401) 'Other PC token accepted'
    Require ((PipeCall $b.id $b.token 'GET' 'software').Status -eq 403) 'Other PC ID accepted'
    Require ((PipeCall $a.id $a.token 'GET' '../admin/agents').Status -eq 403) 'Arbitrary IPC route accepted'
    Require ((PipeCall $a.id $a.token 'POST' '' '{}').Status -eq 403) 'Empty IPC route accepted'
    # Send a truncated frame and close; another listener must still serve a valid request.
    $broken = [IO.Pipes.NamedPipeClientStream]::new('.', 'F5.DeviceOps.Agent.v1', [IO.Pipes.PipeDirection]::InOut)
    try { $broken.Connect(3000); $header = [BitConverter]::GetBytes([int]8); $broken.Write($header,0,4); $broken.WriteByte(123); $broken.Flush() } finally { $broken.Dispose() }
    Require ((PipeCall $a.id $a.token 'GET' 'software').Status -eq 200) 'IPC failed after a truncated frame'
    Require ((PipeCall $a.id $a.token 'WAIT' 'wake' '0').Status -eq 200) 'Local wake channel failed'
    Require (-not (Get-Service 'F5DeviceOpsServer' -ErrorAction SilentlyContinue)) 'Unexpected server service'
    # Disposable non-admin interactive token, exact production IPC rights.
    $name='F5CI'+[guid]::NewGuid().ToString('N').Substring(0,10)
    $pw=ConvertTo-SecureString ('F5!'+[guid]::NewGuid().ToString('N')+'a9') -AsPlainText -Force
    $user=$null; $child=$null; $fixture=Join-Path $env:ProgramData ('F5-IPC-Test-'+[guid]::NewGuid().ToString('N'))
    try {
        $user=New-LocalUser -Name $name -Password $pw -Description 'Disposable F5 IPC smoke test'
        $users=Get-LocalGroup -SID ([Security.Principal.SecurityIdentifier]::new('S-1-5-32-545'))
        if (-not (Get-LocalGroupMember -Group $users.Name | Where-Object SID -eq $user.SID)) { Add-LocalGroupMember -Group $users.Name -Member $user }
        $null=New-Item -ItemType Directory -Path $fixture
        $acl=[Security.AccessControl.DirectorySecurity]::new(); $acl.SetAccessRuleProtection($true,$false)
        foreach($sid in @([Security.Principal.SecurityIdentifier]::new('S-1-5-18'),[Security.Principal.SecurityIdentifier]::new('S-1-5-32-544'),$user.SID)){
            $rights=if($sid -eq $user.SID){[Security.AccessControl.FileSystemRights]::ReadAndExecute}else{[Security.AccessControl.FileSystemRights]::FullControl}
            $rule=[Security.AccessControl.FileSystemAccessRule]::new($sid,$rights,'ContainerInherit,ObjectInherit','None','Allow');$acl.AddAccessRule($rule)
        }
        Set-Acl -LiteralPath $fixture -AclObject $acl
        @{Id=$a.id;Token=$a.token}|ConvertTo-Json -Compress|Set-Content -LiteralPath (Join-Path $fixture 'fixture.json') -Encoding UTF8
        $childScript=Join-Path $fixture 'agent-smoke.ps1'
        @(
            '$ErrorActionPreference = "Stop"'
            'Set-StrictMode -Version Latest'
            ('function Require {'+(Get-Command Require).ScriptBlock.ToString()+'}')
            ('function Read-Full {'+(Get-Command Read-Full).ScriptBlock.ToString()+'}')
            ('function PipeCall {'+(Get-Command PipeCall).ScriptBlock.ToString()+'}')
            @'
try {
    $identity=[Security.Principal.WindowsIdentity]::GetCurrent()
    Require (-not ([Security.Principal.WindowsPrincipal]::new($identity).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator))) 'Test is not a standard user'
    Require ($identity.Groups.Value -contains 'S-1-5-4') 'Not an interactive Windows token'
    # Test the service fixture with actual non-admin permissions; never print or modify the token.
    $protectedSettings=Join-Path $env:ProgramFiles 'F5-DeviceOps-Service\settings.json'
    foreach($access in @([IO.FileAccess]::Read,[IO.FileAccess]::Write)){
        $denied=$false
        try {
            $handle=[IO.File]::Open($protectedSettings,[IO.FileMode]::Open,$access,[IO.FileShare]::ReadWrite)
            $handle.Dispose()
        } catch {
            $cause=$_.Exception
            while($cause -and $cause -isnot [UnauthorizedAccessException]){$cause=$cause.InnerException}
            if($null -eq $cause){throw}
            $denied=$true
        }
        Require $denied 'Standard user can access service registration'
    }
    $f=Get-Content -LiteralPath (Join-Path $PSScriptRoot 'fixture.json') -Raw | ConvertFrom-Json
    $body='{"snapshot":null,"pinProtection":true,"stationTools":true}'
    for($i=0;$i -lt 30;$i++){
        $reply=PipeCall $f.Id $f.Token 'POST' 'heartbeat' $body
        Require ($reply.Status -eq 200) 'Standard-user agent heartbeat failed'
        $job=($reply.Body|ConvertFrom-Json).job
        if($null -ne $job){
            Require ($job.kind -eq 'inventory') 'Unexpected test job'
            Require ((PipeCall $f.Id $f.Token 'POST' ("jobs/"+$job.id+"/result") '{"state":"completed","summary":"synthetic IPC test"}').Status -eq 200) 'Standard-user result failed'
            exit 0
        }
        Start-Sleep -Seconds 1
    }
    exit 2
} catch { exit 3 }
'@
        ) | Set-Content -LiteralPath $childScript -Encoding UTF8
        Start-Service seclogon -ErrorAction Stop
        $credential=[pscredential]::new("$env:COMPUTERNAME\$name",$pw)
        $child=Start-Process -FilePath "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -Credential $credential -LoadUserProfile -WorkingDirectory "$env:SystemRoot\System32" -ArgumentList '-NoProfile','-NonInteractive','-ExecutionPolicy','Bypass','-File',('"' + $childScript + '"') -PassThru
        $agentOnline=$false
        # The first interactive profile on a cold runner can take over 25 seconds to load.
        for($i=0;$i -lt 75;$i++){
            $pc=@(Admin 'agents' | Where-Object id -eq $a.id)[0]
            if($pc.online -and $pc.serviceOnline){$agentOnline=$true;break}
            if($child.HasExited){throw "Standard-user IPC process exited $($child.ExitCode)"}
            Start-Sleep -Seconds 1
        }
        Require $agentOnline "Standard-user heartbeat missing (agent=$($pc.online), service=$($pc.serviceOnline))"
        $job=@(Admin 'jobs/batch' 'POST' @{agentIds=@($a.id);kind='inventory'})[0]
        Require ($job.status -eq 'queued') 'Inventory job was not queued'
        Require ($child.WaitForExit(35000)) 'Standard-user IPC process did not finish'
        Require ($child.ExitCode -eq 0) "Standard-user IPC test failed: $($child.ExitCode)"
        $pc=@(Admin 'agents' | Where-Object id -eq $a.id)[0]
        Require (@($pc.jobs | Where-Object { $_.id -eq $job.jobId -and $_.state -eq 'completed' }).Count -eq 1) 'Agent job result not persisted'
        Write-Host 'PASS: non-admin service registration read/write denied, interactive IPC, agent online transition, command delivery and acknowledgement'
    } finally {
        if($child){
            try {
                if(-not $child.HasExited){Stop-Process -Id $child.Id -Force -ErrorAction Stop}
                Require ($child.WaitForExit(10000)) 'Disposable IPC process did not exit during cleanup'
            } finally {$child.Dispose()}
        }
        try {
            # Allow the OS to release handles; never ignore an undeleted credential fixture.
            for($attempt=0;$attempt -lt 10 -and (Test-Path -LiteralPath $fixture);$attempt++){
                try {Remove-Item -LiteralPath $fixture -Recurse -Force -ErrorAction Stop}
                catch {if($attempt -eq 9){throw};Start-Sleep -Milliseconds 500}
            }
        } finally {if($user){Remove-LocalUser -Name $name -ErrorAction Stop}}
    }
    # Restart the server with the same isolated database and credentials, without restarting the client service.
    $before=[DateTimeOffset]::Parse((@(Admin 'agents' | Where-Object id -eq $a.id)[0]).serviceLastSeen.ToString())
    Stop-Process -Id $server.Id -ErrorAction Stop
    $server.WaitForExit(10000) | Out-Null
    Start-Sleep -Seconds 12
    Require ((Get-Service $svc).Status -eq 'Running') 'Client stopped during server outage'
    $server=Start-Process -FilePath (Join-Path $root 'out/server/F5.Server.exe') -WorkingDirectory (Join-Path $root 'out/server') -ArgumentList '--urls',$url -PassThru -RedirectStandardOutput (Join-Path $logs 'server-restart.log') -RedirectStandardError (Join-Path $logs 'server-restart-error.log')
    $recovered=$false
    for ($i=0;$i -lt 60;$i++) {
        try {
            $pc=@(Admin 'agents' | Where-Object id -eq $a.id)
            if ($pc.Count -eq 1 -and $pc[0].serviceOnline -and [DateTimeOffset]::Parse($pc[0].serviceLastSeen.ToString()) -gt $before) { $recovered=$true; break }
        } catch {}
        if ($server.HasExited) { throw 'Restarted server exited' }
        Start-Sleep -Seconds 1
    }
    Require $recovered 'Client heartbeat did not recover after server restart'
    Require ((PipeCall $a.id $a.token 'GET' 'software').Status -eq 200) 'IPC failed after server restart'
    # Only the disposable service, no jobs: simulate a process crash and require SCM to launch a new process.
    $oldPid=(Get-CimInstance Win32_Service -Filter "Name='$svc'").ProcessId
    Require ($oldPid -gt 0) 'Missing disposable service PID'
    $lastSeen=[DateTimeOffset]::Parse((@(Admin 'agents' | Where-Object id -eq $a.id)[0]).serviceLastSeen.ToString())
    Stop-Process -Id $oldPid -Force -ErrorAction Stop
    $restarted=$false
    for($i=0;$i -lt 60;$i++){
        try{
            $current=Get-CimInstance Win32_Service -Filter "Name='$svc'"
            $pc=@(Admin 'agents' | Where-Object id -eq $a.id)
            if($current.State -eq 'Running' -and $current.ProcessId -gt 0 -and $current.ProcessId -ne $oldPid -and $pc.Count -eq 1 -and [DateTimeOffset]::Parse($pc[0].serviceLastSeen.ToString()) -gt $lastSeen){$restarted=$true;break}
        }catch{}
        Start-Sleep -Seconds 1
    }
    Require $restarted 'SCM did not recover service after a crash'
    Require ((PipeCall $a.id $a.token 'GET' 'software').Status -eq 200) 'IPC failed after SCM recovery'
    Write-Host 'PASS: standalone server, real client Windows service, heartbeat, read-only named pipe, PC and route isolation, wake, server restart and SCM crash recovery.'
} finally {
    try {
        if ($created) {
            Stop-Service -Name $svc -ErrorAction Stop
            & sc.exe delete $svc | Out-Null
            if ($LASTEXITCODE -ne 0) { throw 'CI service removal failed' }
        }
        if ($ownedRoot -and (Test-Path $serviceRoot)) { Remove-Item -LiteralPath $serviceRoot -Recurse -Force }
    } finally {
        if ($server -and -not $server.HasExited) { Stop-Process -Id $server.Id -ErrorAction SilentlyContinue; $server.WaitForExit(10000) | Out-Null }
        # Never retain test credentials/database in artifacts.
        if (Test-Path $env:F5_DATA_DIR) { Remove-Item -LiteralPath $env:F5_DATA_DIR -Recurse -Force }
        Remove-Item Env:F5_ADMIN_KEY -ErrorAction SilentlyContinue
    }
}
