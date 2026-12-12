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
    // Fingerprint the actual SSH wire-format key, not its optional comment.
    internal static string? PublicKeyFingerprint(string? expected,string? derived){
        try{
            if(expected==null||derived==null)return null;
            var a=SshManagement.Validate(new("admin",expected.Trim())).PublicKey.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
            var b=SshManagement.Validate(new("admin",derived.Trim())).PublicKey.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
            if(a.Length<2||b.Length<2||a[0]!="ssh-ed25519"||b[0]!=a[0])return null;
            var left=Convert.FromBase64String(a[1]);var right=Convert.FromBase64String(b[1]);
            if(!CryptographicOperations.FixedTimeEquals(left,right))return null;
            return Convert.ToHexString(SHA256.HashData(left));
        }catch{return null;}
    }
    /// <summary>Проверяет штатным ssh-keygen соответствие защищённой пары без вывода закрытого ключа.</summary>
    internal static async Task<string?> VerifyInitializationIdentity(CancellationToken ct){
        if(!OperatingSystem.IsWindows()||OpenSshClientSetup.State()!="ready")return null;
        try{
            var cfg=Settings();
            var expected=SuggestedPublicKey();if(expected==null)return null;
            var exe=LocalFile(Path.Combine(Environment.SystemDirectory,"OpenSSH","ssh-keygen.exe"),100*1024*1024);
            var start=new ProcessStartInfo(exe){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
            foreach(var arg in new[]{"-y","-P","","-f",cfg.Identity})start.ArgumentList.Add(arg);
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromSeconds(10));
            using var p=Process.Start(start)??throw new IOException("SSH identity check unavailable");
            p.StandardInput.Close();
            try{
                var output=p.StandardOutput.ReadToEndAsync(timeout.Token);var errors=p.StandardError.ReadToEndAsync(timeout.Token);
                await p.WaitForExitAsync(timeout.Token);var derived=await output;_ = await errors;
                if(p.ExitCode!=0||derived.Length>1024||!string.Equals(expected,SuggestedPublicKey(),StringComparison.Ordinal))return null;
                return PublicKeyFingerprint(expected,derived);
            }catch{try{if(!p.HasExited)p.Kill(true);}catch{}throw;}
        }catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
        catch{return null;}
    }
    internal static void InitializationIdentitySelfTest(){
        static string Key(byte seed){
            byte[] blob=[0,0,0,11,..Encoding.ASCII.GetBytes("ssh-ed25519"),0,0,0,32,..Enumerable.Repeat(seed,32)];
            return "ssh-ed25519 "+Convert.ToBase64String(blob);
        }
        var a=Key(1);var b=Key(2);var fingerprint=PublicKeyFingerprint(a+" comment",a+" another");
        if(fingerprint is not {Length:64}||PublicKeyFingerprint(a,b)!=null||PublicKeyFingerprint(a,"invalid")!=null||PublicKeyFingerprint(null,a)!=null)
            throw new Exception("SSH initialization identity comparison failed");
        Console.WriteLine("PASS: SSH initialization public key identity and fingerprint");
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
    static ProcessStartInfo Start(Config cfg,string pinned,string ip,string user,bool probe=false,bool diagnostics=false,bool updaterTransition=false){
        if(!Regex.IsMatch(user,@"\A[a-zA-Z0-9][a-zA-Z0-9_.-]{0,19}\z")||!SshManagement.PrivateIp(ip))throw new InvalidDataException("Некорректный SSH адрес или пользователь.");
        var p=new ProcessStartInfo(cfg.Exe){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,StandardInputEncoding=new UTF8Encoding(false)};
        string path=pinned.Replace('\\','/');
        foreach(var a in new[]{"-F","none","-T","-o","StrictHostKeyChecking=yes","-o","UserKnownHostsFile=\""+path+"\"","-o","GlobalKnownHostsFile=none","-o","HostKeyAlgorithms=ssh-ed25519","-o","UpdateHostKeys=no","-o","BatchMode=yes","-o","IdentitiesOnly=yes","-o","IdentityAgent=none","-o","PasswordAuthentication=no","-o","KbdInteractiveAuthentication=no","-o","PreferredAuthentications=publickey","-o","ClearAllForwardings=yes","-o","ForwardAgent=no","-o","PermitLocalCommand=no","-o","ConnectTimeout=10","-o","ServerAliveInterval=15","-o","ServerAliveCountMax=3","-i",cfg.Identity,"-l",user,ip,"powershell.exe -NoLogo -NoProfile -NonInteractive -EncodedCommand "+Convert.ToBase64String(Encoding.Unicode.GetBytes(updaterTransition?UpdaterTransitionBridge:diagnostics?DiagnosticBridge:probe?ProbeBridge:Bridge))})p.ArgumentList.Add(a);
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
    internal record ComponentDiagnostic(string Service,string AgentFiles,string ServiceFiles,string? AgentSha256=null,string? ServiceSha256=null,string? UpdaterSha256=null,string? UpdaterVersion=null,string InteractiveLogons="unknown");
    static bool HashEvidence(string value)=>value is "missing" or "unsafe" or "unavailable"||Regex.IsMatch(value,@"\A[A-F0-9]{64}\z");
    internal static ComponentDiagnostic? ParseDiagnostic(string? raw){
        var parts=raw?.Trim().Split('|');
        if(parts==null||parts.Length!=9||parts[0]!="F5:DIAGNOSTIC"||
           parts[1] is not ("running" or "stopped" or "missing" or "other")||
           parts[2] is not ("present" or "missing" or "unsafe")||
           parts[3] is not ("present" or "missing" or "unsafe")||!HashEvidence(parts[4])||!HashEvidence(parts[5])||!HashEvidence(parts[6])||parts[7]!="unknown"&&!Releases.ValidVersion(parts[7])||parts[8] is not ("present" or "not-observed" or "unknown"))return null;
        return new(parts[1],parts[2],parts[3],parts[4],parts[5],parts[6],parts[7]=="unknown"?null:parts[7],parts[8]);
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
            await Line(enrollment);
            progress("SSH: передача проверенного комплекта",45);
            var buffer=new byte[48*1024];int n;while((n=await f.ReadAsync(buffer,ct.Token))>0)await Line(Convert.ToBase64String(buffer,0,n));
            await Line("F5:END");proc.StandardInput.Close();
            await proc.WaitForExitAsync(ct.Token);await output;_ = await errors;return proc.ExitCode;
        }catch{try{if(!proc.HasExited)proc.Kill(true);}catch{}throw;}
    }
    // The local archive remains open without write sharing from verification through delivery.
    internal static async Task<bool> ReplaceUpdater(string dataDir,StationSshTrust.Candidate row,string previous,string key,Func<bool> allowed,CancellationToken ct){
        if(!allowed()||!SshManagement.OnLink(row.Ip)||!Guid.TryParseExact(row.Id,"N",out _)||
            StationPreparation.NormalizeHost(new(row.Machine,row.HostPublicKey,row.ServerPublicKey,row.AdminUser))==null)return false;
        if(!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("F5_SSH_KNOWN_HOSTS_FILE")))return false;
        var cfg=Settings();
        if(SuggestedPublicKey()!=row.ServerPublicKey||!CandidateCompatible(row.Ip,row.HostPublicKey,File.ReadLines(cfg.KnownHosts)))return false;
        var dir=Path.Combine(dataDir,"updater-transitions",ReleaseVersion.Current);
        byte[] Metadata(string name,int max){
            var path=Path.Combine(dir,name);
            for(string? p=Path.GetFullPath(path);p!=null;p=Path.GetDirectoryName(p))
                if((File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0)throw new IOException("Linked transition file");
            using var f=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
            if(f.Length<1||f.Length>max)throw new IOException("Transition metadata size");
            var bytes=new byte[(int)f.Length];f.ReadExactly(bytes);return bytes;
        }
        var manifest=Metadata("transition.json",16384);var signature=Metadata("transition.sig",1024);
        var m=UpdaterTransitionKit.VerifyManifest(manifest,signature,key,ReleaseVersion.Current);
        var archivePath=Path.Combine(dir,"transition.zip");
        if((File.GetAttributes(archivePath)&FileAttributes.ReparsePoint)!=0)throw new IOException("Linked transition archive");
        using var archive=new FileStream(archivePath,FileMode.Open,FileAccess.Read,FileShare.Read);
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromMinutes(25));var token=timeout.Token;
        await Task.Run(()=>UpdaterTransitionKit.VerifyArchive(archive,m,token),token);
        if(!allowed())return false;
        var stage=Path.Combine(dataDir,"deployment-stage","updater-transition-"+Guid.NewGuid().ToString("N"));
        try{
            Directory.CreateDirectory(stage);var pinned=Path.Combine(stage,"known-hosts");
            File.WriteAllText(pinned,row.Ip+" "+row.HostPublicKey+Environment.NewLine,new UTF8Encoding(false));
            using var proc=Process.Start(Start(cfg,pinned,row.Ip,row.AdminUser,updaterTransition:true))??throw new IOException("SSH unavailable");
            var errors=ProbeOutput(proc.StandardError,token);
            async Task Line(string line)=>await proc.StandardInput.WriteLineAsync(line.AsMemory(),token);
            try{
                await Line(Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(new{stationId=row.Id,machine=row.Machine,ip=row.Ip,previous,version=m.Version,keyFingerprint=ReleaseTrust.Fingerprint(key),size=m.Size},Json)));
                await proc.StandardInput.FlushAsync(token);
                if(await proc.StandardOutput.ReadLineAsync(token)!="F5:UPDATER-IDENTITY"||!allowed())return false;
                await Line(Convert.ToBase64String(manifest));await Line(Convert.ToBase64String(signature));
                var buffer=new byte[48*1024];int n;while((n=await archive.ReadAsync(buffer,token))>0)await Line(Convert.ToBase64String(buffer,0,n));
                await Line("F5:END");await proc.StandardInput.FlushAsync(token);
                if(await proc.StandardOutput.ReadLineAsync(token)!="F5:UPDATER-VERIFIED"||!allowed())return false;
                await Line("F5:APPLY");proc.StandardInput.Close();
                var result=ProbeOutput(proc.StandardOutput,token);
                await proc.WaitForExitAsync(token);
                return proc.ExitCode==0&&(await result)?.Trim()=="F5:UPDATER-REPLACED|"+m.Version&&await errors!=null;
            }finally{try{if(!proc.HasExited)proc.Kill(true);}catch{}}
        }finally{try{if(Directory.Exists(stage))Directory.Delete(stage,true);}catch{}}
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
        if(ParseDiagnostic("F5:DIAGNOSTIC|running|present|present|"+new string('A',64)+"|missing|unsafe|unknown|present") is not {Service:"running",AgentFiles:"present",ServiceFiles:"present",ServiceSha256:"missing",UpdaterSha256:"unsafe",InteractiveLogons:"present"}||
           ParseDiagnostic("F5:DIAGNOSTIC|running|present|present|missing|missing|missing|unknown|not-observed") is not {InteractiveLogons:"not-observed"}||
           ParseDiagnostic("F5:DIAGNOSTIC|running|present|present|missing|missing|missing|unknown|unknown") is not {InteractiveLogons:"unknown"}||
           ParseDiagnostic("F5:DIAGNOSTIC|running|present|present|missing|missing|missing|unknown|idle")!=null||
           ParseDiagnostic("F5:DIAGNOSTIC|running|present|arbitrary")!=null||
           ParseDiagnostic("F5:DIAGNOSTIC|running|present|present|bad|missing|unsafe|unknown|present")!=null||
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
            function FolderState($name){
                $dir=Join-Path $env:ProgramFiles $name
                if(-not (Test-Path -LiteralPath $dir)){return 'missing'}
                $item=Get-Item -LiteralPath $dir -Force -ErrorAction Stop
                if(-not $item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)){return 'unsafe'}
                return 'present'
            }
            function ExeHash([string[]]$segments){
                try{
                    $current=$env:ProgramFiles
                    foreach($segment in $segments){
                        $current=Join-Path $current $segment
                        if(-not (Test-Path -LiteralPath $current)){return 'missing'}
                        $item=Get-Item -LiteralPath $current -Force -ErrorAction Stop
                        if($item.Attributes -band [IO.FileAttributes]::ReparsePoint){return 'unsafe'}
                    }
                    if($item.PSIsContainer -or $item.Length -lt 1 -or $item.Length -gt 268435456){return 'unsafe'}
                    $hash=(Get-FileHash -LiteralPath $current -Algorithm SHA256 -ErrorAction Stop).Hash
                    if($hash -cmatch '^[A-F0-9]{64}$'){return $hash}
                    return 'unavailable'
                }catch{return 'unavailable'}
            }
            function UpdaterVersion{
                try{
                    $current=$env:ProgramFiles
                    foreach($segment in @('F5-DeviceOps-Service','updater','bin','F5.Updater.dll')){
                        $current=Join-Path $current $segment
                        $item=Get-Item -LiteralPath $current -Force -ErrorAction Stop
                        if($item.Attributes -band [IO.FileAttributes]::ReparsePoint){return 'unknown'}
                    }
                    if($item.PSIsContainer -or $item.Length -lt 1 -or $item.Length -gt 67108864){return 'unknown'}
                    $assembly=[Reflection.AssemblyName]::GetAssemblyName($current)
                    if($assembly.Name -cne 'F5.Updater'){return 'unknown'}
                    $v=$assembly.Version.ToString(3)
                    if($v -cmatch '^[0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5}$'){return $v}
                }catch{}
                return 'unknown'
            }
            function InteractiveLogons{
                # This is deliberately conservative, not a proof of an idle PC.
                # Never return account names, logon identifiers or session details.
                try{
                    $sessions=@(Get-CimInstance -ClassName Win32_LogonSession -Filter 'LogonType = 2 OR LogonType = 7 OR LogonType = 10 OR LogonType = 11 OR LogonType = 12 OR LogonType = 13' -OperationTimeoutSec 5 -ErrorAction Stop)
                    if($sessions.Count -gt 0){return 'present'}
                    return 'not-observed'
                }catch{return 'unknown'}
            }
            $svc=Get-Service -Name F5DeviceOpsService -ErrorAction SilentlyContinue
            $state=if($null -eq $svc){'missing'}elseif($svc.Status -eq 'Running'){'running'}elseif($svc.Status -eq 'Stopped'){'stopped'}else{'other'}
            [Console]::WriteLine(('F5:DIAGNOSTIC|'+$state+'|'+(FolderState 'F5-DeviceOps-Agent')+'|'+(FolderState 'F5-DeviceOps-Service')+'|'+(ExeHash @('F5-DeviceOps-Agent','F5.Agent.exe'))+'|'+(ExeHash @('F5-DeviceOps-Service','bin','F5.Service.exe'))+'|'+(ExeHash @('F5-DeviceOps-Service','updater','bin','F5.Updater.exe'))+'|'+(UpdaterVersion)+'|'+(InteractiveLogons)))
        }else{exit 1}
    }else{[Console]::WriteLine('F5:READ-ONLY')}
    exit 0
}catch{exit 1}
""";
    const string UpdaterTransitionBridge="""
$ErrorActionPreference='Stop'
$ProgressPreference='SilentlyContinue'
$stage=$null;$rc=1;$rsa=$null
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
    [Console]::WriteLine('F5:INSTALL')
    $setup=Join-Path $stage 'kit\agent\F5.Agent.exe'
    if($enrollment.Length -lt 5 -or $enrollment.Length -gt 8196){throw 'Invalid installation frame'}
    $start=[Diagnostics.ProcessStartInfo]::new()
    $start.FileName=$setup
    $start.WorkingDirectory=[IO.Path]::GetDirectoryName($setup)
    $start.Arguments='--managed-install-stdin'
    $start.UseShellExecute=$false
    $start.RedirectStandardInput=$true
    $p=[Diagnostics.Process]::Start($start)
    try{
      $p.StandardInput.BaseStream.Write($enrollment,0,$enrollment.Length)
      $p.StandardInput.BaseStream.Flush()
      $p.StandardInput.Close()
      $p.WaitForExit()
      $rc=$p.ExitCode
    }finally{[Array]::Clear($enrollment,0,$enrollment.Length);$p.Dispose()}
}catch{$rc=1}finally{
    if($stage){try{Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction Stop;if($rc -eq 0){[Console]::WriteLine('F5:CLEANUP')}}catch{$rc=1}}
}
exit ([int]$rc)
""";
}
 -or $r.machine -notmatch '^[a-zA-Z0-9][a-zA-Z0-9-]{0,14}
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
    [Console]::WriteLine('F5:INSTALL')
    $setup=Join-Path $stage 'kit\agent\F5.Agent.exe'
    if($enrollment.Length -lt 5 -or $enrollment.Length -gt 8196){throw 'Invalid installation frame'}
    $start=[Diagnostics.ProcessStartInfo]::new()
    $start.FileName=$setup
    $start.WorkingDirectory=[IO.Path]::GetDirectoryName($setup)
    $start.Arguments='--managed-install-stdin'
    $start.UseShellExecute=$false
    $start.RedirectStandardInput=$true
    $p=[Diagnostics.Process]::Start($start)
    try{
      $p.StandardInput.BaseStream.Write($enrollment,0,$enrollment.Length)
      $p.StandardInput.BaseStream.Flush()
      $p.StandardInput.Close()
      $p.WaitForExit()
      $rc=$p.ExitCode
    }finally{[Array]::Clear($enrollment,0,$enrollment.Length);$p.Dispose()}
}catch{$rc=1}finally{
    if($stage){try{Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction Stop;if($rc -eq 0){[Console]::WriteLine('F5:CLEANUP')}}catch{$rc=1}}
}
exit ([int]$rc)
""";
}
 -or
       $r.previous -notmatch '^[0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5}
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
    [Console]::WriteLine('F5:INSTALL')
    $setup=Join-Path $stage 'kit\agent\F5.Agent.exe'
    if($enrollment.Length -lt 5 -or $enrollment.Length -gt 8196){throw 'Invalid installation frame'}
    $start=[Diagnostics.ProcessStartInfo]::new()
    $start.FileName=$setup
    $start.WorkingDirectory=[IO.Path]::GetDirectoryName($setup)
    $start.Arguments='--managed-install-stdin'
    $start.UseShellExecute=$false
    $start.RedirectStandardInput=$true
    $p=[Diagnostics.Process]::Start($start)
    try{
      $p.StandardInput.BaseStream.Write($enrollment,0,$enrollment.Length)
      $p.StandardInput.BaseStream.Flush()
      $p.StandardInput.Close()
      $p.WaitForExit()
      $rc=$p.ExitCode
    }finally{[Array]::Clear($enrollment,0,$enrollment.Length);$p.Dispose()}
}catch{$rc=1}finally{
    if($stage){try{Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction Stop;if($rc -eq 0){[Console]::WriteLine('F5:CLEANUP')}}catch{$rc=1}}
}
exit ([int]$rc)
""";
}
 -or $r.version -notmatch '^1\.[0-9]{1,5}\.[0-9]{1,5}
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
    [Console]::WriteLine('F5:INSTALL')
    $setup=Join-Path $stage 'kit\agent\F5.Agent.exe'
    if($enrollment.Length -lt 5 -or $enrollment.Length -gt 8196){throw 'Invalid installation frame'}
    $start=[Diagnostics.ProcessStartInfo]::new()
    $start.FileName=$setup
    $start.WorkingDirectory=[IO.Path]::GetDirectoryName($setup)
    $start.Arguments='--managed-install-stdin'
    $start.UseShellExecute=$false
    $start.RedirectStandardInput=$true
    $p=[Diagnostics.Process]::Start($start)
    try{
      $p.StandardInput.BaseStream.Write($enrollment,0,$enrollment.Length)
      $p.StandardInput.BaseStream.Flush()
      $p.StandardInput.Close()
      $p.WaitForExit()
      $rc=$p.ExitCode
    }finally{[Array]::Clear($enrollment,0,$enrollment.Length);$p.Dispose()}
}catch{$rc=1}finally{
    if($stage){try{Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction Stop;if($rc -eq 0){[Console]::WriteLine('F5:CLEANUP')}}catch{$rc=1}}
}
exit ([int]$rc)
""";
}
 -or
       [version]$r.previous -ge [version]$r.version -or $r.keyFingerprint -notmatch '^[A-Fa-f0-9]{64}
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
    [Console]::WriteLine('F5:INSTALL')
    $setup=Join-Path $stage 'kit\agent\F5.Agent.exe'
    if($enrollment.Length -lt 5 -or $enrollment.Length -gt 8196){throw 'Invalid installation frame'}
    $start=[Diagnostics.ProcessStartInfo]::new()
    $start.FileName=$setup
    $start.WorkingDirectory=[IO.Path]::GetDirectoryName($setup)
    $start.Arguments='--managed-install-stdin'
    $start.UseShellExecute=$false
    $start.RedirectStandardInput=$true
    $p=[Diagnostics.Process]::Start($start)
    try{
      $p.StandardInput.BaseStream.Write($enrollment,0,$enrollment.Length)
      $p.StandardInput.BaseStream.Flush()
      $p.StandardInput.Close()
      $p.WaitForExit()
      $rc=$p.ExitCode
    }finally{[Array]::Clear($enrollment,0,$enrollment.Length);$p.Dispose()}
}catch{$rc=1}finally{
    if($stage){try{Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction Stop;if($rc -eq 0){[Console]::WriteLine('F5:CLEANUP')}}catch{$rc=1}}
}
exit ([int]$rc)
""";
}
 -or $r.size -lt 1 -or $r.size -gt 1073741824){throw 'Invalid request'}
    if($env:COMPUTERNAME -ine $r.machine -or -not (Get-NetIPAddress -AddressFamily IPv4 | Where-Object IPAddress -eq $r.ip)){throw 'Identity mismatch'}
    if((Get-CimInstance -ClassName Win32_OperatingSystem -ErrorAction Stop).ProductType -ne 1){throw 'Windows workstation required'}
    if(-not ([Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)){throw 'Administrator required'}
    $root=Join-Path $env:ProgramFiles 'F5-DeviceOps-Service'
    $up=Join-Path $root 'updater';$bin=Join-Path $up 'bin';$settings=Join-Path $root 'settings.json';$keyPath=Join-Path $up 'release-public.xml'
    foreach($p in @($env:ProgramFiles,$root,$up,$bin,$settings,$keyPath,(Join-Path $bin 'F5.Updater.dll'))){$null=SafePath $p}
    if((Get-Item -LiteralPath $settings).Length -gt 16384 -or (Get-Item -LiteralPath $keyPath).Length -gt 4096){throw 'Metadata size'}
    if((Get-Content -LiteralPath $settings -Raw | ConvertFrom-Json).id -cne $r.stationId){throw 'Registration mismatch'}
    if([Reflection.AssemblyName]::GetAssemblyName((Join-Path $bin 'F5.Updater.dll')).Version.ToString(3) -cne $r.previous){throw 'Previous version changed'}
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
    [Console]::WriteLine('F5:UPDATER-IDENTITY')
    $metadata=Frame 22000;$signature=Frame 1400
    if($metadata.Length -gt 16384 -or $signature.Length -gt 1024 -or -not $rsa.VerifyData($metadata,[Security.Cryptography.CryptoConfig]::MapNameToOID('SHA256'),$signature)){throw 'Transition signature'}
    $m=[Text.Encoding]::UTF8.GetString($metadata)|ConvertFrom-Json
    if($m.schema -ne 1 -or $m.purpose -cne 'f5-updater-transition' -or $m.version -cne $r.version -or $m.architecture -cne 'win-x64' -or $m.size -ne $r.size -or $m.sha256 -notmatch '^[A-Fa-f0-9]{64}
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
    [Console]::WriteLine('F5:INSTALL')
    $setup=Join-Path $stage 'kit\agent\F5.Agent.exe'
    if($enrollment.Length -lt 5 -or $enrollment.Length -gt 8196){throw 'Invalid installation frame'}
    $start=[Diagnostics.ProcessStartInfo]::new()
    $start.FileName=$setup
    $start.WorkingDirectory=[IO.Path]::GetDirectoryName($setup)
    $start.Arguments='--managed-install-stdin'
    $start.UseShellExecute=$false
    $start.RedirectStandardInput=$true
    $p=[Diagnostics.Process]::Start($start)
    try{
      $p.StandardInput.BaseStream.Write($enrollment,0,$enrollment.Length)
      $p.StandardInput.BaseStream.Flush()
      $p.StandardInput.Close()
      $p.WaitForExit()
      $rc=$p.ExitCode
    }finally{[Array]::Clear($enrollment,0,$enrollment.Length);$p.Dispose()}
}catch{$rc=1}finally{
    if($stage){try{Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction Stop;if($rc -eq 0){[Console]::WriteLine('F5:CLEANUP')}}catch{$rc=1}}
}
exit ([int]$rc)
""";
}
 -or $m.updaterHash -notmatch '^[A-Fa-f0-9]{64}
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
    [Console]::WriteLine('F5:INSTALL')
    $setup=Join-Path $stage 'kit\agent\F5.Agent.exe'
    if($enrollment.Length -lt 5 -or $enrollment.Length -gt 8196){throw 'Invalid installation frame'}
    $start=[Diagnostics.ProcessStartInfo]::new()
    $start.FileName=$setup
    $start.WorkingDirectory=[IO.Path]::GetDirectoryName($setup)
    $start.Arguments='--managed-install-stdin'
    $start.UseShellExecute=$false
    $start.RedirectStandardInput=$true
    $p=[Diagnostics.Process]::Start($start)
    try{
      $p.StandardInput.BaseStream.Write($enrollment,0,$enrollment.Length)
      $p.StandardInput.BaseStream.Flush()
      $p.StandardInput.Close()
      $p.WaitForExit()
      $rc=$p.ExitCode
    }finally{[Array]::Clear($enrollment,0,$enrollment.Length);$p.Dispose()}
}catch{$rc=1}finally{
    if($stage){try{Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction Stop;if($rc -eq 0){[Console]::WriteLine('F5:CLEANUP')}}catch{$rc=1}}
}
exit ([int]$rc)
""";
}
){throw 'Invalid signed manifest'}
    $path=Join-Path $env:ProgramFiles ('F5-Updater-Transition-'+[guid]::NewGuid().ToString('N'))
    if(Test-Path -LiteralPath $path){throw 'Existing stage'}
    $acl=[Security.AccessControl.DirectorySecurity]::new();$acl.SetAccessRuleProtection($true,$false)
    $acl.SetOwner([Security.Principal.SecurityIdentifier]::new('S-1-5-32-544'))
    foreach($sid in @('S-1-5-18','S-1-5-32-544')){$acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new([Security.Principal.SecurityIdentifier]::new($sid),'FullControl','ContainerInherit,ObjectInherit','None','Allow'))}
    [IO.Directory]::CreateDirectory($path,$acl)|Out-Null;$stage=$path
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
    [Console]::WriteLine('F5:UPDATER-VERIFIED')
    if([Console]::In.ReadLine() -cne 'F5:APPLY'){throw 'No final authorization'}
    Expand-Archive -LiteralPath $zip -DestinationPath (Join-Path $stage 'kit')
    $setup=Join-Path $stage 'kit\agent\F5.Agent.exe'
    $start=[Diagnostics.ProcessStartInfo]::new();$start.FileName=$setup;$start.WorkingDirectory=[IO.Path]::GetDirectoryName($setup)
    $start.Arguments="--managed-updater-replace $($r.stationId) $($r.previous) $($r.keyFingerprint) $($m.updaterHash)"
    $start.UseShellExecute=$false
    $p=[Diagnostics.Process]::Start($start)
    try{if(-not $p.WaitForExit(600000)){throw 'Unknown replacement outcome'};if($p.ExitCode -ne 0){throw 'Replacement not confirmed'}}finally{$p.Dispose()}
    if([Reflection.AssemblyName]::GetAssemblyName((Join-Path $bin 'F5.Updater.dll')).Version.ToString(3) -cne $r.version){throw 'Readback mismatch'}
    [Console]::WriteLine('F5:UPDATER-REPLACED|'+$r.version);$rc=0
}catch{$rc=1}finally{
    if($rsa){$rsa.Dispose()}
    if($stage){try{Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction Stop}catch{$rc=1}}
}
exit ([int]$rc)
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
    [Console]::WriteLine('F5:INSTALL')
    $setup=Join-Path $stage 'kit\agent\F5.Agent.exe'
    if($enrollment.Length -lt 5 -or $enrollment.Length -gt 8196){throw 'Invalid installation frame'}
    $start=[Diagnostics.ProcessStartInfo]::new()
    $start.FileName=$setup
    $start.WorkingDirectory=[IO.Path]::GetDirectoryName($setup)
    $start.Arguments='--managed-install-stdin'
    $start.UseShellExecute=$false
    $start.RedirectStandardInput=$true
    $p=[Diagnostics.Process]::Start($start)
    try{
      $p.StandardInput.BaseStream.Write($enrollment,0,$enrollment.Length)
      $p.StandardInput.BaseStream.Flush()
      $p.StandardInput.Close()
      $p.WaitForExit()
      $rc=$p.ExitCode
    }finally{[Array]::Clear($enrollment,0,$enrollment.Length);$p.Dispose()}
}catch{$rc=1}finally{
    if($stage){try{Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction Stop;if($rc -eq 0){[Console]::WriteLine('F5:CLEANUP')}}catch{$rc=1}}
}
exit ([int]$rc)
""";
}
