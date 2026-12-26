using F5.Shared;
using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

sealed partial class SshDeployment
{
    // Only the pinned, fixed preflight uses this parser. A valid observation is
    // not proof of durable writes; callers still bind their signed attempt and
    // the new local updater must independently observe the same boot and volumes.
    sealed record LegacyWire(UpdatePersistenceContext Context, bool NoUser, DateTimeOffset ObservedAt,
        DateTimeOffset BootEstimate, UwfHistoryRules.Entry[] System, UwfHistoryRules.Entry[] Op,
        UwfHistoryRules.Entry[] Admin, bool Complete);

    internal static LegacyMigrationEvidence? ParseLegacyMigration(string? raw, DateTimeOffset now)
    {
        if (raw is not { Length: > 10 and <= 7020 } || !raw.StartsWith("F5:LEGACY|", StringComparison.Ordinal)) return null;
        try
        {
            using var input = new MemoryStream(Convert.FromBase64String(raw[10..]));
            using var gzip = new GZipStream(input, CompressionMode.Decompress);
            using var decoded = new MemoryStream();
            var buffer = new byte[2048];
            int count;
            while ((count = gzip.Read(buffer)) > 0)
            {
                if (decoded.Length + count > 65536) return null;
                decoded.Write(buffer, 0, count);
            }
            var wire = JsonSerializer.Deserialize<LegacyWire>(decoded.ToArray(), new JsonSerializerOptions(JsonSerializerDefaults.Web) { MaxDepth = 8 });
            if (wire == null || !wire.Complete || !wire.NoUser || wire.Context == null || !wire.Context.Valid() ||
                wire.System == null || wire.Op == null || wire.Admin == null ||
                wire.System.Length > 128 || wire.Op.Length > 128 || wire.Admin.Length > 128 ||
                wire.System.Any(x => x == null || x.Id is not (1 or 12 or 104)) ||
                wire.Op.Any(x => x == null || x.Id is not (1001 or 1002 or 1026 or 1028) && x.Level is not (1 or 2)) ||
                wire.Admin.Any(x => x == null || x.Level is not (1 or 2)) ||
                wire.ObservedAt > now.AddMinutes(1) || wire.ObservedAt < now.AddMinutes(-3) ||
                wire.BootEstimate > wire.ObservedAt || wire.BootEstimate < wire.ObservedAt.AddDays(-7)) return null;
            var history = UwfHistoryRules.Evaluate(wire.Context, wire.ObservedAt, wire.BootEstimate,
                wire.System, wire.Op, wire.Admin, true);
            var result = new LegacyMigrationEvidence(wire.Context, history, true, wire.ObservedAt);
            return result.Valid(now) ? result : null;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or JsonException or FormatException or ArgumentException or InvalidOperationException or OverflowException)
        { return null; }
    }

    internal static async Task<LegacyMigrationEvidence?> ProbeLegacyMigration(string dataDir, StationSshTrust.Candidate row, CancellationToken ct)
    {
        if (!SshManagement.OnLink(row.Ip) || !Guid.TryParseExact(row.Id, "N", out _) ||
            StationPreparation.NormalizeHost(new(row.Machine, row.HostPublicKey, row.ServerPublicKey, row.AdminUser)) == null) return null;
        Config cfg;
        try
        {
            if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(DeviceOpsDefaults.Variables.SshKnownHostsFile))) return null;
            cfg = Settings();
            if (SuggestedPublicKey() != row.ServerPublicKey || !CandidateCompatible(row.Ip, row.HostPublicKey, File.ReadLines(cfg.KnownHosts))) return null;
        }
        catch { return null; }
        var stage = Path.Combine(dataDir, "deployment-stage", "legacy-readonly-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(stage);
            var pinned = Path.Combine(stage, "known-hosts");
            File.WriteAllText(pinned, row.Ip + " " + row.HostPublicKey + Environment.NewLine, new UTF8Encoding(false));
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(25));
            using var proc = Process.Start(Start(cfg, pinned, row.Ip, row.AdminUser, legacyPreflight: true)) ?? throw new IOException();
            try
            {
                var output = ProbeOutput(proc.StandardOutput, timeout.Token);
                var errors = ProbeOutput(proc.StandardError, timeout.Token);
                await proc.StandardInput.WriteLineAsync(Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(
                    new { machine = row.Machine, ip = row.Ip, stationId = row.Id }, Json)).AsMemory(), timeout.Token);
                proc.StandardInput.Close();
                await proc.WaitForExitAsync(timeout.Token);
                var raw = await output;
                var err = await errors;
                return proc.ExitCode == 0 && err != null ? ParseLegacyMigration(raw?.Trim(), DateTimeOffset.UtcNow) : null;
            }
            finally { try { if (!proc.HasExited) proc.Kill(true); } catch { } }
        }
        catch { return null; }
        finally { try { if (Directory.Exists(stage)) Directory.Delete(stage, true); } catch { } }
    }

    // Windows PowerShell 5.1: dynamic assembly is Run-only, not RunAndSave.
    // No files or provider queries are made by these native readers. The fixed
    // ntdll boot-environment class is the same one used by UpdatePersistenceContext.
    // A changed/missing native ABI, unknown WTS or linked volume directory aborts.
    internal const string LegacyPreflightFunctions = """
function Get-F5Native {
    if([IntPtr]::Size -ne 8){throw 'native-width'}
    $a=[AppDomain]::CurrentDomain.DefineDynamicAssembly([Reflection.AssemblyName]::new('F5ReadOnlyLegacy'),[Reflection.Emit.AssemblyBuilderAccess]::Run)
    $m=$a.DefineDynamicModule('Native')
    $t=$m.DefineType('F5ReadOnlyLegacy.Native',[Reflection.TypeAttributes]'Public,Abstract,Sealed')
    function Method([string]$name,[string]$dll,[type]$ret,[type[]]$args2){
        $p=$t.DefinePInvokeMethod($name,$dll,[Reflection.MethodAttributes]'Public,Static,PinvokeImpl',[Reflection.CallingConventions]::Standard,$ret,$args2,[Runtime.InteropServices.CallingConvention]::Winapi,[Runtime.InteropServices.CharSet]::Unicode)
        $p.SetImplementationFlags($p.GetMethodImplementationFlags() -bor [Reflection.MethodImplAttributes]::PreserveSig)
    }
    Method 'NtQuerySystemInformation' 'ntdll.dll' ([int]) @([int],[IntPtr],[int],[IntPtr])
    Method 'GetTickCount64' 'kernel32.dll' ([UInt64]) @()
    Method 'WTSEnumerateSessionsW' 'wtsapi32.dll' ([int]) @([IntPtr],[int],[int],[IntPtr],[IntPtr])
    Method 'WTSQuerySessionInformationW' 'wtsapi32.dll' ([int]) @([IntPtr],[int],[int],[IntPtr],[IntPtr])
    Method 'WTSFreeMemory' 'wtsapi32.dll' ([void]) @([IntPtr])
    return $t.CreateType()
}
function Get-F5BootId([type]$n){
    $p=[Runtime.InteropServices.Marshal]::AllocHGlobal(64)
    $q=[Runtime.InteropServices.Marshal]::AllocHGlobal(4)
    try{
        [Runtime.InteropServices.Marshal]::WriteInt32($q,0)
        if($n::NtQuerySystemInformation(90,$p,64,$q) -ne 0){throw 'boot-native'}
        $size=[Runtime.InteropServices.Marshal]::ReadInt32($q)
        if($size -lt 16 -or $size -gt 64){throw 'boot-size'}
        $bytes=[byte[]]::new(16);[Runtime.InteropServices.Marshal]::Copy($p,$bytes,0,16)
        $id=[guid]::new($bytes)
        if($id -eq [guid]::Empty){throw 'boot-id'}
        return $id.ToString('N')
    }finally{[Runtime.InteropServices.Marshal]::FreeHGlobal($q);[Runtime.InteropServices.Marshal]::FreeHGlobal($p)}
}
function Test-F5NoUser([type]$n){
    $q=[Runtime.InteropServices.Marshal]::AllocHGlobal([IntPtr]::Size)
    $c=[Runtime.InteropServices.Marshal]::AllocHGlobal(4)
    $userq=[Runtime.InteropServices.Marshal]::AllocHGlobal([IntPtr]::Size)
    $userc=[Runtime.InteropServices.Marshal]::AllocHGlobal(4)
    $sessions=[IntPtr]::Zero
    try{
        [Runtime.InteropServices.Marshal]::WriteIntPtr($q,[IntPtr]::Zero);[Runtime.InteropServices.Marshal]::WriteInt32($c,0)
        if($n::WTSEnumerateSessionsW([IntPtr]::Zero,0,1,$q,$c) -eq 0){throw 'wts-enumerate'}
        $sessions=[Runtime.InteropServices.Marshal]::ReadIntPtr($q);$count=[Runtime.InteropServices.Marshal]::ReadInt32($c)
        if($sessions -eq [IntPtr]::Zero -or $count -lt 1 -or $count -gt 4096){throw 'wts-count'}
        $seen=[Collections.Generic.HashSet[int]]::new()
        for($i=0;$i -lt $count;$i++){
            $item=[IntPtr]::Add($sessions,24*$i)
            $id=[Runtime.InteropServices.Marshal]::ReadInt32($item,0)
            $state=[Runtime.InteropServices.Marshal]::ReadInt32($item,16)
            if($id -lt 0 -or $state -lt 0 -or $state -gt 9 -or -not $seen.Add($id)){throw 'wts-entry'}
            if($id -eq 0 -or $state -eq 6){continue}
            $user=[IntPtr]::Zero
            try{
                [Runtime.InteropServices.Marshal]::WriteIntPtr($userq,[IntPtr]::Zero);[Runtime.InteropServices.Marshal]::WriteInt32($userc,0)
                $ok=$n::WTSQuerySessionInformationW([IntPtr]::Zero,$id,5,$userq,$userc)
                $user=[Runtime.InteropServices.Marshal]::ReadIntPtr($userq);$bytes=[Runtime.InteropServices.Marshal]::ReadInt32($userc)
                if($ok -eq 0 -or $user -eq [IntPtr]::Zero -or $bytes -lt 2 -or $bytes -gt 2048 -or $bytes%2 -ne 0 -or [Runtime.InteropServices.Marshal]::ReadInt16($user,$bytes-2) -ne 0){throw 'wts-query'}
                # Observe only whether the UTF-16 value is empty. Never copy a name.
                if([Runtime.InteropServices.Marshal]::ReadInt16($user,0) -ne 0){return $false}
                if($state -notin @(0,1,4,5)){throw 'wts-state'}
            }finally{if($user -ne [IntPtr]::Zero){$n::WTSFreeMemory($user)}}
        }
        return $true
    }finally{
        if($sessions -ne [IntPtr]::Zero){$n::WTSFreeMemory($sessions)}
        foreach($p in @($q,$c,$userq,$userc)){[Runtime.InteropServices.Marshal]::FreeHGlobal($p)}
    }
}
function Get-F5Volume([string]$directory){
    if($directory -notmatch '^[A-Za-z]:\\'){throw 'volume-path'}
    $path=[IO.Path]::GetFullPath($directory);$root=[IO.Path]::GetPathRoot($path)
    if($root.Length -ne 3 -or [IO.DriveInfo]::new($root).DriveType -ne [IO.DriveType]::Fixed){throw 'volume-type'}
    $chain=[Collections.Generic.Stack[string]]::new()
    for($p=[IO.DirectoryInfo]::new($path);$null -ne $p;$p=$p.Parent){$chain.Push($p.FullName)}
    while($chain.Count -gt 0){
        $attr=[IO.File]::GetAttributes($chain.Pop())
        if(($attr -band ([IO.FileAttributes]::Directory -bor [IO.FileAttributes]::ReparsePoint)) -ne [IO.FileAttributes]::Directory){throw 'volume-link'}
    }
    return $root.Substring(0,2).ToUpperInvariant()
}
function Get-F5LegacyContext {
    $n=Get-F5Native
    $boot=Get-F5BootId $n
    $noUser=Test-F5NoUser $n
    $volumes=@(@([Environment]::GetFolderPath([Environment+SpecialFolder]::ProgramFiles),[Environment]::GetFolderPath([Environment+SpecialFolder]::CommonApplicationData),[Environment]::SystemDirectory,[IO.Path]::GetTempPath()) | ForEach-Object {Get-F5Volume $_} | Sort-Object -Unique)
    if($volumes.Count -lt 1 -or $volumes.Count -gt 16){throw 'volumes'}
    $tick=$n::GetTickCount64()
    $estimate=[DateTimeOffset]::UtcNow.AddMilliseconds(-[double]$tick)
    return @{bootId=$boot;volumes=$volumes;noUser=$noUser;bootEstimate=$estimate.ToString('o')}
}
function Get-F5LegacyEvidence {
    $first=Get-F5LegacyContext
    if(-not $first.noUser){throw 'user-present'}
    $timer=[Diagnostics.Stopwatch]::StartNew()
    $u='Microsoft-Windows-UnifiedWriteFilter';$sys='Microsoft-Windows-Kernel-General'
    $time='TimeCreated[timediff(@SystemTime) <= 604800000]'
    $pathType=[System.Diagnostics.Eventing.Reader.PathType]::LogName
    function Scan($channel,$predicate){
        $q=[System.Diagnostics.Eventing.Reader.EventLogQuery]::new($channel,$pathType,"*[System[($predicate) and $time]]")
        $q.ReverseDirection=$true
        $reader=[System.Diagnostics.Eventing.Reader.EventLogReader]::new($q)
        $list=[Collections.Generic.List[object]]::new()
        try{
            while($timer.Elapsed.TotalSeconds -lt 5 -and $list.Count -le 128){
                $item=$reader.ReadEvent([TimeSpan]::FromMilliseconds(125))
                if($null -eq $item){$a=$list.ToArray();[array]::Reverse($a);return ,$a}
                try{
                    if($item.LogName -ne $channel -or $null -eq $item.RecordId -or $null -eq $item.TimeCreated -or $null -eq $item.Level){throw 'incomplete'}
                    $list.Add(@{recordId=$item.RecordId;at=$item.TimeCreated.ToUniversalTime().ToString('o');id=$item.Id;level=$item.Level})
                }finally{$item.Dispose()}
            }
            throw 'budget'
        }finally{$reader.Dispose()}
    }
    function Complete($channel){
        $cfg=[System.Diagnostics.Eventing.Reader.EventLogConfiguration]::new($channel)
        try{if(-not $cfg.IsEnabled){throw 'disabled'}}finally{$cfg.Dispose()}
        $session=[System.Diagnostics.Eventing.Reader.EventLogSession]::GlobalSession
        $info=$session.GetLogInformation($channel,$pathType)
        if($null -eq $info.RecordCount -or $info.RecordCount -lt 0 -or ($info.RecordCount -gt 0 -and $info.OldestRecordNumber -ne 1)){throw 'coverage'}
    }
    $system=Scan 'System' "((Provider[@Name='$sys'] and (EventID=12 or EventID=1)) or (Provider[@Name='Microsoft-Windows-Eventlog'] and EventID=104))"
    $boots=@($system | Where-Object id -eq 12)
    if($boots.Count -lt 2){throw 'boot-history'}
    $old=[System.Diagnostics.Eventing.Reader.EventLogReader]::new('System')
    try{
        $evt=$old.ReadEvent([TimeSpan]::FromMilliseconds(125))
        if($null -eq $evt){throw 'coverage'}
        try{if($null -eq $evt.TimeCreated -or $evt.TimeCreated.ToUniversalTime() -gt [DateTime]::Parse($boots[0].at).ToUniversalTime()){throw 'coverage'}}finally{$evt.Dispose()}
    }finally{$old.Dispose()}
    Complete "$u/Operational";Complete "$u/Admin"
    $op=Scan "$u/Operational" "Provider[@Name='$u'] and (EventID=1001 or EventID=1002 or EventID=1026 or EventID=1028 or Level=1 or Level=2)"
    $admin=Scan "$u/Admin" "Provider[@Name='$u'] and (Level=1 or Level=2)"
    Complete "$u/Operational";Complete "$u/Admin"
    if($timer.Elapsed.TotalSeconds -gt 8){throw 'budget'}
    $last=Get-F5LegacyContext
    if(-not $last.noUser -or $last.bootId -cne $first.bootId -or ($last.volumes -join ',') -cne ($first.volumes -join ',')){throw 'context-changed'}
    return @{context=@{bootId=$last.bootId;volumes=@($last.volumes)};noUser=$true;observedAt=[DateTimeOffset]::UtcNow.ToString('o');bootEstimate=$last.bootEstimate;system=@($system);op=@($op);admin=@($admin);complete=$true}
}
""";
    internal const string LegacyPreflightTail = """
$ErrorActionPreference='Stop'
try{
    $line=[Console]::In.ReadLine()
    if(-not $line -or $line.Length -gt 1024){exit 1}
    $r=[Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($line))|ConvertFrom-Json
    if($r.machine -notmatch '^[a-zA-Z0-9][a-zA-Z0-9-]{0,14}$' -or $env:COMPUTERNAME -ine $r.machine -or -not (Get-NetIPAddress -AddressFamily IPv4 | Where-Object IPAddress -eq $r.ip)){exit 1}
    if((Get-CimInstance -ClassName Win32_OperatingSystem -ErrorAction Stop).ProductType -ne 1){exit 1}
    if(-not ([Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)){exit 1}
    if($r.stationId -cnotmatch '^[a-f0-9]{32}$'){exit 1}
    $root=Join-Path $env:ProgramFiles 'F5-DeviceOps-Service';$path=Join-Path $root 'settings.json'
    foreach($item in @($env:ProgramFiles,$root,$path)){
        if(([IO.File]::GetAttributes($item) -band [IO.FileAttributes]::ReparsePoint) -ne 0){exit 1}
    }
    $null=Get-F5Volume $root
    if([IO.FileInfo]::new($path).Length -gt 16384){exit 1}
    $settings=Get-Content -LiteralPath $path -Raw | ConvertFrom-Json
    if($settings.id -cne $r.stationId){exit 1}
    $data=Get-F5LegacyEvidence | ConvertTo-Json -Depth 6 -Compress
    $mem=[IO.MemoryStream]::new()
    try{
        $zip=[IO.Compression.GZipStream]::new($mem,[IO.Compression.CompressionMode]::Compress,$true)
        try{$bytes=[Text.Encoding]::UTF8.GetBytes($data);$zip.Write($bytes,0,$bytes.Length)}finally{$zip.Dispose()}
        $encoded=[Convert]::ToBase64String($mem.ToArray())
        if($encoded.Length -gt 7000){exit 1}
        [Console]::WriteLine('F5:LEGACY|'+$encoded)
    }finally{$mem.Dispose()}
    exit 0
}catch{exit 1}
""";
    static string LegacyPreflightBridge => LegacyPreflightFunctions + "\n" + LegacyPreflightTail;

    static void LegacyMigrationSelfTest()
    {
        var now = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        var context = new UpdatePersistenceContext(Guid.NewGuid().ToString("N"), ["C:", "E:"]);
        var boot = now.AddMinutes(-4);
        var transition = new UwfHistoryRules.Entry(1, boot.AddSeconds(-47), 1002, 4);
        var system = new UwfHistoryRules.Entry[] { new(1, boot.AddHours(-2), 12, 4), new(2, boot, 12, 4) };
        var fixture = new LegacyWire(context, true, now, boot, system, [transition], [], true);
        string Encode(LegacyWire value)
        {
            using var mem = new MemoryStream();
            using (var zip = new GZipStream(mem, CompressionLevel.SmallestSize, true))
                zip.Write(JsonSerializer.SerializeToUtf8Bytes(value, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
            return "F5:LEGACY|" + Convert.ToBase64String(mem.ToArray());
        }
        LegacyMigrationEvidence? Read(LegacyWire value) => ParseLegacyMigration(Encode(value), now);
        var verified = Read(fixture);
        if (verified == null || !verified.Context.Matches(context) || !verified.Valid(now) || verified.History.TransitionAt != transition.At ||
            verified.Valid(now.AddMinutes(4)) || Read(fixture with { NoUser = false }) != null ||
            Read(fixture with { Context = context with { BootId = Guid.Empty.ToString("N") } }) != null ||
            Read(fixture with { Context = context with { Volumes = ["C:", "C:"] } }) != null ||
            Read(fixture with { Complete = false }) != null || Read(fixture with { ObservedAt = now.AddMinutes(-4) }) != null ||
            Read(fixture with { BootEstimate = boot.AddMinutes(-5) }) != null ||
            Read(fixture with { System = [..system, new(3, boot.AddMinutes(2), 12, 4)], BootEstimate = boot.AddMinutes(2) }) != null ||
            Read(fixture with { Admin = [new(1, boot, 99, 2)] }) != null ||
            Read(fixture with { Op = [transition, new(2, boot.AddSeconds(1), 1001, 4)] }) != null ||
            Read(fixture with { Op = [transition, new(2, transition.At.AddSeconds(1), 1002, 4)] }) != null ||
            ParseLegacyMigration("F5:LEGACY|abc", now) != null)
            throw new Exception("Legacy migration preflight evidence");
        _ = BridgeCommand(LegacyPreflightBridge);
        if (OperatingSystem.IsWindows() && Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true" &&
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") == "github-hosted") TestLegacyNative();
        Console.WriteLine("PASS: fixed read-only legacy SSH evidence, strict context/session and first-boot event correlation");
    }

    // Isolated hosted Windows CI only. No SSH, UWF provider, log mutation, or
    // service operation. Parse the entire fixed bridge without running its
    // input/identity section, then compare actual native data with shared code.
    static void TestLegacyNative()
    {
        var local = UpdatePersistenceContext.Read() ?? throw new Exception("Native current boot/volume unavailable");
        var before = UpdateSessionGuard.SessionEvidenceExitCode();
        var script = LegacyPreflightFunctions + "\nif($false){\n" + LegacyPreflightTail +
            "\n}\n$ErrorActionPreference='Stop';$x=Get-F5LegacyContext;[Console]::WriteLine(($x|ConvertTo-Json -Compress))";
        var command = BridgeCommand(script);
        var path = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        var start = new ProcessStartInfo(path, command["powershell.exe ".Length..]) {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        using var proc = Process.Start(start) ?? throw new IOException("Windows PowerShell unavailable");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        try
        {
            var output = ProbeOutput(proc.StandardOutput, timeout.Token);
            var errors = ProbeOutput(proc.StandardError, timeout.Token);
            proc.WaitForExitAsync(timeout.Token).GetAwaiter().GetResult();
            var raw = output.GetAwaiter().GetResult();
            _ = errors.GetAwaiter().GetResult();
            if (proc.ExitCode != 0 || raw == null) throw new Exception("Read-only native SSH fixture unavailable");
            using var json = JsonDocument.Parse(raw);
            var row = json.RootElement;
            var remote = new UpdatePersistenceContext(row.GetProperty("bootId").GetString()!,
                row.GetProperty("volumes").EnumerateArray().Select(v => v.GetString()!).ToArray());
            var after = UpdateSessionGuard.SessionEvidenceExitCode();
            if (!remote.Matches(local) || row.GetProperty("noUser").GetBoolean() && (before != 0 || after != 0) ||
                before == 0 && after == 0 && !row.GetProperty("noUser").GetBoolean())
                throw new Exception("Read-only native SSH fixture differs from shared boot/volume/WTS reader");
            Console.WriteLine("PASS: in-memory Windows PowerShell native boot GUID, strict WTS and fixed volumes match local reader");
        }
        finally { try { if (!proc.HasExited) proc.Kill(true); } catch { } }
    }
}
