using F5.Shared;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

sealed partial class SshDeployment {
    // The SSH command contains only the fixed read-only reader and a fixed hash
    // of the delivery tail. This avoids Windows' shell length limit without
    // accepting an arbitrary command from any caller or station.
    static string LegacyDeliveryBridge {
        get {
            var tailSha=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(LegacyDeliveryTail)));
            return LegacyPreflightFunctions+"\n"+"""
$ErrorActionPreference='Stop'
try{
    $line=[Console]::In.ReadLine()
    if(-not $line -or $line.Length -gt 32768){exit 1}
    $bytes=[Convert]::FromBase64String($line)
    $sha=[Security.Cryptography.SHA256]::Create()
    try{$digest=[BitConverter]::ToString($sha.ComputeHash($bytes)).Replace('-','')}finally{$sha.Dispose()}
    if($digest -cne '__FIXED_HASH__'){exit 1}
    & ([scriptblock]::Create([Text.Encoding]::UTF8.GetString($bytes)))
}catch{exit 1}
""".Replace("__FIXED_HASH__",tailSha,StringComparison.Ordinal);
        }
    }

    static async Task<string?> LegacyLine(StreamReader reader,CancellationToken ct){
        var b=new char[1];var result=new StringBuilder();
        while(result.Length<=7020){var n=await reader.ReadAsync(b.AsMemory(),ct);if(n==0)return null;if(b[0]=='\n')return result.ToString().TrimEnd('\r');result.Append(b[0]);}
        return null;
    }
    internal static async Task<string> DeliverLegacyMigration(string dataDir,StationSshTrust.Candidate row,LegacyTransitionPermit permit,
        SshUpdaterRelease.Kit kit,string key,Func<bool> allowed,CancellationToken ct){
        if(!allowed()||!permit.Valid(DateTimeOffset.UtcNow)||!SshManagement.OnLink(row.Ip)||kit.Manifest.Purpose!="f5-legacy-station-transition"||kit.Manifest.Sha256!=permit.KitSha256)return "waiting";
        if(!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(DeviceOpsDefaults.Variables.SshKnownHostsFile)))return "waiting";
        var cfg=Settings();
        if(SuggestedPublicKey()!=row.ServerPublicKey||!CandidateCompatible(row.Ip,row.HostPublicKey,File.ReadLines(cfg.KnownHosts)))return "waiting";
        var stage=Path.Combine(dataDir,"deployment-stage","legacy-delivery-"+permit.Attempt);bool applied=false;
        try{
            Directory.CreateDirectory(stage);var pinned=Path.Combine(stage,"known-hosts");File.WriteAllText(pinned,row.Ip+" "+row.HostPublicKey+Environment.NewLine,new UTF8Encoding(false));
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromMinutes(3));var token=timeout.Token;
            using var proc=Process.Start(Start(cfg,pinned,row.Ip,row.AdminUser,legacyDelivery:true))??throw new IOException();
            var errors=ProbeOutput(proc.StandardError,token);
            async Task Line(string line)=>await proc.StandardInput.WriteLineAsync(line.AsMemory(),token);
            async Task<bool> Evidence(){
                var line=await LegacyLine(proc.StandardOutput,token);var evidence=ParseLegacyMigration(line,DateTimeOffset.UtcNow);
                return evidence!=null&&permit.Corroborates(evidence.Context,evidence.History,evidence.NoUser,DateTimeOffset.UtcNow)&&allowed();
            }
            try{
                await Line(Convert.ToBase64String(Encoding.UTF8.GetBytes(LegacyDeliveryTail)));
                await Line(Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(new{stationId=row.Id,machine=row.Machine,ip=row.Ip,previous=permit.PreviousUpdater,version=permit.Version,keyFingerprint=ReleaseTrust.Fingerprint(key),size=kit.Manifest.Size,permit},Json)));
                await proc.StandardInput.FlushAsync(token);
                if(await LegacyLine(proc.StandardOutput,token)!="F5:LEGACY-IDENTITY"||!allowed())return "waiting";
                await Line(Convert.ToBase64String(kit.Metadata));await Line(Convert.ToBase64String(kit.Signature));await proc.StandardInput.FlushAsync(token);
                if(!await Evidence())return "waiting";
                await Line("F5:STAGE");await proc.StandardInput.FlushAsync(token);
                var b=new byte[48*1024];int n;kit.Archive.Position=0;var nextCheck=DateTimeOffset.MinValue;
                while((n=await kit.Archive.ReadAsync(b,token))>0){
                    var now=DateTimeOffset.UtcNow;if(!permit.Valid(now))return "waiting";
                    if(now>=nextCheck){if(!allowed())return "waiting";nextCheck=now.AddSeconds(1);}
                    await Line(Convert.ToBase64String(b,0,n));
                }
                await Line("F5:END");await proc.StandardInput.FlushAsync(token);
                if(!await Evidence())return "waiting";
                applied=true;timeout.CancelAfter(TimeSpan.FromMinutes(15));await Line("F5:APPLY");proc.StandardInput.Close();
                var result=await ProbeOutput(proc.StandardOutput,token);await proc.WaitForExitAsync(token);
                if(await errors==null)return "unknown";
                if(proc.ExitCode==0&&result?.Trim()=="F5:LEGACY-COMMITTED|"+permit.Version)return "completed";
                if(proc.ExitCode==4&&result?.Trim()=="F5:LEGACY-ROLLED-BACK")return "rolled-back";
                return "unknown";
            }finally{try{if(!applied&&!proc.HasExited)proc.Kill(true);}catch{}}
        }catch(Exception e)when(e is IOException or InvalidOperationException or UnauthorizedAccessException or OperationCanceledException or CryptographicException or JsonException){return applied?"unknown":"waiting";}
        finally{try{if(Directory.Exists(stage))Directory.Delete(stage,true);}catch{}}
    }
    static void LegacyDeliverySelfTest(){
        _=BridgeCommand(LegacyDeliveryBridge);
        if(Encoding.UTF8.GetByteCount(LegacyDeliveryTail)>24576||
           LegacyDeliveryTail.IndexOf("F5:STAGE",StringComparison.Ordinal)>LegacyDeliveryTail.IndexOf("[IO.Directory]::CreateDirectory",StringComparison.Ordinal)||
           LegacyDeliveryTail.IndexOf("F5:APPLY",StringComparison.Ordinal)>LegacyDeliveryTail.IndexOf("Expand-Archive",StringComparison.Ordinal)||
           LegacyDeliveryTail.IndexOf("Extracted digest",StringComparison.Ordinal)>LegacyDeliveryTail.IndexOf("[Diagnostics.Process]::Start",StringComparison.Ordinal))
            throw new Exception("Legacy delivery boundary ordering");
        if(OperatingSystem.IsWindows()&&Environment.GetEnvironmentVariable("GITHUB_ACTIONS")=="true"&&Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")=="github-hosted"){
            // Parse the fixed source in Windows PowerShell 5.1, never execute a
            // bridge, contact a station or create its staging directory.
            var script="""
$ErrorActionPreference='Stop'
foreach($i in 1..2){$line=[Console]::In.ReadLine();$source=[Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($line));$tokens=$null;$errors=$null
    $null=[System.Management.Automation.Language.Parser]::ParseInput($source,[ref]$tokens,[ref]$errors)
    if($errors.Count){exit 1}
}
[Console]::WriteLine('F5:PARSED')
""";
            var exe=Path.Combine(Environment.SystemDirectory,"WindowsPowerShell","v1.0","powershell.exe");
            using var p=Process.Start(new ProcessStartInfo(exe,BridgeCommand(script)["powershell.exe ".Length..]){
                UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true})??throw new IOException();
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(20));
            try{
                p.StandardInput.WriteLine(Convert.ToBase64String(Encoding.UTF8.GetBytes(LegacyDeliveryBridge)));
                p.StandardInput.WriteLine(Convert.ToBase64String(Encoding.UTF8.GetBytes(LegacyDeliveryTail)));
                p.StandardInput.Close();
                var stdout=ProbeOutput(p.StandardOutput,timeout.Token);var stderr=ProbeOutput(p.StandardError,timeout.Token);
                p.WaitForExitAsync(timeout.Token).GetAwaiter().GetResult();
                if(p.ExitCode!=0||stdout.GetAwaiter().GetResult()?.Trim()!="F5:PARSED"||stderr.GetAwaiter().GetResult()==null)throw new Exception("Fixed delivery PowerShell syntax");
            }finally{try{if(!p.HasExited)p.Kill(true);}catch{}}
        }
        Console.WriteLine("PASS: fixed hash-bound legacy delivery loader and stage/apply/helper verification boundaries");
    }

    const string LegacyDeliveryTail="""
$ErrorActionPreference='Stop'
$ProgressPreference='SilentlyContinue'
$stage=$null;$rc=1;$rsa=$null
function EmitEvidence {
    $data=Get-F5LegacyEvidence | ConvertTo-Json -Depth 6 -Compress
    $mem=[IO.MemoryStream]::new();try{$zip=[IO.Compression.GZipStream]::new($mem,[IO.Compression.CompressionMode]::Compress,$true);try{$bytes=[Text.Encoding]::UTF8.GetBytes($data);$zip.Write($bytes,0,$bytes.Length)}finally{$zip.Dispose()};$encoded=[Convert]::ToBase64String($mem.ToArray());if($encoded.Length -gt 7000){throw 'Evidence limit'};[Console]::WriteLine('F5:LEGACY|'+$encoded)}finally{$mem.Dispose()}
}
try{
    function Frame([int]$max){
        $line=[Console]::In.ReadLine()
        if(-not $line -or $line.Length -gt $max){throw 'Invalid frame'}
        return ,([Convert]::FromBase64String($line))
    }
    function SafePath([string]$path){
        $item=Get-Item -LiteralPath $path -Force -ErrorAction Stop
        if($item.Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Linked path'}
        return $item
    }
    function Hex([byte[]]$bytes){return [BitConverter]::ToString($bytes).Replace('-','')}
    $r=[Text.Encoding]::UTF8.GetString((Frame 4096))|ConvertFrom-Json
    if($r.stationId -cnotmatch '^[a-f0-9]{32}$' -or $r.machine -notmatch '^[a-zA-Z0-9][a-zA-Z0-9-]{0,14}$' -or
       $r.previous -notmatch '^[0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5}$' -or $r.version -notmatch '^1\.[0-9]{1,5}\.[0-9]{1,5}$' -or
       [version]$r.previous -ge [version]$r.version -or $r.keyFingerprint -notmatch '^[A-Fa-f0-9]{64}$' -or $r.size -lt 1 -or $r.size -gt 1073741824){throw 'Invalid request'}
    if($env:COMPUTERNAME -ine $r.machine -or -not (Get-NetIPAddress -AddressFamily IPv4 | Where-Object IPAddress -eq $r.ip)){throw 'Identity mismatch'}
    if((Get-CimInstance -ClassName Win32_OperatingSystem -ErrorAction Stop).ProductType -ne 1){throw 'Windows workstation required'}
    if(-not ([Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)){throw 'Administrator required'}
    $pf=[Environment]::GetFolderPath([Environment+SpecialFolder]::ProgramFiles)
    if($pf -ine $env:ProgramFiles -or $r.permit.attempt -cnotmatch '^[a-f0-9]{32}$' -or $r.permit.station -cne $r.stationId -or $r.permit.previousUpdater -cne $r.previous -or $r.permit.version -cne $r.version){throw 'Invalid permit'}
    $root=Join-Path $pf 'F5-DeviceOps-Service'
    $up=Join-Path $root 'updater';$bin=Join-Path $up 'bin';$settings=Join-Path $root 'settings.json';$keyPath=Join-Path $up 'release-public.xml'
    foreach($p in @($pf,$root,(Join-Path $root 'bin'),(Join-Path $pf 'F5-DeviceOps-Agent'),$up,$bin,$settings,$keyPath,(Join-Path $bin 'F5.Updater.dll'))){$null=SafePath $p}
    if((Get-Item -LiteralPath $settings).Length -gt 16384 -or (Get-Item -LiteralPath $keyPath).Length -gt 4096){throw 'Metadata size'}
    if((Get-Content -LiteralPath $settings -Raw | ConvertFrom-Json).id -cne $r.stationId){throw 'Registration mismatch'}
    if([Reflection.AssemblyName]::GetAssemblyName((Join-Path $bin 'F5.Updater.dll')).Version.ToString(3) -cne $r.previous){throw 'Previous version changed'}
    foreach($part in @((Join-Path $root 'bin\F5.Service.dll'),(Join-Path $pf 'F5-DeviceOps-Agent\F5.Agent.dll'))){if(-not (SafePath $part) -or [Reflection.AssemblyName]::GetAssemblyName($part).Version.ToString(3) -cne $r.permit.previous){throw 'Previous components changed'}}
    $key=Get-Content -LiteralPath $keyPath -Raw
    $xmlSettings=[Xml.XmlReaderSettings]::new();$xmlSettings.DtdProcessing=[Xml.DtdProcessing]::Prohibit;$xmlSettings.XmlResolver=$null;$xmlSettings.MaxCharactersInDocument=4096
    $reader=[Xml.XmlReader]::Create([IO.StringReader]::new($key),$xmlSettings)
    try{$xml=[Xml.XmlDocument]::new();$xml.XmlResolver=$null;$xml.Load($reader)}finally{$reader.Dispose()}
    $nodes=@($xml.DocumentElement.ChildNodes | Where-Object NodeType -eq 'Element')
    if($xml.DocumentElement.Name -cne 'RSAKeyValue' -or $nodes.Count -ne 2 -or @($nodes|Where-Object Name -ceq 'Modulus').Count -ne 1 -or @($nodes|Where-Object Name -ceq 'Exponent').Count -ne 1){throw 'Public key required'}
    $rsa=[Security.Cryptography.RSACryptoServiceProvider]::new(3072);$rsa.PersistKeyInCsp=$false;$rsa.FromXmlString($xml.OuterXml)
    if(-not $rsa.PublicOnly -or $rsa.KeySize -lt 3072 -or $rsa.KeySize -gt 4096){throw 'Invalid public key'}
    $sha=[Security.Cryptography.SHA256]::Create()
    try{if((Hex ($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($rsa.ToXmlString($false))))) -ine $r.keyFingerprint){throw 'Release key mismatch'}}finally{$sha.Dispose()}
    [Console]::WriteLine('F5:LEGACY-IDENTITY')
    $metadata=Frame 22000;$signature=Frame 1400
    if($metadata.Length -gt 16384 -or $signature.Length -gt 1024 -or -not $rsa.VerifyData($metadata,[Security.Cryptography.CryptoConfig]::MapNameToOID('SHA256'),$signature)){throw 'Transition signature'}
    $m=[Text.Encoding]::UTF8.GetString($metadata)|ConvertFrom-Json
    if($m.schema -ne 1 -or $m.purpose -cne 'f5-legacy-station-transition' -or $m.version -cne $r.version -or $m.architecture -cne 'win-x64' -or $m.size -ne $r.size -or $m.sha256 -notmatch '^[A-Fa-f0-9]{64}$' -or $m.updaterHash -notmatch '^[A-Fa-f0-9]{64}$'){throw 'Invalid signed manifest'}
    if($m.sha256 -ine $r.permit.kitSha256){throw 'Permit archive digest'}
    EmitEvidence
    if([Console]::In.ReadLine() -cne 'F5:STAGE'){throw 'No staging authorization'}
    $path=Join-Path $pf ('F5-Legacy-Transition-'+$r.permit.attempt)
    if(Test-Path -LiteralPath $path){throw 'Existing stage'}
    $acl=[Security.AccessControl.DirectorySecurity]::new();$acl.SetAccessRuleProtection($true,$false)
    $acl.SetOwner([Security.Principal.SecurityIdentifier]::new('S-1-5-32-544'))
    foreach($sid in @('S-1-5-18','S-1-5-32-544')){$acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new([Security.Principal.SecurityIdentifier]::new($sid),'FullControl','ContainerInherit,ObjectInherit','None','Allow'))}
    [IO.Directory]::CreateDirectory($path,$acl)|Out-Null;$stage=$path
    [IO.File]::WriteAllBytes((Join-Path $stage 'transition.json'),$metadata);[IO.File]::WriteAllBytes((Join-Path $stage 'transition.sig'),$signature)
    $zip=Join-Path $stage 'transition.zip'
    $f=[IO.File]::Open($zip,'CreateNew','Write','None')
    try{
        while($true){
            $line=[Console]::In.ReadLine()
            if($line -eq 'F5:END'){break}
            if(-not $line -or $line.Length -gt 65536){throw 'Invalid chunk'}
            $bytes=[Convert]::FromBase64String($line)
            if($f.Length+$bytes.Length -gt $m.size){throw 'Size exceeded'}
            $f.Write($bytes,0,$bytes.Length)
        }
        if($f.Length -ne $m.size){throw 'Size mismatch'}
    }finally{$f.Dispose()}
    if((Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash -ine $m.sha256){throw 'Archive digest'}
    # The server has independently checked paths and tree digest in these exact signed bytes.
    EmitEvidence
    if([Console]::In.ReadLine() -cne 'F5:APPLY'){throw 'No final authorization'}
    $kit=Join-Path $stage 'kit'
    Expand-Archive -LiteralPath $zip -DestinationPath $kit
    # Compare every extracted byte against the already verified signed archive before launching any DLL.
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive=[IO.Compression.ZipFile]::OpenRead($zip);$hash=[Security.Cryptography.SHA256]::Create()
    try{
        $null=SafePath $kit;foreach($dir in @(Get-ChildItem -LiteralPath $kit -Directory -Recurse -Force)){if($dir.Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Linked extracted directory'}}
        $files=@(Get-ChildItem -LiteralPath $kit -File -Recurse -Force)
        if($files.Count -ne $archive.Entries.Count){throw 'Extracted file count'}
        foreach($entry in $archive.Entries){
            $file=Join-Path $kit ($entry.FullName.Replace('/','\'))
            $item=SafePath $file;if($item.PSIsContainer -or $item.Length -ne $entry.Length){throw 'Extracted entry'}
            $left=$entry.Open();$right=[IO.File]::OpenRead($file)
            try{if((Hex ($hash.ComputeHash($left))) -cne (Hex ($hash.ComputeHash($right)))){throw 'Extracted digest'}}finally{$left.Dispose();$right.Dispose()}
        }
    }finally{$archive.Dispose();$hash.Dispose()}
    $context=Get-F5LegacyContext
    if(-not $context.noUser -or $context.bootId -cne $r.permit.context.bootId -or ($context.volumes -join ',') -cne ($r.permit.context.volumes -join ',')){throw 'Context changed'}
    $setup=Join-Path $stage 'kit\agent\F5.Agent.exe'
    $start=[Diagnostics.ProcessStartInfo]::new();$start.FileName=$setup;$start.WorkingDirectory=[IO.Path]::GetDirectoryName($setup)
    $start.Arguments="--managed-legacy-transition"
    $start.UseShellExecute=$false;$start.RedirectStandardOutput=$true;$start.RedirectStandardError=$true;$start.RedirectStandardInput=$true
    $p=[Diagnostics.Process]::Start($start)
    try{
        $output=$p.StandardOutput.ReadToEndAsync();$errors=$p.StandardError.ReadToEndAsync()
        $p.StandardInput.Write(($r.permit|ConvertTo-Json -Depth 8 -Compress));$p.StandardInput.Close()
        if(-not $p.WaitForExit(600000)){$stage=$null;throw 'Unknown replacement outcome; staging retained'}
        $result=$output.GetAwaiter().GetResult();$null=$errors.GetAwaiter().GetResult()
        if($p.ExitCode -eq 4 -and ($result -split '\r?\n') -contains 'F5:LEGACY-TRANSITION-ROLLED-BACK'){[Console]::WriteLine('F5:LEGACY-ROLLED-BACK');$rc=4;throw 'Confirmed rollback'}
        if($p.ExitCode -ne 0 -or ($result -split '\r?\n') -notcontains ('F5:LEGACY-TRANSITION-COMMITTED|'+$m.version)){throw 'Replacement not confirmed'}
    }finally{$p.Dispose()}
    if([Reflection.AssemblyName]::GetAssemblyName((Join-Path $bin 'F5.Updater.dll')).Version.ToString(3) -cne $r.version){throw 'Readback mismatch'}
    foreach($p in @((Join-Path $root 'bin\F5.Service.dll'),(Join-Path $pf 'F5-DeviceOps-Agent\F5.Agent.dll'))){if([Reflection.AssemblyName]::GetAssemblyName($p).Version.ToString(3) -cne $r.version){throw 'Component readback mismatch'}}
    [Console]::WriteLine('F5:LEGACY-COMMITTED|'+$r.version);$rc=0
}catch{if($rc -ne 4){$rc=1}}finally{
    if($rsa){$rsa.Dispose()}
    if($stage){try{Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction Stop}catch{$rc=1}}
}
exit ([int]$rc)
""";
}
