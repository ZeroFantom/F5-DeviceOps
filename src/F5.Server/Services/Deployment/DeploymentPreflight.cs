using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using F5.Shared;

// Explicit, read-only diagnostics under the server process account. No remote installation,
// file writes, credential collection, password attempts or security configuration changes.
sealed record PreflightRequest(string Ip,string Hostname,bool Confirmed);
sealed record PreflightResult(string Ip,string Hostname,DateTimeOffset CheckedAt,string WinRm,string Ssh,string Wmi,string Smb,string DeviceType);
sealed class DeploymentPreflight(LanDiscovery discovery,BootstrapEnrollment bootstrap,string dataDir,SemaphoreSlim single) {
    static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    static bool HostValid(string? host)=>host is {Length:>0 and <=253}&&Uri.CheckHostName(host)==UriHostNameType.Dns&&Regex.IsMatch(host,@"\A[A-Za-z0-9][A-Za-z0-9-]{0,14}(?:\.[A-Za-z0-9-]+)*\z");
    internal void Map(RouteGroupBuilder admin)=>admin.MapPost("/deployment/preflight",(HttpContext ctx,PreflightRequest r)=>Check(ctx,r));
    Task<string> SshState(PreflightRequest r,string[] ports,CancellationToken ct){
        var policy=bootstrap.RemoteDefaults();
        if(!ports.Contains("SSH"))return Task.FromResult("not-observed");
        if(!SshDeployment.Trusted(r.Ip))return Task.FromResult("untrusted-key");
        if(policy==null)return Task.FromResult("key-pinned");
        return SshDeployment.Probe(dataDir,r.Ip,r.Hostname.Split('.')[0],policy.Ssh.AdminUser,ct);
    }
    async Task<IResult> Check(HttpContext ctx,PreflightRequest r){
        if(!AdminSessions.SameOrigin(ctx)||(!ctx.Request.IsHttps&&!(bootstrap.NetworkOrigin!=null&&ctx.Connection.RemoteIpAddress is {} local&&IPAddress.IsLoopback(local)))||!r.Confirmed||!SshManagement.PrivateIp(r.Ip)||!HostValid(r.Hostname))return Results.BadRequest(new{error="Требуются сетевой HTTPS, проверенное DNS-имя, локальный IPv4 и явное подтверждение."});
        if(!OperatingSystem.IsWindows())return Results.Conflict(new{error="Проверка Windows-каналов доступна на Windows-сервере."});
        var host=await discovery.RefreshHost(r.Ip,"SSH",ctx.RequestAborted);
        if(host==null||!SshManagement.OnLink(r.Ip)||!string.Equals(host.Hostname,r.Hostname,StringComparison.OrdinalIgnoreCase))return Results.Conflict(new{error="Автоматическая проверка не подтвердила имя или доступность выбранного ПК."});
        if(!await single.WaitAsync(0))return Results.Conflict(new{error="Уже выполняется проверка канала или развёртывание."});
        try{
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);timeout.CancelAfter(TimeSpan.FromSeconds(80));
            if(host.NameSource!="dns"){
                var ssh=await SshState(r,host.Ports,timeout.Token);
                return Results.Ok(new PreflightResult(r.Ip,r.Hostname,DateTimeOffset.UtcNow,"identity-required",ssh,"identity-required","identity-required",ssh=="windows-server"?"windows-server":ssh is "verified" or "read-only"?"windows-workstation":host.DeviceType));
            }
            var ips=(await Dns.GetHostAddressesAsync(r.Hostname,timeout.Token)).Where(a=>a.AddressFamily==System.Net.Sockets.AddressFamily.InterNetwork).ToArray();
            if(ips.Length==0||ips.Any(ip=>ip.ToString()!=r.Ip))return Results.Conflict(new{error="DNS не соответствует однозначно выбранному IPv4."});
            var ports=host.Ports;
            var input=new{host=r.Hostname,machine=r.Hostname.Split('.')[0],ip=r.Ip,winrm=ports.Contains("WinRM HTTPS"),wmi=ports.Contains("RPC / WMI"),smb=ports.Contains("SMB")};
            var p=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"WindowsPowerShell","v1.0","powershell.exe")){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
            foreach(var a in new[]{"-NoLogo","-NoProfile","-NonInteractive","-EncodedCommand",Convert.ToBase64String(Encoding.Unicode.GetBytes(Bridge))})p.ArgumentList.Add(a);
            using var proc=Process.Start(p)??throw new IOException("PowerShell unavailable");
            try{
                var output=proc.StandardOutput.ReadToEndAsync(timeout.Token);var errors=proc.StandardError.ReadToEndAsync(timeout.Token);
                await proc.StandardInput.WriteAsync(JsonSerializer.Serialize(input,Json).AsMemory(),timeout.Token);proc.StandardInput.Close();
                await proc.WaitForExitAsync(timeout.Token);var raw=await output;_ = await errors;
                if(proc.ExitCode!=0||raw.Length>4096)throw new IOException("Preflight failed");
                using var doc=JsonDocument.Parse(raw);var j=doc.RootElement;
                string State(string name)=>j.GetProperty(name).GetString() switch{"verified"=>"verified","read-only"=>"read-only","denied"=>"denied","not-observed"=>"not-observed","unsupported"=>"unsupported","identity-required"=>"identity-required","existing-session"=>"existing-session",_=>"unknown"};
                var type=j.GetProperty("deviceType").GetString() switch{"windows-workstation"=>"windows-workstation","windows-server"=>"windows-server",_=>"unknown"};
                var ssh=await SshState(r,ports,timeout.Token);
                if(ssh=="windows-server")type="windows-server";else if(type=="unknown"&&(ssh is "verified" or "read-only"))type="windows-workstation";
                discovery.RecordType(r.Ip,r.Hostname,type);
                return Results.Ok(new PreflightResult(r.Ip,r.Hostname,DateTimeOffset.UtcNow,State("winrm"),ssh,State("wmi"),State("smb"),type));
            }catch{try{if(!proc.HasExited)proc.Kill(true);}catch{}throw;}
        }catch{return Results.Conflict(new{error="Проверка не завершена. Проверьте DNS, доменные права и доступность каналов. Установка не запускалась."});}
        finally{single.Release();}
    }
    const string Bridge="""
$ErrorActionPreference='Stop'
$ProgressPreference='SilentlyContinue'
$WarningPreference='SilentlyContinue'
$r=[Console]::In.ReadToEnd()|ConvertFrom-Json
if($r.host -notmatch '^[a-zA-Z0-9][a-zA-Z0-9.-]{0,252}$' -or $r.machine -notmatch '^[a-zA-Z0-9][a-zA-Z0-9-]{0,14}$'){exit 1}
$address=[Net.IPAddress]::Parse($r.ip)
if($address.AddressFamily -ne [Net.Sockets.AddressFamily]::InterNetwork -or $address.ToString() -ne $r.ip){exit 1}
$resolved=@([Net.Dns]::GetHostAddresses($r.host)|Where-Object {$_.AddressFamily -eq [Net.Sockets.AddressFamily]::InterNetwork})
if(-not $resolved.Count -or @($resolved|Where-Object {$_.ToString() -ne $r.ip}).Count){exit 1}
$result=@{winrm='not-observed';wmi='not-observed';smb='not-observed';deviceType='unknown'}
if($r.winrm){
    $s=$null;$result.winrm='denied'
    try{
        $s=New-PSSession -ComputerName $r.host -UseSSL -Port 5986 -Authentication Kerberos -SessionOption (New-PSSessionOption -OpenTimeout 5000 -OperationTimeout 10000 -MaximumRedirection 0)
        $check=Invoke-Command -Session $s -ScriptBlock {
            param($machine,$ip)
            if($env:COMPUTERNAME -ine $machine -or -not (Get-NetIPAddress -AddressFamily IPv4 | Where-Object IPAddress -eq $ip)){throw 'Identity mismatch'}
            $type=(Get-CimInstance -ClassName Win32_OperatingSystem -ErrorAction Stop).ProductType
            if($type -in @(2,3)){'windows-server';return}
            if($type -ne 1){throw 'Unknown Windows product type'}
            $admin=([Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
            if($admin){'verified'}else{'read-only'}
        } -ArgumentList $r.machine,$r.ip
        if($check -eq 'windows-server'){$result.deviceType='windows-server'}
        elseif($check -eq 'verified' -or $check -eq 'read-only'){$result.winrm=$check;$result.deviceType='windows-workstation'}
    }catch{}finally{if($s){Remove-PSSession $s -ErrorAction SilentlyContinue}}
}
if($r.wmi){
    $s=$null;$result.wmi='denied'
    try{
        $option=New-CimSessionOption -Protocol Dcom -PacketIntegrity -PacketPrivacy -Impersonation Impersonate
        $s=New-CimSession -ComputerName $r.host -Authentication Kerberos -SessionOption $option -OperationTimeoutSec 5
        $computer=Get-CimInstance -CimSession $s -ClassName Win32_ComputerSystem -OperationTimeoutSec 5
        $adapters=Get-CimInstance -CimSession $s -ClassName Win32_NetworkAdapterConfiguration -Filter 'IPEnabled=True' -OperationTimeoutSec 5
        if($computer.Name -ieq $r.machine -and $computer.PartOfDomain -and @($adapters|Where-Object {$_.IPAddress -contains $r.ip}).Count){
            $os=Get-CimInstance -CimSession $s -ClassName Win32_OperatingSystem -OperationTimeoutSec 5
            if($os.ProductType -in @(2,3)){$result.deviceType='windows-server'}
            elseif($os.ProductType -eq 1 -and $result.deviceType -ne 'windows-server'){$result.deviceType='windows-workstation';$result.wmi='read-only'}
        }
    }catch{}finally{if($s){Remove-CimSession $s -ErrorAction SilentlyContinue}}
}
if($r.smb){
    $result.smb='identity-required'
    if($result.deviceType -eq 'windows-workstation' -and ($result.wmi -eq 'read-only' -or $result.winrm -in @('verified','read-only'))){
        $mapping=$false;$remote='\\'+$r.host+'\ADMIN$'
        try{
            $cmd=Get-Command New-SmbMapping
            if(-not ($cmd.Parameters.ContainsKey('BlockNTLM') -and $cmd.Parameters.ContainsKey('RequirePrivacy') -and $cmd.Parameters.ContainsKey('RequireIntegrity'))){$result.smb='unsupported'}
            elseif(@(Get-SmbMapping | Where-Object RemotePath -eq $remote).Count -or @(Get-SmbConnection | Where-Object {$_.ServerName -ieq $r.host -or $_.ServerName -ieq $r.machine -or $_.ServerName -eq $r.ip}).Count){$result.smb='existing-session'}
            else{
                $result.smb='denied'
                New-SmbMapping -RemotePath $remote -Persistent:$false -BlockNTLM:$true -RequireIntegrity:$true -RequirePrivacy:$true | Out-Null
                $mapping=$true
                if((Get-Item -LiteralPath $remote).PSIsContainer){$result.smb='read-only'}
            }
        }catch{}finally{
            if($mapping){try{Remove-SmbMapping -RemotePath $remote -Force -Confirm:$false}catch{$result.smb='unknown'}}
        }
    }
}
[Console]::WriteLine(($result|ConvertTo-Json -Compress))
""";
}
