using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using F5.Shared;
using Microsoft.Win32;

internal static class WindowsHealth {
    static readonly (string Key,string Name)[] Checks=[
        ("disk","Физические диски"),("space","Свободное место системного тома"),("dirty","Флаг файловой системы"),("updates","Службы обновления Windows"),("updateConfig","Пути EXE/DLL служб обновления"),("updatePolicy","Ограничение автоматических обновлений"),("updateEvents","Ошибки установки обновлений (7 дней)"),("profileEvents","Ошибки загрузки профилей (7 дней, все учётные записи)"),("dcomEvents","Ошибки запуска DCOM (7 дней, без 10016)"),("tpm","TPM"),("secureBoot","Secure Boot"),("vbs","VBS"),("hvci","Целостность памяти"),("hags","HAGS (настройка)")];
    static readonly Dictionary<string,string> Labels=new(StringComparer.Ordinal){
        ["ok"]="норма по проверяемому признаку",["attention"]="требует внимания",["unknown"]="не определено",["enabled"]="включено",["disabled"]="выключено",["not-configured"]="не задано явно",["not-supported"]="не поддерживается или недоступно"};
    readonly record struct Markers(bool Known,bool Other,bool Service,bool Pool){
        // Unknown account types stay in the existing server health factor.
        internal string State=>!Known?"unknown":Other?"attention":"ok";
        internal string ServiceText=>!Known?"не определено":Pool&&Service?"найдены у пула IIS и других служб":
            Pool?"найдены у пула IIS":Service?"найдены":"не найдены";
    }
    static Markers Classify(string[]? keys){
        if(keys is not {Length:>0})return default;
        bool other=false,service=false,pool=false;
        foreach(var key in keys){
            if(!key.EndsWith(".bak",StringComparison.OrdinalIgnoreCase))continue;
            var sid=key[..^4].ToUpperInvariant();
            if(sid is "S-1-5-18" or "S-1-5-19" or "S-1-5-20"){service=true;continue;}
            // A virtual service or application pool has exactly five unsigned
            // hash components. A prefix or account name alone is not evidence.
            var parts=sid.Split('-');
            if(parts.Length==9&&parts[0]=="S"&&parts[1]=="1"&&parts[2]=="5"&&parts[3] is "80" or "82"&&
               parts.Skip(4).All(s=>uint.TryParse(s,NumberStyles.None,CultureInfo.InvariantCulture,out var n)&&
                   n.ToString(CultureInfo.InvariantCulture)==s)){
                if(parts[3]=="82")pool=true;else service=true;
            }else other=true;
        }
        return new(true,other,service,pool);
    }
    static Markers ProfileMarkers(){
        try{
            using var hive=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64);
            using var profiles=hive.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList",writable:false);
            return Classify(profiles?.GetSubKeyNames());
        }catch(Exception e) when(e is not OutOfMemoryException){return default;}
    }
    static JobResult Report(string json,Markers markers){
        using var doc=JsonDocument.Parse(json);var root=doc.RootElement;
        if(root.ValueKind!=JsonValueKind.Object||root.EnumerateObject().Count()!=Checks.Length)throw new InvalidDataException("Некорректный отчёт Windows.");
        var lines=new List<string>();
        foreach(var (key,name) in Checks){
            if(!root.TryGetProperty(key,out var value)||value.ValueKind!=JsonValueKind.String||!Labels.TryGetValue(value.GetString()??"",out var label))throw new InvalidDataException("Недопустимый статус диагностики.");
            if(key=="profileEvents"){
                lines.Add("ProfileList · маркеры .bak пользовательских и неопознанных профилей: "+
                    (!markers.Known?"не определено":markers.Other?"найдены, требуется проверка":"не найдены"));
                lines.Add("ProfileList · маркеры .bak служебных профилей: "+markers.ServiceText);
                if(markers.Service||markers.Pool)
                    lines.Add("Служебный маркер сам по себе не указывает на ошибку входа пользователя.");
            }
            lines.Add(name+": "+label);
        }
        var summary=string.Join("\n",lines)+"\nДиагностика завершена, настройки не менялись. Отсутствие событий учитывается только при достаточной глубине журнала. Ошибки DCOM 10016 не учитываются. Наличие события не доказывает текущую неисправность. Не заменяет SMART-тест производителя, CHKDSK, SFC/DISM или ручной разбор журналов.";
        var findings=new[]{("dirty","filesystem"),("updates","update-services"),("profiles","profile-markers"),("tpm","tpm"),("secureBoot","secure-boot"),("vbs","vbs"),("hvci","hvci")}.Select(p=>new DiagnosticFinding(p.Item2,p.Item1=="profiles"?markers.State:root.GetProperty(p.Item1).GetString() switch{"ok" or "enabled"=>"ok","attention" or "disabled"=>"attention",_=>"unknown"})).ToArray();
        return new("completed",summary,findings);
    }
    internal static async Task<JobResult> Run(Action<string> progress){
        progress("Диагностика Windows (без изменений)");
        var exe=Path.Combine(Environment.SystemDirectory,"WindowsPowerShell","v1.0","powershell.exe");
        var p=new ProcessStartInfo(exe){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
        foreach(var a in new[]{"-NoLogo","-NoProfile","-NonInteractive","-EncodedCommand",Convert.ToBase64String(Encoding.Unicode.GetBytes(Probe))})p.ArgumentList.Add(a);
        using var proc=Process.Start(p)??throw new IOException("PowerShell недоступен.");
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(75));
        try{
            var output=proc.StandardOutput.ReadToEndAsync(timeout.Token);var errors=proc.StandardError.ReadToEndAsync(timeout.Token);
            await proc.WaitForExitAsync(timeout.Token);var raw=await output;_ = await errors;
            if(proc.ExitCode!=0||raw.Length>4096)throw new IOException("Диагностика не подтверждена.");
            return Report(raw,ProfileMarkers());
        }catch(OperationCanceledException){try{if(!proc.HasExited)proc.Kill(true);}catch{}throw new IOException("Диагностика не завершилась за 75 секунд; состояние неизвестно.");}
        catch{try{if(!proc.HasExited)proc.Kill(true);}catch{}throw;}
    }
    internal static void SelfTest(){
        var values=Checks.ToDictionary(c=>c.Key,_=>"unknown");values["disk"]="attention";values["secureBoot"]="enabled";
        JobResult Check(params string[] keys)=>Report(JsonSerializer.Serialize(values),Classify(keys));
        var s=Check().Summary;
        if(!s.Contains("Физические диски: требует внимания")||!s.Contains("Secure Boot: включено")||!s.Contains("настройки не менялись"))throw new Exception("Health formatting failed.");
        values["dcomEvents"]="attention";if(!Check().Summary.Contains("Ошибки запуска DCOM (7 дней, без 10016): требует внимания"))throw new Exception("DCOM status formatting");
        const string pool="S-1-5-82-1-2-3-4-4294967295.BAK",service="S-1-5-80-1-2-3-4-5.bak",user="S-1-5-21-1-2-3-1001.bak";
        values["profileEvents"]="attention";
        void Verify(string expected,string detail,params string[] keys){
            var report=Check(keys);
            if(!DiagnosticFindings.Valid(CommandId.FixWindowsDiagnose,report.Findings)||report.Findings?.Single(x=>x.Key=="profile-markers").State!=expected||
               !report.Summary.Contains(detail)||!report.Summary.Contains("все учётные записи): требует внимания")||
               report.Summary.Contains("S-1-")||report.Summary.Contains("example-account"))
                throw new Exception("Unexpected Windows profile classification or identifying information");
        }
        Verify("unknown","служебных профилей: не определено");
        Verify("ok","служебных профилей: не найдены","S-1-5-18",user[..^4]);
        Verify("ok","найдены у пула IIS",pool);
        Verify("ok","служебных профилей: найдены",service,"S-1-5-18.bak","S-1-5-19.bak","S-1-5-20.bak");
        Verify("attention","служебных профилей: не найдены",user);
        Verify("attention","найдены у пула IIS и других служб",pool,user,service);
        foreach(var unknown in new[]{"example-account.bak","S-1-5-82-1.bak","S-1-5-80-1-2-3-4-4294967296.bak"})
            Verify("attention","найдены, требуется проверка",pool,unknown);
        values["tpm"]="arbitrary output";bool rejected=false;try{Check();}catch(InvalidDataException){rejected=true;}if(!rejected)throw new Exception("Unexpected health status accepted");
        Console.WriteLine("PASS: bounded Windows health report, unknown states and fixed output vocabulary");
    }
    const string Probe="""
$ErrorActionPreference='Stop'
$WarningPreference='SilentlyContinue'
$ProgressPreference='SilentlyContinue'
$r=@{disk='unknown';space='unknown';dirty='unknown';updates='unknown';updateConfig='unknown';updatePolicy='unknown';updateEvents='unknown';profileEvents='unknown';dcomEvents='unknown';tpm='unknown';secureBoot='unknown';vbs='unknown';hvci='unknown';hags='unknown'}
# No event messages, account names, SID, URLs or registry paths are included in output.
function EventState([string]$log,[string]$provider,[int[]]$ids){
    try{
        $cut=[DateTime]::UtcNow.AddDays(-7)
        $meta=Get-WinEvent -ListLog $log
        if(-not $meta.IsEnabled){return 'unknown'}
        try{
            $e=Get-WinEvent -FilterHashtable @{LogName=$log;ProviderName=$provider;Id=$ids;StartTime=$cut} -MaxEvents 1
            if($null -ne $e){return 'attention'}
        }catch{if($_.FullyQualifiedErrorId -notlike 'NoMatchingEventsFound*'){return 'unknown'}}
        $oldest=Get-WinEvent -LogName $log -Oldest -MaxEvents 1
        if($oldest.TimeCreated -and $oldest.TimeCreated.ToUniversalTime() -le $cut){return 'ok'}
    }catch{}
    return 'unknown'
}
try{
    $d=@(Get-PhysicalDisk)
    if($d.Count -gt 0){
        if(@($d|Where-Object {$_.HealthStatus -in @('Warning','Unhealthy')}).Count){$r.disk='attention'}
        elseif(@($d|Where-Object {$_.HealthStatus -ne 'Healthy'}).Count -eq 0){$r.disk='ok'}
    }
}catch{}
try{
    $v=Get-CimInstance Win32_LogicalDisk -Filter ("DeviceID='"+$env:SystemDrive+"'")
    if($v.Size -gt 0){if($v.FreeSpace -lt 10GB -or $v.FreeSpace/$v.Size -lt 0.05){$r.space='attention'}else{$r.space='ok'}}
}catch{}
try{
    $v=Get-CimInstance Win32_Volume -Filter ("DriveLetter='"+$env:SystemDrive+"'")
    if($null -ne $v.DirtyBitSet){if($v.DirtyBitSet){$r.dirty='attention'}else{$r.dirty='ok'}}
}catch{}
try{
    $s=@(Get-CimInstance Win32_Service -Filter "Name='wuauserv' OR Name='BITS' OR Name='CryptSvc'")
    if($s.Count -eq 3){if(@($s|Where-Object StartMode -eq 'Disabled').Count){$r.updates='attention'}else{$r.updates='ok'}}
}catch{}
try{
    # Compare fixed expected paths only; never execute or follow a configured DLL or command.
    $system=[Environment]::SystemDirectory
    $exe=Join-Path $system 'svchost.exe'
    $expected=@{wuauserv='wuaueng.dll';BITS='qmgr.dll';CryptSvc='cryptsvc.dll'}
    $bad=$false;$complete=$true
    foreach($name in $expected.Keys){
        try{
            $base='HKLM:\SYSTEM\CurrentControlSet\Services\'+$name
            $image=(Get-Item -LiteralPath $base).GetValue('ImagePath',$null,[Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
            $dll=(Get-Item -LiteralPath ($base+'\Parameters')).GetValue('ServiceDll',$null,[Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
            if($image -isnot [string] -or $dll -isnot [string]){$bad=$true;continue}
            $expanded=[Environment]::ExpandEnvironmentVariables($image).Trim()
            $expectedExe=[regex]::Escape($exe)
            if($expanded -notmatch ('^(?:"'+$expectedExe+'"|'+$expectedExe+')(?:\s|$)')){$bad=$true}
            $expectedDll=Join-Path $system $expected[$name]
            if(-not [string]::Equals([Environment]::ExpandEnvironmentVariables($dll).Trim('"'),$expectedDll,[StringComparison]::OrdinalIgnoreCase)){$bad=$true}
            if(-not (Test-Path -LiteralPath $expectedDll -PathType Leaf)){$bad=$true}
        }catch{$complete=$false}
    }
    if($bad){$r.updateConfig='attention'}elseif($complete){$r.updateConfig='ok'}
}catch{}
try{
    $p='HKLM:\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate\AU'
    if(Test-Path -LiteralPath $p){
        $k=Get-Item -LiteralPath $p
        $v=$k.GetValue('NoAutoUpdate',$null)
        if($null -eq $v){$r.updatePolicy='not-configured'}
        elseif($k.GetValueKind('NoAutoUpdate') -eq [Microsoft.Win32.RegistryValueKind]::DWord -and $v -eq 1){$r.updatePolicy='attention'}
        elseif($k.GetValueKind('NoAutoUpdate') -eq [Microsoft.Win32.RegistryValueKind]::DWord -and $v -eq 0){$r.updatePolicy='ok'}
    }else{$r.updatePolicy='not-configured'}
}catch{}
$r.updateEvents=EventState 'System' 'Microsoft-Windows-WindowsUpdateClient' @(20)
$r.profileEvents=EventState 'Application' 'Microsoft-Windows-User Profiles Service' @(1500,1508,1511)
$r.dcomEvents=EventState 'System' 'Microsoft-Windows-DistributedCOM' @(10005,10010)
try{$t=Get-Tpm;if($t.TpmPresent -and $t.TpmReady){$r.tpm='ok'}elseif($t.TpmPresent -eq $false -or $t.TpmReady -eq $false){$r.tpm='attention'}}catch{}
try{if(Confirm-SecureBootUEFI){$r.secureBoot='enabled'}else{$r.secureBoot='disabled'}}catch{}
try{
    $g=Get-CimInstance -Namespace root\Microsoft\Windows\DeviceGuard -ClassName Win32_DeviceGuard
    if($g.VirtualizationBasedSecurityStatus -eq 2){$r.vbs='enabled'}elseif($g.VirtualizationBasedSecurityStatus -eq 0){$r.vbs='disabled'}elseif($g.VirtualizationBasedSecurityStatus -eq 1){$r.vbs='attention'}
    if($null -ne $g.SecurityServicesRunning){if($g.SecurityServicesRunning -contains 2){$r.hvci='enabled'}else{$r.hvci='disabled'}}
}catch{}
try{
    $k=Get-Item -LiteralPath 'HKLM:\SYSTEM\CurrentControlSet\Control\GraphicsDrivers'
    $v=$k.GetValue('HwSchMode',$null)
    if($v -eq 2){$r.hags='enabled'}elseif($v -eq 1){$r.hags='disabled'}elseif($null -eq $v -or $v -eq 0){$r.hags='not-configured'}
}catch{}
[Console]::WriteLine(($r|ConvertTo-Json -Compress))
""";
}
