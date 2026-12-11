using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace F5.Shared;

// Initial preparation evidence, not proof of end-to-end SSH or wake capability.
// Only the initial installer invokes the probe. Telemetry reads the immutable result.
public record StationPreparationReport(int Schema,string StationId,DateTimeOffset At,string SshPolicy,string SshService,string? Board,string? Bios,string FirmwareProfile,string WakeOnLan);
public static class StationPreparation {
    const string Name="first-preparation.json",RecheckName="preparation-recheck.json";
    static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    sealed record Observation(string SshService,string? Board,string? Bios,string FirmwareProfile,string WakeOnLan);
    const string Script="""
$ErrorActionPreference='Stop'
[Console]::OutputEncoding=[Text.Encoding]::UTF8
$r=@{sshService='unknown';board=$null;bios=$null;firmwareProfile='unknown';wakeOnLan='unknown'}
try{
    $s=@(Get-CimInstance Win32_Service -Filter "Name='sshd'" -ErrorAction Stop)
    if($s.Count -eq 0){$r.sshService='not-detected'}
    elseif($s.Count -eq 1){$r.sshService=switch($s[0].State){'Running'{'running'} 'Stopped'{'stopped'} default{'other'}}}
}catch{}
try{
    $b=@(Get-CimInstance Win32_BaseBoard -ErrorAction Stop)
    if($b.Count -eq 1){$r.board=([string]$b[0].Manufacturer+' '+[string]$b[0].Product).Trim()}
    $v=@(Get-CimInstance Win32_BIOS -ErrorAction Stop)
    if($v.Count -eq 1){$r.bios=[string]$v[0].SMBIOSBIOSVersion}
}catch{}
try{
    $sys=@(Get-CimInstance Win32_ComputerSystem -ErrorAction Stop)
    if($sys.Count -eq 1 -and $sys[0].Manufacturer -ieq 'LENOVO' -and [string]$sys[0].SystemFamily -match '^ThinkCentre(?:\s|$)'){
        $rows=@(Get-CimInstance -Namespace root\wmi -ClassName Lenovo_BiosSetting -ErrorAction Stop |
            Where-Object {([string]$_.CurrentSetting).Split(',')[0] -ieq 'WakeonLAN'})
        if($rows.Count -eq 1){
            $parts=([string]$rows[0].CurrentSetting).Split(',')
            if($parts.Count -eq 2 -and $parts[0] -ieq 'WakeonLAN'){
                if($parts[1] -ieq 'Enabled'){$r.firmwareProfile='lenovo-thinkcentre-wol';$r.wakeOnLan='enabled'}
                elseif($parts[1] -ieq 'Disabled'){$r.firmwareProfile='lenovo-thinkcentre-wol';$r.wakeOnLan='manual-required'}
            }
        }
    }
}catch{}
$r|ConvertTo-Json -Compress -Depth 3
""";
    static bool Text(string? s)=>s==null||s.Length<=256&&!s.Any(char.IsControl);
    public static bool Valid(StationPreparationReport? r)=>r==null||
        r.Schema==1&&Guid.TryParseExact(r.StationId,"N",out var id)&&r.StationId==id.ToString("N")&&r.At> DateTimeOffset.UnixEpoch&&
        r.SshPolicy is ("not-requested" or "configured" or "failed" or "unknown")&&r.SshService is ("unknown" or "not-detected" or "running" or "stopped" or "other")&&
        Text(r.Board)&&Text(r.Bios)&&((r.FirmwareProfile=="unknown"&&r.WakeOnLan=="unknown")||
        (r.FirmwareProfile=="lenovo-thinkcentre-wol"&&r.WakeOnLan is ("enabled" or "manual-required")));
    static string? Clean(string? s)=>string.IsNullOrWhiteSpace(s)?null:new string(s.Where(c=>!char.IsControl(c)).Take(256).ToArray());
    public static StationPreparationReport? Read(string root,string stationId,bool recheck=false){
        try{
            var path=Path.Combine(root,recheck?RecheckName:Name);var info=new FileInfo(path);
            if(!info.Exists||info.Length>8192||(info.Attributes&FileAttributes.ReparsePoint)!=0)return null;
            var r=JsonSerializer.Deserialize<StationPreparationReport>(File.ReadAllText(path),Json);
            return r!=null&&Valid(r)&&r.StationId==stationId?r:null;
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException){return null;}
    }
    static async Task<Observation> Probe(CancellationToken ct){
        var unknown=new Observation("unknown",null,null,"unknown","unknown");
        if(!OperatingSystem.IsWindows())return unknown;
        var exe=Path.Combine(Environment.SystemDirectory,"WindowsPowerShell","v1.0","powershell.exe");
        var start=new ProcessStartInfo(exe){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
        foreach(var a in new[]{"-NoLogo","-NoProfile","-NonInteractive","-EncodedCommand",Convert.ToBase64String(Encoding.Unicode.GetBytes(Script))})start.ArgumentList.Add(a);
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromSeconds(30));
        using var p=Process.Start(start)??throw new IOException("Preparation probe unavailable");
        try{
            p.StandardInput.Close();
            var output=p.StandardOutput.ReadToEndAsync(timeout.Token);var errors=p.StandardError.ReadToEndAsync(timeout.Token);
            await p.WaitForExitAsync(timeout.Token);
            var json=await output;_ = await errors;
            return p.ExitCode==0&&json.Length<=8192?JsonSerializer.Deserialize<Observation>(json,Json)??unknown:unknown;
        }finally{try{if(!p.HasExited)p.Kill(true);}catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}}
    }
    public static async Task<StationPreparationReport?> CaptureInitial(string root,string stationId,string sshPolicy,CancellationToken ct){
        var path=Path.Combine(root,Name);
        if(File.Exists(path))return Read(root,stationId);
        Observation o;
        try{o=await Probe(ct);}catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or OperationCanceledException or System.ComponentModel.Win32Exception){
            o=new("unknown",null,null,"unknown","unknown");
        }
        var report=new StationPreparationReport(1,stationId,DateTimeOffset.UtcNow,sshPolicy,o.SshService,Clean(o.Board),Clean(o.Bios),o.FirmwareProfile,o.WakeOnLan);
        if(!Valid(report))report=report with{SshService="unknown",FirmwareProfile="unknown",WakeOnLan="unknown"};
        if(!Valid(report))return null;
        var temp=Path.Combine(root,Guid.NewGuid().ToString("N")+".preparation.tmp");
        try{
            File.WriteAllText(temp,JsonSerializer.Serialize(report,Json));
            File.Move(temp,path,false);return report;
        }catch(IOException) when(File.Exists(path)){return Read(root,stationId);}
        finally{if(File.Exists(temp))File.Delete(temp);}
    }
    // Only an explicit administrator service job invokes this method. Keep the installation report.
    public static async Task<StationPreparationReport> CaptureRecheck(string root,string stationId,CancellationToken ct){
        var policy=Read(root,stationId)?.SshPolicy??"unknown";
        var o=await Probe(ct);
        var report=new StationPreparationReport(1,stationId,DateTimeOffset.UtcNow,policy,o.SshService,Clean(o.Board),Clean(o.Bios),o.FirmwareProfile,o.WakeOnLan);
        if(!Valid(report))throw new InvalidDataException("Invalid preparation observation");
        var path=Path.Combine(root,RecheckName);var temp=Path.Combine(root,Guid.NewGuid().ToString("N")+".preparation.tmp");
        try{
            if(File.Exists(path)&&(File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new IOException("Unexpected preparation report link");
            File.WriteAllText(temp,JsonSerializer.Serialize(report,Json));
            File.Move(temp,path,true);return report;
        }finally{if(File.Exists(temp))File.Delete(temp);}
    }
    public static void SelfTest(){
        var id=new string('a',32);
        var r=new StationPreparationReport(1,id,DateTimeOffset.UtcNow,"configured","running","LENOVO board","1.0","lenovo-thinkcentre-wol","manual-required");
        if(!Valid(r)||Valid(r with{FirmwareProfile="unknown"})||Valid(r with{SshPolicy="ready"})||Valid(r with{WakeOnLan="unsupported"})||Valid(r with{Board="x\n"})||Valid(r with{StationId="other"}))throw new Exception("Station preparation validation");
        var dir=Path.Combine(Path.GetTempPath(),"f5-preparation-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(dir);
        try{
            File.WriteAllText(Path.Combine(dir,Name),JsonSerializer.Serialize(r,Json));
            if(Read(dir,id)!=r||Read(dir,new string('b',32))!=null||CaptureInitial(dir,id,"failed",CancellationToken.None).GetAwaiter().GetResult()!=r||Read(dir,id,true)!=null)throw new Exception("Station preparation one-time evidence");
            var newer=r with{At=r.At.AddSeconds(5),WakeOnLan="enabled"};
            File.WriteAllText(Path.Combine(dir,RecheckName),JsonSerializer.Serialize(newer,Json));
            if(Read(dir,id,true)!=newer||Read(dir,id)!=r||Read(dir,new string('b',32),true)!=null)throw new Exception("Recheck must not replace original evidence");
        }finally{Directory.Delete(dir,true);}
        Console.WriteLine("PASS: station preparation immutable report and validation (no firmware access)");
    }
}
