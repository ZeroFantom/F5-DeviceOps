using System.Diagnostics;
using System.Text;
using System.Text.Json;
using F5.Shared;

internal static class WindowsHealth {
    static readonly (string Key,string Name)[] Checks=[
        ("disk","Физические диски"),("space","Свободное место системного тома"),("dirty","Флаг файловой системы"),("updates","Службы обновления Windows"),("profiles","Маркеры ProfileList"),("tpm","TPM"),("secureBoot","Secure Boot"),("vbs","VBS"),("hvci","Целостность памяти"),("hags","HAGS (настройка)")];
    static readonly Dictionary<string,string> Labels=new(StringComparer.Ordinal){
        ["ok"]="норма по проверяемому признаку",["attention"]="требует внимания",["unknown"]="не определено",["enabled"]="включено",["disabled"]="выключено",["not-configured"]="не задано явно",["not-supported"]="не поддерживается или недоступно"};
    internal static string Summary(string json){
        using var doc=JsonDocument.Parse(json);var root=doc.RootElement;
        if(root.ValueKind!=JsonValueKind.Object||root.EnumerateObject().Count()!=Checks.Length)throw new InvalidDataException("Некорректный отчёт Windows.");
        var lines=new List<string>();
        foreach(var (key,name) in Checks){
            if(!root.TryGetProperty(key,out var value)||value.ValueKind!=JsonValueKind.String||!Labels.TryGetValue(value.GetString()??"",out var label))throw new InvalidDataException("Недопустимый статус диагностики.");
            lines.Add(name+": "+label);
        }
        return string.Join("\n",lines)+"\nДиагностика завершена; настройки не менялись. Не заменяет SMART-тест производителя, CHKDSK, SFC/DISM или проверку журналов.";
    }
    internal static DiagnosticFinding[] Findings(string json){
        _=Summary(json);using var doc=JsonDocument.Parse(json);var root=doc.RootElement;
        return new[]{("dirty","filesystem"),("updates","update-services"),("profiles","profile-markers"),("tpm","tpm"),("secureBoot","secure-boot"),("vbs","vbs"),("hvci","hvci")}.Select(p=>new DiagnosticFinding(p.Item2,root.GetProperty(p.Item1).GetString() switch{"ok" or "enabled"=>"ok","attention" or "disabled"=>"attention",_=>"unknown"})).ToArray();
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
            return new("completed",Summary(raw),Findings(raw));
        }catch(OperationCanceledException){try{if(!proc.HasExited)proc.Kill(true);}catch{}throw new IOException("Диагностика не завершилась за 75 секунд; состояние неизвестно.");}
        catch{try{if(!proc.HasExited)proc.Kill(true);}catch{}throw;}
    }
    internal static void SelfTest(){
        var values=Checks.ToDictionary(c=>c.Key,_=>"unknown");values["disk"]="attention";values["secureBoot"]="enabled";
        var s=Summary(JsonSerializer.Serialize(values));
        if(!s.Contains("Физические диски: требует внимания")||!s.Contains("Secure Boot: включено")||!s.Contains("настройки не менялись"))throw new Exception("Health formatting failed.");
        values["tpm"]="arbitrary output";bool rejected=false;try{Summary(JsonSerializer.Serialize(values));}catch(InvalidDataException){rejected=true;}if(!rejected)throw new Exception("Unexpected health status accepted");
        Console.WriteLine("PASS: bounded Windows health report, unknown states and fixed output vocabulary");
    }
    const string Probe="""
$ErrorActionPreference='Stop'
$WarningPreference='SilentlyContinue'
$ProgressPreference='SilentlyContinue'
$r=@{disk='unknown';space='unknown';dirty='unknown';updates='unknown';profiles='unknown';tpm='unknown';secureBoot='unknown';vbs='unknown';hvci='unknown';hags='unknown'}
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
    $keys=@(Get-ChildItem -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList')
    if(@($keys|Where-Object {$_.PSChildName.EndsWith('.bak',[StringComparison]::OrdinalIgnoreCase)}).Count){$r.profiles='attention'}else{$r.profiles='ok'}
}catch{}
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
