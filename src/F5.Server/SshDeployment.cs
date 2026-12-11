using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using F5.Shared;

// Fixed bootstrap protocol; no arbitrary commands, password forwarding or trust-on-first-use.
sealed class SshDeployment {
    static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    sealed record Config(string Exe,string Identity,string KnownHosts);
    static string LocalFile(string? path,long limit){
        if(string.IsNullOrWhiteSpace(path)||!Path.IsPathFullyQualified(path)||path.Any(c=>char.IsControl(c)||c=='"'||c=='%')||path.StartsWith(@"\\")||!File.Exists(path)||new FileInfo(path).Length>limit)throw new InvalidDataException("Проверьте локальный файл доверия SSH.");
        for(string? p=Path.GetFullPath(path);p!=null;p=Path.GetDirectoryName(p))if((File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("Ссылка в пути SSH запрещена.");
        return Path.GetFullPath(path);
    }
    static Config Settings(){
        if(!OperatingSystem.IsWindows())throw new InvalidDataException("Нужен Windows-сервер.");
        var exe=LocalFile(Path.Combine(Environment.SystemDirectory,"OpenSSH","ssh.exe"),100*1024*1024);
        var identity=LocalFile(DeploymentTrust.IdentityPath,65536);var known=LocalFile(DeploymentTrust.KnownHostsPath,1024*1024);
        DeploymentTrust.CheckManagedFile(identity);DeploymentTrust.CheckManagedFile(known);
        return new(exe,identity,known);
    }
    /// <summary>Читает только публичный companion-файл настроенного SSH identity; не раскрывает закрытый ключ.</summary>
    internal static string? SuggestedPublicKey(){
        try{
            var identity=DeploymentTrust.IdentityPath;
            if(string.IsNullOrWhiteSpace(identity))return null;
            var pub=LocalFile(identity+".pub",1024);
            if(OperatingSystem.IsWindows()){DeploymentTrust.CheckManagedFile(LocalFile(identity,65536));DeploymentTrust.CheckManagedFile(pub);}
            return SshManagement.Validate(new("admin",File.ReadAllText(pub).Trim())).PublicKey;
        }catch{return null;}
    }
    internal static bool Ready(){try{_ = Settings();return true;}catch{return false;}}
    internal static string[] Pins(string ip,IEnumerable<string> lines){
        if(!SshManagement.PrivateIp(ip))throw new InvalidDataException("Недопустимый IPv4.");
        var result=new List<string>();
        foreach(var line in lines){
            var parts=line.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
            if(parts.Length<3||parts[0]!=ip||parts[1]!="ssh-ed25519")continue;
            try{var key=SshManagement.Validate(new("admin",parts[1]+" "+parts[2])).PublicKey;result.Add(ip+" "+key);}catch{}
        }
        return result.Distinct(StringComparer.Ordinal).ToArray();
    }
    internal static bool Trusted(string ip){try{return Pins(ip,File.ReadLines(Settings().KnownHosts)).Length==1;}catch{return false;}}
    internal static string[] TrustedHosts(string[] candidates){try{var lines=File.ReadAllLines(Settings().KnownHosts);return candidates.Where(ip=>Pins(ip,lines).Length==1).ToArray();}catch{return [];}}
    static ProcessStartInfo Start(Config cfg,string pinned,string ip,string user,bool probe=false,bool diagnostics=false){
        if(!Regex.IsMatch(user,@"\A[a-zA-Z0-9][a-zA-Z0-9_.-]{0,19}\z")||!SshManagement.PrivateIp(ip))throw new InvalidDataException("Некорректный SSH адрес или пользователь.");
        var p=new ProcessStartInfo(cfg.Exe){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,StandardInputEncoding=new UTF8Encoding(false)};
        string path=pinned.Replace('\\','/');
        foreach(var a in new[]{"-F","none","-T","-o","StrictHostKeyChecking=yes","-o","UserKnownHostsFile=\""+path+"\"","-o","GlobalKnownHostsFile=none","-o","HostKeyAlgorithms=ssh-ed25519","-o","UpdateHostKeys=no","-o","BatchMode=yes","-o","IdentitiesOnly=yes","-o","IdentityAgent=none","-o","PasswordAuthentication=no","-o","KbdInteractiveAuthentication=no","-o","PreferredAuthentications=publickey","-o","ClearAllForwardings=yes","-o","ForwardAgent=no","-o","PermitLocalCommand=no","-o","ConnectTimeout=10","-o","ServerAliveInterval=15","-o","ServerAliveCountMax=3","-i",cfg.Identity,"-l",user,ip,"powershell.exe -NoLogo -NoProfile -NonInteractive -EncodedCommand "+Convert.ToBase64String(Encoding.Unicode.GetBytes(diagnostics?DiagnosticBridge:probe?ProbeBridge:Bridge))})p.ArgumentList.Add(a);
        return p;
    }
    internal static async Task<string> Probe(string dataDir,string ip,string machine,string user,CancellationToken ct){
        if(!SshManagement.OnLink(ip)||!Regex.IsMatch(machine,@"\A[A-Za-z0-9][A-Za-z0-9-]{0,14}\z"))return "denied";
        Config cfg;string[] pins;try{cfg=Settings();pins=Pins(ip,File.ReadLines(cfg.KnownHosts));}catch{return "unsupported";}if(pins.Length!=1)return "untrusted-key";
        var stage=Path.Combine(dataDir,"deployment-stage","probe-"+Guid.NewGuid().ToString("N"));
        try{
            Directory.CreateDirectory(stage);var pinned=Path.Combine(stage,"known-hosts");File.WriteAllLines(pinned,pins,new UTF8Encoding(false));
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromSeconds(20));using var proc=Process.Start(Start(cfg,pinned,ip,user,true))??throw new IOException();
            try{
                var output=proc.StandardOutput.ReadToEndAsync(timeout.Token);var errors=proc.StandardError.ReadToEndAsync(timeout.Token);
                await proc.StandardInput.WriteLineAsync(Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(new{machine,ip},Json)).AsMemory(),timeout.Token);proc.StandardInput.Close();await proc.WaitForExitAsync(timeout.Token);
                var raw=(await output).Trim();_ = await errors;return proc.ExitCode==0?raw switch{"F5:VERIFIED"=>"verified","F5:READ-ONLY"=>"read-only","F5:SERVER"=>"windows-server",_=>"denied"}:"denied";
            }catch{try{if(!proc.HasExited)proc.Kill(true);}catch{}return "denied";}
        }catch{return "denied";}finally{try{if(Directory.Exists(stage))Directory.Delete(stage,true);}catch{}}
    }
    // Do not bypass an existing revocation, hashed entry or unsupported known_hosts policy.
    // The automatic candidate path accepts only an empty or strictly plain IPv4 Ed25519 file.
    internal static bool CandidateCompatible(string ip,string key,IEnumerable<string> lines){
        if(!SshManagement.PrivateIp(ip))return false;
        try{
            if(SshManagement.Validate(new("admin",key)).PublicKey!=key)return false;
            foreach(var raw in lines){
                var line=raw.Trim();if(line.Length==0||line.StartsWith('#'))continue;
                var parts=line.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
                if(parts.Length<3||!SshManagement.PrivateIp(parts[0])||parts[1]!="ssh-ed25519")return false;
                var existing=SshManagement.Validate(new("admin",parts[1]+" "+parts[2])).PublicKey;
                if(parts[0]==ip&&existing!=key)return false;
            }
            return true;
        }catch{return false;}
    }
    static async Task<string?> ProbeOutput(StreamReader reader,CancellationToken ct){
        var b=new char[512];var text=new StringBuilder();bool overflow=false;
        while(true){
            int n=await reader.ReadAsync(b.AsMemory(),ct);
            if(n==0)return overflow?null:text.ToString();
            if(overflow)continue;
            if(text.Length+n>8192){overflow=true;text.Clear();}
            else text.Append(b,0,n);
        }
    }
    internal record ComponentDiagnostic(string Service,string AgentFiles,string ServiceFiles);
    internal static ComponentDiagnostic? ParseDiagnostic(string? raw){
        var parts=raw?.Trim().Split('|');
        if(parts==null||parts.Length!=4||parts[0]!="F5:DIAGNOSTIC"||
           parts[1] is not ("running" or "stopped" or "missing" or "other")||
           parts[2] is not ("present" or "missing" or "unsafe")||
           parts[3] is not ("present" or "missing" or "unsafe"))return null;
        return new(parts[1],parts[2],parts[3]);
    }
    internal static async Task<ComponentDiagnostic?> DiagnoseCandidate(string dataDir,StationSshTrust.Candidate row,CancellationToken ct){
        if(!SshManagement.OnLink(row.Ip)||!Guid.TryParseExact(row.Id,"N",out _)||
            StationPreparation.NormalizeHost(new(row.Machine,row.HostPublicKey,row.ServerPublicKey,row.AdminUser))==null)return null;
        Config cfg;
        try{
            if(!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("F5_SSH_KNOWN_HOSTS_FILE")))return null;
            cfg=Settings();
            if(SuggestedPublicKey()!=row.ServerPublicKey||!CandidateCompatible(row.Ip,row.HostPublicKey,File.ReadLines(cfg.KnownHosts)))return null;
        }catch{return null;}
        var stage=Path.Combine(dataDir,"deployment-stage","candidate-diagnostic-"+Guid.NewGuid().ToString("N"));
        try{
            Directory.CreateDirectory(stage);
            var pinned=Path.Combine(stage,"known-hosts");
            File.WriteAllText(pinned,row.Ip+" "+row.HostPublicKey+Environment.NewLine,new UTF8Encoding(false));
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromSeconds(20));
            using var proc=Process.Start(Start(cfg,pinned,row.Ip,row.AdminUser,diagnostics:true))??throw new IOException();
            try{
                var output=ProbeOutput(proc.StandardOutput,timeout.Token);var errors=ProbeOutput(proc.StandardError,timeout.Token);
                await proc.StandardInput.WriteLineAsync(Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(new{machine=row.Machine,ip=row.Ip,stationId=row.Id},Json)).AsMemory(),timeout.Token);
                proc.StandardInput.Close();await proc.WaitForExitAsync(timeout.Token);
                var raw=await output;var err=await errors;
                return proc.ExitCode==0&&err!=null?ParseDiagnostic(raw):null;
            }finally{try{if(!proc.HasExited)proc.Kill(true);}catch{}}
        }catch{return null;}finally{try{if(Directory.Exists(stage))Directory.Delete(stage,true);}catch{}}
    }
    internal static async Task<string> ProbeCandidate(string dataDir,StationSshTrust.Candidate row,CancellationToken ct){
        if(!SshManagement.OnLink(row.Ip)||!Guid.TryParseExact(row.Id,"N",out _)||
            StationPreparation.NormalizeHost(new(row.Machine,row.HostPublicKey,row.ServerPublicKey,row.AdminUser))==null)return "denied";
        Config cfg;
        try{
            if(!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("F5_SSH_KNOWN_HOSTS_FILE")))return "trust-review";
            cfg=Settings();
            if(SuggestedPublicKey()!=row.ServerPublicKey||!CandidateCompatible(row.Ip,row.HostPublicKey,File.ReadLines(cfg.KnownHosts)))return "trust-review";
        }catch{return "unsupported";}
        var stage=Path.Combine(dataDir,"deployment-stage","candidate-probe-"+Guid.NewGuid().ToString("N"));
        try{
            Directory.CreateDirectory(stage);
            var pinned=Path.Combine(stage,"known-hosts");
            File.WriteAllText(pinned,row.Ip+" "+row.HostPublicKey+Environment.NewLine,new UTF8Encoding(false));
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromSeconds(20));
            using var proc=Process.Start(Start(cfg,pinned,row.Ip,row.AdminUser,true))??throw new IOException();
            try{
                var output=ProbeOutput(proc.StandardOutput,timeout.Token);var errors=ProbeOutput(proc.StandardError,timeout.Token);
                await proc.StandardInput.WriteLineAsync(Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(new{machine=row.Machine,ip=row.Ip,stationId=row.Id},Json)).AsMemory(),timeout.Token);
                proc.StandardInput.Close();await proc.WaitForExitAsync(timeout.Token);
                var raw=(await output)?.Trim();var err=await errors;
                return proc.ExitCode==0&&err!=null?raw switch{"F5:VERIFIED-STATION"=>"verified","F5:READ-ONLY"=>"read-only","F5:SERVER"=>"windows-server",_=>"denied"}:"denied";
            }finally{try{if(!proc.HasExited)proc.Kill(true);}catch{}}
        }catch{return "denied";}finally{try{if(Directory.Exists(stage))Directory.Delete(stage,true);}catch{}}
    }
    internal static async Task<int> Run(string stage,string archive,string sha,string id,string ip,string machine,string user,string enrollment,Action<string,int> progress,Func<bool>? allowFreshInstall=null){
        if(!Guid.TryParseExact(id,"N",out _)||!Regex.IsMatch(machine,@"\A[A-Za-z0-9][A-Za-z0-9-]{0,14}\z")||!TransferPolicy.Hash(sha)||!SshManagement.OnLink(ip))throw new InvalidDataException("Проверьте одобренную локальную станцию.");
        if(allowFreshInstall!=null&&!allowFreshInstall())throw new InvalidDataException("Существующая SSH-привязка блокирует первичную установку.");
        var cfg=Settings();var pins=Pins(ip,File.ReadLines(cfg.KnownHosts));if(pins.Length!=1)throw new InvalidDataException("Нужен один проверенный Ed25519 host key для этого IP.");
        var pinFile=Path.Combine(stage,"ssh-known-hosts");File.WriteAllLines(pinFile,pins,new UTF8Encoding(false));
        using var f=File.OpenRead(archive);if(f.Length is <=0 or >1_073_741_824)throw new InvalidDataException("Некорректный комплект.");
        using var ct=new CancellationTokenSource(TimeSpan.FromMinutes(25));using var proc=Process.Start(Start(cfg,pinFile,ip,user))??throw new IOException("SSH client unavailable");
        var identity=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task Read(){try{while(await proc.StandardOutput.ReadLineAsync(ct.Token) is {} line){switch(line.Trim()){
            case "F5:IDENTITY":identity.TrySetResult(true);progress("SSH: имя ПК и права подтверждены",30);break;
            case "F5:VERIFY":progress("SSH: проверка SHA-256 и распаковка",65);break;
            case "F5:INSTALL":progress("SSH: установка компонентов",75);break;
            case "F5:CLEANUP":progress("SSH: очистка временного каталога",85);break;
        }}}finally{identity.TrySetResult(false);}}
        var output=Read();var errors=proc.StandardError.ReadToEndAsync(ct.Token);
        async Task Line(string data)=>await proc.StandardInput.WriteLineAsync(data.AsMemory(),ct.Token);
        string Enc<T>(T value)=>Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(value,Json));
        try{
            await Line(Enc(new{machine,ip,id,sha,size=f.Length}));await proc.StandardInput.FlushAsync(ct.Token);
            if(!await identity.Task.WaitAsync(TimeSpan.FromSeconds(45),ct.Token))throw new IOException("SSH identity check failed");
            if(allowFreshInstall!=null&&!allowFreshInstall())throw new InvalidDataException("SSH-привязка изменилась; передача регистрационных данных отменена.");
            // Enrollment secrets are sent only after host key, machine, IP and admin checks.
            await Line(Convert.ToBase64String(Encoding.UTF8.GetBytes(enrollment)));
            progress("SSH: передача проверенного комплекта",45);
            var buffer=new byte[48*1024];int n;while((n=await f.ReadAsync(buffer,ct.Token))>0)await Line(Convert.ToBase64String(buffer,0,n));
            await Line("F5:END");proc.StandardInput.Close();
            await proc.WaitForExitAsync(ct.Token);await output;_ = await errors;return proc.ExitCode;
        }catch{try{if(!proc.HasExited)proc.Kill(true);}catch{}throw;}
    }
    internal static void SelfTest(){
        var b=new byte[51];System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(b,11);Encoding.ASCII.GetBytes("ssh-ed25519").CopyTo(b,4);System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(15),32);RandomNumberGenerator.Fill(b.AsSpan(19));
        var key="ssh-ed25519 "+Convert.ToBase64String(b);var ip="192.168.10.21";
        var lines=new[]{ip+" "+key,"* "+key,"192.168.10.22 "+key,"@cert-authority "+ip+" "+key,ip+" ssh-ed25519 AAAA",ip+" "+key+" comment"};
        if(Pins(ip,lines).Single()!=ip+" "+key||Pins("192.168.10.23",lines).Length!=0)throw new Exception("SSH host trust validation failed");
        RandomNumberGenerator.Fill(b.AsSpan(19));if(Pins(ip,lines.Append(ip+" ssh-ed25519 "+Convert.ToBase64String(b))).Length!=2)throw new Exception("Conflicting host keys not detected");
        var p=Start(new("ssh.exe","identity","known"),"C:/F5/known hosts",ip,"Admin");if(!p.ArgumentList.Contains("StrictHostKeyChecking=yes")||!p.ArgumentList.Contains("BatchMode=yes")||!p.ArgumentList.Contains("IdentityAgent=none")||p.ArgumentList.Contains("StrictHostKeyChecking=no"))throw new Exception("Unsafe SSH invocation");
        if(!CandidateCompatible(ip,key,[])||!CandidateCompatible(ip,key,[ip+" "+key+" comment"])||
           CandidateCompatible(ip,key,["@revoked "+ip+" "+key])||CandidateCompatible(ip,key,["|1|hash|hash "+key])||
           CandidateCompatible(ip,key,[ip+" ssh-ed25519 "+Convert.ToBase64String(b)])||
           CandidateCompatible(ip,key,["* "+key]))throw new Exception("Candidate must respect existing trust policy");
        if(ParseDiagnostic("F5:DIAGNOSTIC|running|present|present") is not {Service:"running",AgentFiles:"present",ServiceFiles:"present"}||
           ParseDiagnostic("F5:DIAGNOSTIC|running|present|arbitrary")!=null||
           ParseDiagnostic("F5:VERIFIED-STATION")!=null)throw new Exception("Invalid diagnostic response accepted");
        Console.WriteLine("PASS: SSH exact host key pinning, noninteractive fixed deployment command");
    }
    const string ProbeBridge="""
$ErrorActionPreference='Stop'
try{
    $line=[Console]::In.ReadLine()
    if(-not $line -or $line.Length -gt 1024){exit 1}
    $r=[Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($line))|ConvertFrom-Json
    if($r.machine -notmatch '^[a-zA-Z0-9][a-zA-Z0-9-]{0,14}$' -or $env:COMPUTERNAME -ine $r.machine -or -not (Get-NetIPAddress -AddressFamily IPv4 | Where-Object IPAddress -eq $r.ip)){exit 1}
    $type=(Get-CimInstance -ClassName Win32_OperatingSystem -ErrorAction Stop).ProductType
    if($type -in @(2,3)){[Console]::WriteLine('F5:SERVER');exit 0}
    if($type -ne 1){exit 1}
    if(([Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)){
        if($null -ne $r.stationId){
            if($r.stationId -cnotmatch '^[a-f0-9]{32}$'){exit 1}
            $root=Join-Path $env:ProgramFiles 'F5-DeviceOps-Service'
            $path=Join-Path $root 'settings.json'
            foreach($item in @($env:ProgramFiles,$root,$path)){
                if(((Get-Item -LiteralPath $item -Force -ErrorAction Stop).Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0){exit 1}
            }
            if((Get-Item -LiteralPath $path).Length -gt 16384){exit 1}
            $settings=Get-Content -LiteralPath $path -Raw | ConvertFrom-Json
            if($settings.id -cne $r.stationId){exit 1}
            [Console]::WriteLine('F5:VERIFIED-STATION')
        }else{[Console]::WriteLine('F5:VERIFIED')}
    }else{[Console]::WriteLine('F5:READ-ONLY')}
    exit 0
}catch{exit 1}
""";
    const string DiagnosticBridge="""
$ErrorActionPreference='Stop'
try{
    $line=[Console]::In.ReadLine()
    if(-not $line -or $line.Length -gt 1024){exit 1}
    $r=[Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($line))|ConvertFrom-Json
    if($r.machine -notmatch '^[a-zA-Z0-9][a-zA-Z0-9-]{0,14}
$ErrorActionPreference='Stop'
$ProgressPreference='SilentlyContinue'
$stage=$null;$rc=1
try{
    $line=[Console]::In.ReadLine()
    if(-not $line -or $line.Length -gt 8192){throw 'Invalid metadata'}
    $r=[Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($line))|ConvertFrom-Json
    if($r.id -cnotmatch '^[a-f0-9]{32}$' -or $r.sha -notmatch '^[a-f0-9]{64}$' -or $r.size -lt 1 -or $r.size -gt 1073741824){throw 'Invalid package'}
    if($env:COMPUTERNAME -ine $r.machine -or -not (Get-NetIPAddress -AddressFamily IPv4 | Where-Object IPAddress -eq $r.ip)){throw 'Identity mismatch'}
    if((Get-CimInstance -ClassName Win32_OperatingSystem -ErrorAction Stop).ProductType -ne 1){throw 'Windows workstation required'}
    if(-not ([Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator))){throw 'Administrator required'}
    if((Get-Service F5DeviceOpsService -ErrorAction SilentlyContinue) -or (Test-Path (Join-Path $env:ProgramFiles 'F5-DeviceOps-Service')) -or (Test-Path (Join-Path $env:ProgramFiles 'F5-DeviceOps-Agent'))){throw 'Existing installation'}
    $path=Join-Path $env:ProgramFiles ('F5-Deployment-'+$r.id)
    if(Test-Path -LiteralPath $path){throw 'Existing stage'}
    $acl=[Security.AccessControl.DirectorySecurity]::new()
    $acl.SetAccessRuleProtection($true,$false)
    $admin=[Security.Principal.SecurityIdentifier]::new('S-1-5-32-544')
    $acl.SetOwner($admin)
    foreach($sid in @('S-1-5-18','S-1-5-32-544')){$acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new([Security.Principal.SecurityIdentifier]::new($sid),'FullControl','ContainerInherit,ObjectInherit','None','Allow'))}
    [IO.Directory]::CreateDirectory($path,$acl)|Out-Null
    $stage=$path
    [Console]::WriteLine('F5:IDENTITY')
    $line=[Console]::In.ReadLine()
    if(-not $line -or $line.Length -gt 32768){throw 'Invalid enrollment'}
    $enrollment=[Convert]::FromBase64String($line)
    $zip=Join-Path $stage 'kit.zip'
    $f=[IO.File]::Open($zip,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
    try{
        while($true){
            $line=[Console]::In.ReadLine()
            if($line -eq 'F5:END'){break}
            if(-not $line -or $line.Length -gt 65536){throw 'Invalid chunk'}
            $bytes=[Convert]::FromBase64String($line)
            if($f.Length+$bytes.Length -gt $r.size){throw 'Size exceeded'}
            $f.Write($bytes,0,$bytes.Length)
        }
        if($f.Length -ne $r.size){throw 'Size mismatch'}
    }finally{$f.Dispose()}
    [Console]::WriteLine('F5:VERIFY')
    if((Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash -ine $r.sha){throw 'Hash mismatch'}
    Expand-Archive -LiteralPath $zip -DestinationPath (Join-Path $stage 'kit')
    $registration=Join-Path $stage 'enrollment.json'
    [IO.File]::WriteAllBytes($registration,$enrollment)
    [Console]::WriteLine('F5:INSTALL')
    $setup=Join-Path $stage 'kit\agent\F5.Agent.exe'
    $p=Start-Process -FilePath $setup -ArgumentList @('--managed-install',('"'+$registration+'"')) -Wait -PassThru
    $rc=$p.ExitCode
}catch{$rc=1}finally{
    if($stage){try{Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction Stop;if($rc -eq 0){[Console]::WriteLine('F5:CLEANUP')}}catch{$rc=1}}
}
exit ([int]$rc)
""";
}
 -or $env:COMPUTERNAME -ine $r.machine -or -not (Get-NetIPAddress -AddressFamily IPv4 | Where-Object IPAddress -eq $r.ip)){exit 1}
    $type=(Get-CimInstance -ClassName Win32_OperatingSystem -ErrorAction Stop).ProductType
    if($type -in @(2,3)){[Console]::WriteLine('F5:SERVER');exit 0}
    if($type -ne 1){exit 1}
    if(([Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)){
        if($null -ne $r.stationId){
            if($r.stationId -cnotmatch '^[a-f0-9]{32}
$ErrorActionPreference='Stop'
$ProgressPreference='SilentlyContinue'
$stage=$null;$rc=1
try{
    $line=[Console]::In.ReadLine()
    if(-not $line -or $line.Length -gt 8192){throw 'Invalid metadata'}
    $r=[Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($line))|ConvertFrom-Json
    if($r.id -cnotmatch '^[a-f0-9]{32}$' -or $r.sha -notmatch '^[a-f0-9]{64}$' -or $r.size -lt 1 -or $r.size -gt 1073741824){throw 'Invalid package'}
    if($env:COMPUTERNAME -ine $r.machine -or -not (Get-NetIPAddress -AddressFamily IPv4 | Where-Object IPAddress -eq $r.ip)){throw 'Identity mismatch'}
    if((Get-CimInstance -ClassName Win32_OperatingSystem -ErrorAction Stop).ProductType -ne 1){throw 'Windows workstation required'}
    if(-not ([Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator))){throw 'Administrator required'}
    if((Get-Service F5DeviceOpsService -ErrorAction SilentlyContinue) -or (Test-Path (Join-Path $env:ProgramFiles 'F5-DeviceOps-Service')) -or (Test-Path (Join-Path $env:ProgramFiles 'F5-DeviceOps-Agent'))){throw 'Existing installation'}
    $path=Join-Path $env:ProgramFiles ('F5-Deployment-'+$r.id)
    if(Test-Path -LiteralPath $path){throw 'Existing stage'}
    $acl=[Security.AccessControl.DirectorySecurity]::new()
    $acl.SetAccessRuleProtection($true,$false)
    $admin=[Security.Principal.SecurityIdentifier]::new('S-1-5-32-544')
    $acl.SetOwner($admin)
    foreach($sid in @('S-1-5-18','S-1-5-32-544')){$acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new([Security.Principal.SecurityIdentifier]::new($sid),'FullControl','ContainerInherit,ObjectInherit','None','Allow'))}
    [IO.Directory]::CreateDirectory($path,$acl)|Out-Null
    $stage=$path
    [Console]::WriteLine('F5:IDENTITY')
    $line=[Console]::In.ReadLine()
    if(-not $line -or $line.Length -gt 32768){throw 'Invalid enrollment'}
    $enrollment=[Convert]::FromBase64String($line)
    $zip=Join-Path $stage 'kit.zip'
    $f=[IO.File]::Open($zip,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
    try{
        while($true){
            $line=[Console]::In.ReadLine()
            if($line -eq 'F5:END'){break}
            if(-not $line -or $line.Length -gt 65536){throw 'Invalid chunk'}
            $bytes=[Convert]::FromBase64String($line)
            if($f.Length+$bytes.Length -gt $r.size){throw 'Size exceeded'}
            $f.Write($bytes,0,$bytes.Length)
        }
        if($f.Length -ne $r.size){throw 'Size mismatch'}
    }finally{$f.Dispose()}
    [Console]::WriteLine('F5:VERIFY')
    if((Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash -ine $r.sha){throw 'Hash mismatch'}
    Expand-Archive -LiteralPath $zip -DestinationPath (Join-Path $stage 'kit')
    $registration=Join-Path $stage 'enrollment.json'
    [IO.File]::WriteAllBytes($registration,$enrollment)
    [Console]::WriteLine('F5:INSTALL')
    $setup=Join-Path $stage 'kit\agent\F5.Agent.exe'
    $p=Start-Process -FilePath $setup -ArgumentList @('--managed-install',('"'+$registration+'"')) -Wait -PassThru
    $rc=$p.ExitCode
}catch{$rc=1}finally{
    if($stage){try{Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction Stop;if($rc -eq 0){[Console]::WriteLine('F5:CLEANUP')}}catch{$rc=1}}
}
exit ([int]$rc)
""";
}
){exit 1}
            $root=Join-Path $env:ProgramFiles 'F5-DeviceOps-Service'
            $path=Join-Path $root 'settings.json'
            foreach($item in @($env:ProgramFiles,$root,$path)){
                if(((Get-Item -LiteralPath $item -Force -ErrorAction Stop).Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0){exit 1}
            }
            if((Get-Item -LiteralPath $path).Length -gt 16384){exit 1}
            $settings=Get-Content -LiteralPath $path -Raw | ConvertFrom-Json
            if($settings.id -cne $r.stationId){exit 1}
            function FolderState($name){
                $dir=Join-Path $env:ProgramFiles $name
                if(-not (Test-Path -LiteralPath $dir)){return 'missing'}
                $item=Get-Item -LiteralPath $dir -Force -ErrorAction Stop
                if(-not $item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)){return 'unsafe'}
                return 'present'
            }
            $svc=Get-Service -Name F5DeviceOpsService -ErrorAction SilentlyContinue
            $state=if($null -eq $svc){'missing'}elseif($svc.Status -eq 'Running'){'running'}elseif($svc.Status -eq 'Stopped'){'stopped'}else{'other'}
            [Console]::WriteLine(('F5:DIAGNOSTIC|'+$state+'|'+(FolderState 'F5-DeviceOps-Agent')+'|'+(FolderState 'F5-DeviceOps-Service')))
        }else{exit 1}
    }else{[Console]::WriteLine('F5:READ-ONLY')}
    exit 0
}catch{exit 1}
""";
    const string Bridge="""
$ErrorActionPreference='Stop'
$ProgressPreference='SilentlyContinue'
$stage=$null;$rc=1
try{
    $line=[Console]::In.ReadLine()
    if(-not $line -or $line.Length -gt 8192){throw 'Invalid metadata'}
    $r=[Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($line))|ConvertFrom-Json
    if($r.id -cnotmatch '^[a-f0-9]{32}$' -or $r.sha -notmatch '^[a-f0-9]{64}$' -or $r.size -lt 1 -or $r.size -gt 1073741824){throw 'Invalid package'}
    if($env:COMPUTERNAME -ine $r.machine -or -not (Get-NetIPAddress -AddressFamily IPv4 | Where-Object IPAddress -eq $r.ip)){throw 'Identity mismatch'}
    if((Get-CimInstance -ClassName Win32_OperatingSystem -ErrorAction Stop).ProductType -ne 1){throw 'Windows workstation required'}
    if(-not ([Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator))){throw 'Administrator required'}
    if((Get-Service F5DeviceOpsService -ErrorAction SilentlyContinue) -or (Test-Path (Join-Path $env:ProgramFiles 'F5-DeviceOps-Service')) -or (Test-Path (Join-Path $env:ProgramFiles 'F5-DeviceOps-Agent'))){throw 'Existing installation'}
    $path=Join-Path $env:ProgramFiles ('F5-Deployment-'+$r.id)
    if(Test-Path -LiteralPath $path){throw 'Existing stage'}
    $acl=[Security.AccessControl.DirectorySecurity]::new()
    $acl.SetAccessRuleProtection($true,$false)
    $admin=[Security.Principal.SecurityIdentifier]::new('S-1-5-32-544')
    $acl.SetOwner($admin)
    foreach($sid in @('S-1-5-18','S-1-5-32-544')){$acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new([Security.Principal.SecurityIdentifier]::new($sid),'FullControl','ContainerInherit,ObjectInherit','None','Allow'))}
    [IO.Directory]::CreateDirectory($path,$acl)|Out-Null
    $stage=$path
    [Console]::WriteLine('F5:IDENTITY')
    $line=[Console]::In.ReadLine()
    if(-not $line -or $line.Length -gt 32768){throw 'Invalid enrollment'}
    $enrollment=[Convert]::FromBase64String($line)
    $zip=Join-Path $stage 'kit.zip'
    $f=[IO.File]::Open($zip,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
    try{
        while($true){
            $line=[Console]::In.ReadLine()
            if($line -eq 'F5:END'){break}
            if(-not $line -or $line.Length -gt 65536){throw 'Invalid chunk'}
            $bytes=[Convert]::FromBase64String($line)
            if($f.Length+$bytes.Length -gt $r.size){throw 'Size exceeded'}
            $f.Write($bytes,0,$bytes.Length)
        }
        if($f.Length -ne $r.size){throw 'Size mismatch'}
    }finally{$f.Dispose()}
    [Console]::WriteLine('F5:VERIFY')
    if((Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash -ine $r.sha){throw 'Hash mismatch'}
    Expand-Archive -LiteralPath $zip -DestinationPath (Join-Path $stage 'kit')
    $registration=Join-Path $stage 'enrollment.json'
    [IO.File]::WriteAllBytes($registration,$enrollment)
    [Console]::WriteLine('F5:INSTALL')
    $setup=Join-Path $stage 'kit\agent\F5.Agent.exe'
    $p=Start-Process -FilePath $setup -ArgumentList @('--managed-install',('"'+$registration+'"')) -Wait -PassThru
    $rc=$p.ExitCode
}catch{$rc=1}finally{
    if($stage){try{Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction Stop;if($rc -eq 0){[Console]::WriteLine('F5:CLEANUP')}}catch{$rc=1}}
}
exit ([int]$rc)
""";
}
