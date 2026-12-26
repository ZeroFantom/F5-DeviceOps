using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace F5.Shared;

// Initial preparation evidence, not proof of end-to-end SSH or wake capability.
// Only the initial installer invokes the probe. Telemetry reads the immutable result.
/// <summary>Состояние локальных компонентов SSH, параметров сети и прошивки при подготовке или повторной проверке ПК.</summary>
public record StationPreparationReport(int Schema,string StationId,DateTimeOffset At,string SshPolicy,string SshService,string? Board,string? Bios,string FirmwareProfile,string WakeOnLan,PreparationNic[]? WindowsWakeAdapters=null,string? WindowsWakeAction=null,SshHostObservation? SshHost=null,string? SshSetupIssue=null);
/// <summary>Имя станции, открытые ключи узла и сервера управления и целевая учётная запись SSH.</summary>
public record SshHostObservation(string Machine,string HostPublicKey,string ServerPublicKey,string AdminUser);
/// <summary>Наблюдаемые параметры пробуждения сетевого адаптера Windows по Magic Packet и сетевому шаблону.</summary>
public record PreparationNic(string Name,string Description,string MagicPacket,string WakePattern);
/// <summary>Собирает локальные признаки готовности SSH и Wake-on-LAN, разделяя первичный отчёт и повторную проверку.</summary>
public static class StationPreparation {
    const string Name="first-preparation.json",RecheckName="preparation-recheck.json",AttemptName="first-wake-attempt.marker";
    const int MaxReportBytes=65536,MaxOutputChars=65536;
    static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    sealed record Observation(string SshService,string? Board,string? Bios,string FirmwareProfile,string WakeOnLan,PreparationNic[]? WindowsWakeAdapters=null,string? WindowsWakeAction=null,SshHostObservation? SshHost=null);
    const string Script="""
$ErrorActionPreference='Stop'
[Console]::OutputEncoding=[Text.Encoding]::UTF8
$r=@{sshService='unknown';board=$null;bios=$null;firmwareProfile='unknown';wakeOnLan='unknown';windowsWakeAdapters=$null;windowsWakeAction=$null;sshHost=$null}
if($f5Prepare){$r.windowsWakeAction='skipped'}
try{
    # Query the service manager directly. Fall back to the read-only inventory if unavailable.
    $service=Get-Service -Name 'sshd' -ErrorAction Stop
    $r.sshService=switch([string]$service.Status){'Running'{'running'} 'Stopped'{'stopped'} default{'other'}}
}catch{
    try{
        $s=@(Get-CimInstance Win32_Service -Filter "Name='sshd'" -ErrorAction Stop)
        if($s.Count -eq 0){$r.sshService='not-detected'}
        elseif($s.Count -eq 1){$r.sshService=switch($s[0].State){'Running'{'running'} 'Stopped'{'stopped'} default{'other'}}}
    }catch{}
}
if(!$f5SshOnly){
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
# Optional read-only Dell Command | Monitor provider, already installed by the administrator.
# Exact current value -> matching provider description, never hard-code numerical enum values.
try{
    $sys=@(Get-CimInstance Win32_ComputerSystem -ErrorAction Stop)
    if($sys.Count -eq 1 -and $sys[0].Manufacturer -ieq 'Dell Inc.' -and [string]$sys[0].Model -match '^OptiPlex(?:\s|$)'){
        $rows=@(Get-CimInstance -Namespace root\dcim\sysman -ClassName DCIM_BIOSEnumeration -Filter "AttributeName='Wake-On-LAN'" -ErrorAction Stop)
        if($rows.Count -eq 1 -and $rows[0].AttributeName -ieq 'Wake-On-LAN'){
            $current=@($rows[0].CurrentValue);$values=@($rows[0].PossibleValues);$labels=@($rows[0].PossibleValuesDescription)
            if($current.Count -eq 1 -and $null -ne $current[0] -and $values.Count -eq $labels.Count -and $values.Count -ge 1 -and $values.Count -le 32){
                $indexes=@(for($i=0;$i -lt $values.Count;$i++){if($null -ne $values[$i] -and [string]$values[$i] -ceq [string]$current[0]){$i}})
                if($indexes.Count -eq 1){
                    $label=([string]$labels[$indexes[0]]).Trim()
                    if($label -iin @('LAN','LAN Only','LAN or WLAN')){$r.firmwareProfile='dell-optiplex-wol';$r.wakeOnLan='enabled'}
                    elseif($label -iin @('Disable','Disabled')){$r.firmwareProfile='dell-optiplex-wol';$r.wakeOnLan='manual-required'}
                }
            }
        }
    }
}catch{}
}
# Only an F5-managed sshd can supply an automatic candidate. Never read a private key.
function SafeSshPath($path){
    $item=Get-Item -LiteralPath $path -Force -ErrorAction Stop
    if(($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0){return $false}
    $acl=Get-Acl -LiteralPath $path
    $owner=$acl.GetOwner([Security.Principal.SecurityIdentifier]).Value
    $allowed=@('S-1-5-18','S-1-5-32-544')
    if($owner -notin $allowed){return $false}
    $write=[Security.AccessControl.FileSystemRights]::WriteData -bor [Security.AccessControl.FileSystemRights]::AppendData -bor
        [Security.AccessControl.FileSystemRights]::WriteAttributes -bor [Security.AccessControl.FileSystemRights]::WriteExtendedAttributes -bor
        [Security.AccessControl.FileSystemRights]::Delete -bor [Security.AccessControl.FileSystemRights]::DeleteSubdirectoriesAndFiles -bor
        [Security.AccessControl.FileSystemRights]::ChangePermissions -bor [Security.AccessControl.FileSystemRights]::TakeOwnership
    foreach($rule in $acl.GetAccessRules($true,$true,[Security.Principal.SecurityIdentifier])){
        if($rule.AccessControlType -eq 'Allow' -and $rule.IdentityReference.Value -notin $allowed -and ($rule.FileSystemRights -band $write)){return $false}
    }
    return $true
}
try{
    if($r.sshService -eq 'running'){
        $root=Join-Path $env:ProgramFiles 'F5-DeviceOps-Service'
        $marker=Join-Path $root 'managed-ssh.json'
        $dir=Join-Path $env:ProgramData 'ssh'
        $pub=Join-Path $dir 'ssh_host_ed25519_key.pub'
        $parents=@($env:ProgramFiles,$env:ProgramData)
        $links=@($parents|Where-Object {((Get-Item -LiteralPath $_ -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0})
        if($links.Count -eq 0 -and (SafeSshPath $root) -and (SafeSshPath $marker) -and (SafeSshPath $dir) -and (SafeSshPath $pub) -and
           (Get-Item -LiteralPath $marker).Length -le 4096 -and (Get-Item -LiteralPath $pub).Length -le 1024){
            $m=Get-Content -LiteralPath $marker -Raw | ConvertFrom-Json
            if($m.schema -eq 1 -and $m.machine -ieq $env:COMPUTERNAME -and $m.profile){
                # OpenSSH writes UTF-8. The optional Windows account comment can contain non-ASCII text.
                $key=([IO.File]::ReadAllText($pub).Trim() -split ' ',3)
                if($key.Count -ge 2){
                    $r.sshHost=@{machine=$env:COMPUTERNAME;hostPublicKey=($key[0]+' '+$key[1]);serverPublicKey=[string]$m.profile.publicKey;adminUser=[string]$m.profile.adminUser}
                }
            }
        }
    }
}catch{}
if($f5SshOnly){$r|ConvertTo-Json -Compress -Depth 4;exit 0}
# Windows driver settings only. Strictly physical Ethernet (802.3); no fallback to
# wireless/virtual or unspecified media. Only the initial installer can opt into a
# single explicit Magic Packet change with NoRestart. No direct registry changes.
function WakeState($v){
    if($null -eq $v){return 'unknown'}
    switch([string]$v){'0'{'unsupported'} '1'{'disabled'} '2'{'enabled'} default{'unknown'}}
}
try{
    $adapters=@(Get-CimInstance -Namespace root\StandardCimv2 -ClassName MSFT_NetAdapter -ErrorAction Stop |
        Where-Object {$_.HardwareInterface -eq $true -and $_.Virtual -eq $false -and $_.NdisPhysicalMedium -eq 14})
    $settings=@(Get-CimInstance -Namespace root\StandardCimv2 -ClassName MSFT_NetAdapterPowerManagementSettingData -ErrorAction Stop)
    if($f5Prepare -and $adapters.Count -eq 1){
        $a=$adapters[0]
        $name=[string]$a.Name;$desc=[string]$a.InterfaceDescription
        $matches=@($settings|Where-Object {$_.Name -ieq $name -and $_.InterfaceDescription -ieq $desc})
        # Select one stable, explicit interface only. Reject wildcard-like names and
        # empty identifiers; never address by a wildcard or by a driver name alone.
        if($name -and $desc -and $name.Length -le 128 -and $desc.Length -le 256 -and
           $name -notmatch '[\x00-\x1f\x7f*?\[\]]' -and $desc -notmatch '[\x00-\x1f\x7f]' -and
           $a.InterfaceGuid -and $matches.Count -eq 1 -and $matches[0].InstanceID){
            $before=WakeState $matches[0].WakeOnMagicPacket
            if($before -eq 'enabled'){$r.windowsWakeAction='already-enabled'}
            elseif($before -eq 'disabled'){
                # Fresh read and identity check before changing exactly one property.
                $guid=[string]$a.InterfaceGuid;$instance=[string]$matches[0].InstanceID
                $fresh=@(Get-CimInstance -Namespace root\StandardCimv2 -ClassName MSFT_NetAdapter -ErrorAction Stop |
                    Where-Object {$_.HardwareInterface -eq $true -and $_.Virtual -eq $false -and $_.NdisPhysicalMedium -eq 14})
                $settings=@(Get-CimInstance -Namespace root\StandardCimv2 -ClassName MSFT_NetAdapterPowerManagementSettingData -ErrorAction Stop)
                $current=@($settings|Where-Object {$_.Name -ieq $name -and $_.InterfaceDescription -ieq $desc -and $_.InstanceID -eq $instance})
                if($fresh.Count -eq 1 -and [string]$fresh[0].InterfaceGuid -eq $guid -and $fresh[0].Name -ieq $name -and
                   $fresh[0].InterfaceDescription -ieq $desc -and $current.Count -eq 1 -and (WakeState $current[0].WakeOnMagicPacket) -eq 'disabled'){
                    $r.windowsWakeAction='uncertain'
                    try{
                        NetAdapter\Set-NetAdapterPowerManagement -InputObject $current[0] -WakeOnMagicPacket Enabled -NoRestart -Confirm:$false -ErrorAction Stop | Out-Null
                        $settings=@(Get-CimInstance -Namespace root\StandardCimv2 -ClassName MSFT_NetAdapterPowerManagementSettingData -ErrorAction Stop)
                        $after=@($settings|Where-Object {$_.Name -ieq $name -and $_.InterfaceDescription -ieq $desc -and $_.InstanceID -eq $instance})
                        if($after.Count -eq 1 -and (WakeState $after[0].WakeOnMagicPacket) -eq 'enabled'){$r.windowsWakeAction='configured-pending'}
                    }catch{
                        # No retry or restart. Refresh observation only, never report stale values.
                        $settings=@(Get-CimInstance -Namespace root\StandardCimv2 -ClassName MSFT_NetAdapterPowerManagementSettingData -ErrorAction Stop)
                    }
                }
            }
        }
    }
    if($adapters.Count -le 16){
        $rows=@(foreach($a in $adapters){
            $name=[string]$a.Name;$desc=[string]$a.InterfaceDescription
            if(!$name -or !$desc -or $name.Length -gt 128 -or $desc.Length -gt 256 -or $name -match '[\x00-\x1f\x7f]' -or $desc -match '[\x00-\x1f\x7f]'){continue}
            if(@($adapters|Where-Object {$_.Name -ieq $name}).Count -ne 1){continue}
            $matches=@($settings|Where-Object {$_.Name -ieq $name -and $_.InterfaceDescription -ieq $desc})
            $magic='unknown';$pattern='unknown'
            if($matches.Count -eq 1){$magic=WakeState $matches[0].WakeOnMagicPacket;$pattern=WakeState $matches[0].WakeOnPattern}
            @{name=$name;description=$desc;magicPacket=$magic;wakePattern=$pattern}
        })
        if($rows.Count -eq $adapters.Count){$r.windowsWakeAdapters=$rows}
    }
}catch{}
$r|ConvertTo-Json -Compress -Depth 4
""";
    // Retail model names must match exactly: MS-xxxx alone is shared by multiple variants.
    // These profiles are documentation-backed, not a readback of current UEFI variables.
    static readonly (string Model,string Code,string Profile)[] MsiModels=[
        ("B450 TOMAHAWK","MS-7C02","msi-b450-tomahawk"),
        ("B450M BAZOOKA V2","MS-7A38","msi-b450m-bazooka-v2"),
        ("MPG X570 GAMING PRO CARBON WIFI","MS-7B93","msi-mpg-x570-gaming-pro-carbon-wifi"),
        ("MAG X570 TOMAHAWK WIFI","MS-7C84","msi-mag-x570-tomahawk-wifi"),
        ("MAG B550 TOMAHAWK","MS-7C91","msi-mag-b550-tomahawk"),
        ("MAG B650 TOMAHAWK WIFI","MS-7D75","msi-mag-b650-tomahawk-wifi"),
        ("MAG B760 TOMAHAWK WIFI","MS-7D96","msi-mag-b760-tomahawk-wifi"),
        ("MAG B760 TOMAHAWK WIFI DDR4","MS-7D96","msi-mag-b760-tomahawk-wifi-ddr4"),
        ("MAG X670E TOMAHAWK WIFI","MS-7E12","msi-mag-x670e-tomahawk-wifi"),
        ("MAG X870 TOMAHAWK WIFI","MS-7E51","msi-mag-x870-tomahawk-wifi"),
        ("PRO Z790-P WIFI","MS-7E06","msi-pro-z790-p-wifi"),
        ("Z790 GAMING PLUS WIFI","MS-7E06","msi-z790-gaming-plus-wifi"),
        ("PRO Z690-A DDR4","MS-7D25","msi-pro-z690-a-ddr4"),
        ("PRO Z690-A WIFI DDR4","MS-7D25","msi-pro-z690-a-wifi-ddr4"),
        ("PRO Z690-P DDR4","MS-7D36","msi-pro-z690-p-ddr4"),
        ("PRO Z690-P WIFI","MS-7D33","msi-pro-z690-p-wifi")
    ];
    static readonly string[] MsiManufacturers=["Micro-Star International Co., Ltd.","Micro-Star International Co., Ltd","Micro-Star International","MSI"];
    internal static string? MsiProfile(string? board,string? bios){
        if(!Text(board)||!Text(bios)||string.IsNullOrWhiteSpace(board)||string.IsNullOrWhiteSpace(bios))return null;
        foreach(var vendor in MsiManufacturers){
            if(!board.StartsWith(vendor+" ",StringComparison.OrdinalIgnoreCase))continue;
            var model=board[(vendor.Length+1)..].Trim();
            foreach(var m in MsiModels)
                if(model.Equals(m.Model,StringComparison.OrdinalIgnoreCase)||model.Equals(m.Model+" ("+m.Code+")",StringComparison.OrdinalIgnoreCase))return m.Profile;
        }
        return null;
    }
    /// <summary>Подбирает рекомендацию для ручной проверки Wake-on-LAN с учётом распознанной модели и состояния прошивки.</summary>
    public static string? ManualGuidance(StationPreparationReport? report){
        if(report==null||!Valid(report))return null;
        if(report.WakeOnLan=="manual-required"&&report.FirmwareProfile=="dell-optiplex-wol")
            return "Dell OptiPlex: в окно обслуживания проверьте BIOS → Power Management (или Power) → Wake on LAN. Если имеется LAN Only, выберите его для проводной сети; не выбирайте PXE Boot, WLAN или иные режимы. Названия зависят от модели. Проверьте драйвер и физическое пробуждение; автоматической записи и перезагрузки нет.";
        if(report.WakeOnLan=="manual-required")
            return "Lenovo ThinkCentre: при обслуживании BIOS → Power → Automatic Power On → Wake on LAN = Enabled. Перезагрузка автоматически не выполняется.";
        if(report.WakeOnLan=="manual-review"&&report.FirmwareProfile is ("msi-pro-z790-p-wifi" or "msi-z790-gaming-plus-wifi" or "msi-pro-z690-a-ddr4" or "msi-pro-z690-a-wifi-ddr4" or "msi-pro-z690-p-ddr4" or "msi-pro-z690-p-wifi"))
            return "MSI: в окно обслуживания проверьте BIOS (Delete, F7) → Settings → Advanced → Power Management Setup → ErP Ready = Disabled; Wake Up Event Setup → Wake Up Event By = BIOS (если требуется открыть параметры); Resume By PCI/PCI-E/Networking Device = Enabled для используемого Ethernet. Если имеется отдельный Resume By Intel Onboard LAN, проверьте Enabled для встроенного Intel LAN. Пункты зависят от версии BIOS; отсутствующие пропустите. Не включайте отдельное пробуждение Wi-Fi, RTC или USB ради WoL. Текущие значения UEFI неизвестны, физическое пробуждение не проверено. Автоматической перезагрузки нет.";
        if(report.WakeOnLan=="manual-review")
            return "MSI: модель найдена в документации, текущие значения BIOS неизвестны. В окно обслуживания проверьте Advanced (при наличии Settings → Advanced) → Power Management Setup → ErP Ready = Disabled; Wake Up Event Setup → Wake Up Event By = BIOS (если требуется открыть следующие пункты), Resume By PCI-E / PCI / Networking Device (название зависит от BIOS) = Enabled для используемого Ethernet-контроллера. Меняйте только отличающиеся доступные параметры для WoL. При отсутствии пункта пропустите его. Проверьте физическое пробуждение; автоматической перезагрузки нет.";
        return null;
    }
    static bool Text(string? s)=>s==null||s.Length<=256&&!s.Any(char.IsControl);
    // Local evidence is not a successful remote login. The server verifies the pinned host separately.
    /// <summary>Сверяет запущенную службу, имя станции и параметры политики SSH до отдельной сетевой проверки.</summary>
    public static bool ConfirmsLocalSsh(StationPreparationReport? report,SshProfile policy,string machine)=>
        report is {SshPolicy:"configured",SshService:"running",SshHost:{} host}&&Valid(report)&&
        string.Equals(host.Machine,machine,StringComparison.OrdinalIgnoreCase)&&
        host.AdminUser==policy.AdminUser&&host.ServerPublicKey==policy.PublicKey;

    /// <summary>Приводит имя ПК и ключи к каноническому виду, отклоняя некорректные данные и совпадение двух ключей.</summary>
    public static SshHostObservation? NormalizeHost(SshHostObservation? h){
        if(h==null||h.Machine==null||!System.Text.RegularExpressions.Regex.IsMatch(h.Machine,@"\A[A-Za-z0-9][A-Za-z0-9-]{0,14}\z"))return null;
        try{
            var host=SshManagement.Validate(new(h.AdminUser,h.HostPublicKey));
            var server=SshManagement.Validate(new(h.AdminUser,h.ServerPublicKey));
            if(host.PublicKey==server.PublicKey)return null;
            return new(h.Machine.ToUpperInvariant(),host.PublicKey,server.PublicKey,server.AdminUser);
        }catch(Exception e) when(e is InvalidDataException or FormatException or ArgumentException){return null;}
    }
    static bool WakeSetting(string? value)=>value is ("unknown" or "unsupported" or "disabled" or "enabled");
    static bool ValidWakeAction(StationPreparationReport r)=>r.WindowsWakeAction switch{
        null or "skipped" or "uncertain"=>true,
        "already-enabled" or "configured-pending"=>r.WindowsWakeAdapters is {Length:1} rows&&rows[0]?.MagicPacket=="enabled",
        _=>false
    };
    static bool ValidAdapters(PreparationNic[]? rows)=>rows==null||rows.Length<=16&&
        rows.All(n=>n!=null&&n.Name is {Length:>0 and <=128}&&n.Description is {Length:>0 and <=256}&&
            !string.IsNullOrWhiteSpace(n.Name)&&!string.IsNullOrWhiteSpace(n.Description)&&Text(n.Name)&&Text(n.Description)&&WakeSetting(n.MagicPacket)&&WakeSetting(n.WakePattern))&&
        rows.Select(n=>n.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count()==rows.Length;
    /// <summary>Проверяет структуру необязательного отчёта и согласованность сведений SSH, прошивки и адаптеров.</summary>
    public static bool Valid(StationPreparationReport? r)=>r==null||
        r.Schema==1&&Guid.TryParseExact(r.StationId,"N",out var id)&&r.StationId==id.ToString("N")&&r.At> DateTimeOffset.UnixEpoch&&
        r.SshPolicy is ("not-requested" or "configured" or "failed" or "unknown")&&r.SshService is ("unknown" or "not-detected" or "running" or "stopped" or "other")&&
        (r.SshSetupIssue==null||r.SshPolicy=="failed"&&InstallationStatus.SshIssueText(r.SshSetupIssue)!=null)&&
        Text(r.Board)&&Text(r.Bios)&&ValidAdapters(r.WindowsWakeAdapters)&&ValidWakeAction(r)&&(r.SshHost==null||r.SshService=="running"&&NormalizeHost(r.SshHost)==r.SshHost)&&ValidFirmware(r);
    static bool ValidFirmware(StationPreparationReport r)=>
        (r.FirmwareProfile=="unknown"&&r.WakeOnLan=="unknown")||
        (r.FirmwareProfile=="lenovo-thinkcentre-wol"&&r.WakeOnLan is ("enabled" or "manual-required"))||
        (r.FirmwareProfile=="dell-optiplex-wol"&&r.Board!=null&&r.Board.StartsWith("Dell Inc. ",StringComparison.OrdinalIgnoreCase)&&!string.IsNullOrWhiteSpace(r.Bios)&&r.WakeOnLan is ("enabled" or "manual-required"))||
        (r.WakeOnLan=="manual-review"&&MsiProfile(r.Board,r.Bios) is {} profile&&r.FirmwareProfile==profile);
    // Preserve independent observations; malformed NIC data must not erase a valid SSH candidate or firmware snapshot.
    // Do not sanitize reports received from other stations: their validation remains strict.
    static StationPreparationReport NormalizeLocalObservation(StationPreparationReport r){
        if(r.SshService is not ("unknown" or "not-detected" or "running" or "stopped" or "other"))r=r with{SshService="unknown"};
        if(r.SshHost!=null&&(r.SshService!="running"||NormalizeHost(r.SshHost)!=r.SshHost))r=r with{SshHost=null};
        if(!ValidFirmware(r))r=r with{FirmwareProfile="unknown",WakeOnLan="unknown"};
        if(!ValidAdapters(r.WindowsWakeAdapters))r=r with{WindowsWakeAdapters=null};
        if(!ValidWakeAction(r))r=r with{WindowsWakeAction="uncertain"};
        return r;
    }
    static string? Clean(string? s)=>string.IsNullOrWhiteSpace(s)?null:new string(s.Where(c=>!char.IsControl(c)).Take(256).ToArray());
    /// <summary>Загружает проверенный первичный или повторный отчёт только для запрошенной станции.</summary>
    public static StationPreparationReport? Read(string root,string stationId,bool recheck=false){
        try{
            var path=Path.Combine(root,recheck?RecheckName:Name);var info=new FileInfo(path);
            if(!info.Exists||info.Length>MaxReportBytes||(info.Attributes&FileAttributes.ReparsePoint)!=0)return null;
            var r=JsonSerializer.Deserialize<StationPreparationReport>(File.ReadAllText(path),Json);
            return r!=null&&Valid(r)&&r.StationId==stationId?r:null;
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException){return null;}
    }
    // Continue draining after the limit to avoid deadlocking a child on a full pipe.
    // The existing timeout bounds execution even when the child keeps writing.
    static async Task<string?> ReadBounded(StreamReader reader,CancellationToken ct){
        var buffer=new char[1024];var text=new StringBuilder();bool overflow=false;
        while(true){
            int count=await reader.ReadAsync(buffer.AsMemory(),ct);
            if(count==0)return overflow?null:text.ToString();
            if(overflow)continue;
            if(text.Length+count>MaxOutputChars){overflow=true;text.Clear();}
            else text.Append(buffer,0,count);
        }
    }
    // A network change only needs the public host key and service state.
    // Avoid BIOS/driver work and never rewrite the administrator's preparation reports.
    /// <summary>Собирает текущие признаки SSH при изменении сети, сохраняя существующие отчёты подготовки.</summary>
    public static async Task<StationPreparationReport> ObserveSsh(string stationId,CancellationToken ct){
        var o=await Probe(ct,sshOnly:true);
        return new(1,stationId,DateTimeOffset.UtcNow,"unknown",o.SshService,null,null,"unknown","unknown",SshHost:o.SshHost);
    }
    static async Task<Observation> Probe(CancellationToken ct,bool prepare=false,bool sshOnly=false){
        var unknown=new Observation("unknown",null,null,"unknown","unknown");
        if(!OperatingSystem.IsWindows())return unknown;
        var exe=Path.Combine(Environment.SystemDirectory,"WindowsPowerShell","v1.0","powershell.exe");
        var start=new ProcessStartInfo(exe){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=Encoding.UTF8};
        ManagedSsh.UseSystemModules(start);
        foreach(var a in new[]{"-NoLogo","-NoProfile","-NonInteractive","-EncodedCommand",Convert.ToBase64String(Encoding.Unicode.GetBytes((sshOnly?"$f5SshOnly=$true\n":"$f5SshOnly=$false\n")+(prepare?"$f5Prepare=$true\n":"$f5Prepare=$false\n")+Script))})start.ArgumentList.Add(a);
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromSeconds(30));
        using var p=Process.Start(start)??throw new IOException("Preparation probe unavailable");
        try{
            p.StandardInput.Close();
            var output=ReadBounded(p.StandardOutput,timeout.Token);var errors=ReadBounded(p.StandardError,timeout.Token);
            await p.WaitForExitAsync(timeout.Token);
            var json=await output;var stderr=await errors;
            var result=p.ExitCode==0&&json!=null&&stderr!=null?JsonSerializer.Deserialize<Observation>(json,Json)??unknown:unknown;
            if(result.FirmwareProfile=="unknown"&&result.WakeOnLan=="unknown"&&MsiProfile(result.Board,result.Bios) is {} msi)
                result=result with{FirmwareProfile=msi,WakeOnLan="manual-review"};
            return result with{SshHost=NormalizeHost(result.SshHost)};
        }finally{try{if(!p.HasExited)p.Kill(true);}catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}}
    }
    // Claim before any driver write; a crash or interrupted install cannot replay it.
    static bool ClaimWakeAttempt(string root){
        try{
            using var f=new FileStream(Path.Combine(root,AttemptName),FileMode.CreateNew,FileAccess.Write,FileShare.None);
            f.WriteByte(1);f.Flush(true);return true;
        }catch(IOException){return false;}catch(UnauthorizedAccessException){return false;}
    }
    /// <summary>Сохраняет первый отчёт установки с однократной попыткой настройки пробуждения в Windows.</summary>
    public static async Task<StationPreparationReport?> CaptureInitial(string root,string stationId,string sshPolicy,CancellationToken ct,string? sshSetupIssue=null){
        var path=Path.Combine(root,Name);
        if(File.Exists(path))return Read(root,stationId);
        bool prepare=OperatingSystem.IsWindows()&&ClaimWakeAttempt(root);
        Observation o;
        try{o=await Probe(ct,prepare);}catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or OperationCanceledException or System.ComponentModel.Win32Exception){
            o=new("unknown",null,null,"unknown","unknown");
        }
        var report=new StationPreparationReport(1,stationId,DateTimeOffset.UtcNow,sshPolicy,o.SshService,Clean(o.Board),Clean(o.Bios),o.FirmwareProfile,o.WakeOnLan,o.WindowsWakeAdapters,prepare?o.WindowsWakeAction??"uncertain":File.Exists(Path.Combine(root,AttemptName))?"uncertain":"skipped",o.SshHost,sshSetupIssue);
        report=NormalizeLocalObservation(report);
        if(!Valid(report))return null;
        var temp=Path.Combine(root,Guid.NewGuid().ToString("N")+".preparation.tmp");
        try{
            File.WriteAllText(temp,JsonSerializer.Serialize(report,Json));
            File.Move(temp,path,false);return report;
        }catch(IOException) when(File.Exists(path)){return Read(root,stationId);}
        finally{if(File.Exists(temp))File.Delete(temp);}
    }
    static readonly SemaphoreSlim RecheckGate=new(1,1);
    static bool Due(StationPreparationReport? report,DateTimeOffset now)=>report==null||report.At>now.AddMinutes(2)||now-report.At>=TimeSpan.FromMinutes(5);
    /// <summary>Обновляет отдельный отчёт проверки по запросу администратора без повторной установки или замены первого отчёта.</summary>
    public static async Task<StationPreparationReport> CaptureRecheck(string root,string stationId,CancellationToken ct){
        var requested=DateTimeOffset.UtcNow;
        await RecheckGate.WaitAsync(ct);
        try{
            var latest=Read(root,stationId,true);
            if(latest!=null&&latest.At>=requested)return latest;
            return await CaptureRecheckCore(root,stationId,ct);
        }finally{RecheckGate.Release();}
    }
    /// <summary>Выполняет только свежую фоновую проверку, не создавая задания и не меняя конфигурацию.</summary>
    public static async Task CaptureRecheckIfDue(string root,string stationId,CancellationToken ct){
        if(!await RecheckGate.WaitAsync(0,ct))return;
        try{
            var now=DateTimeOffset.UtcNow;
            if(Due(Read(root,stationId,true)??Read(root,stationId),now))
                await CaptureRecheckCore(root,stationId,ct);
        }finally{RecheckGate.Release();}
    }
    static async Task<StationPreparationReport> CaptureRecheckCore(string root,string stationId,CancellationToken ct){
        // No installation is attempted here. Its historical outcome belongs to the initial report only.
        var o=await Probe(ct);
        var report=new StationPreparationReport(1,stationId,DateTimeOffset.UtcNow,"unknown",o.SshService,Clean(o.Board),Clean(o.Bios),o.FirmwareProfile,o.WakeOnLan,o.WindowsWakeAdapters,null,o.SshHost);
        report=NormalizeLocalObservation(report);
        if(!Valid(report))throw new InvalidDataException("Invalid preparation observation");
        var path=Path.Combine(root,RecheckName);var temp=Path.Combine(root,Guid.NewGuid().ToString("N")+".preparation.tmp");
        try{
            if(File.Exists(path)&&(File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new IOException("Unexpected preparation report link");
            File.WriteAllText(temp,JsonSerializer.Serialize(report,Json));
            File.Move(temp,path,true);return report;
        }finally{if(File.Exists(temp))File.Delete(temp);}
    }
    /// <summary>Проверяет обработку данных подготовки станции и защиту первичных наблюдений от повторной записи.</summary>
    public static void SelfTest(){
        var shell=new ProcessStartInfo(Path.Combine("WindowsPowerShell","v1.0","powershell.exe")){UseShellExecute=false};
        shell.Environment["PSModulePath"]="foreign-modules";
        ManagedSsh.UseSystemModules(shell);
        if(shell.Environment["PSModulePath"]!=Path.Combine("WindowsPowerShell","v1.0","Modules"))
            throw new Exception("Windows PowerShell inherited foreign modules");
        var id=new string('a',32);
        var r=new StationPreparationReport(1,id,DateTimeOffset.UtcNow,"configured","running","LENOVO board","1.0","lenovo-thinkcentre-wol","manual-required");
        if(!Valid(r)||Valid(r with{FirmwareProfile="unknown"})||Valid(r with{SshPolicy="ready"})||Valid(r with{WakeOnLan="unsupported"})||Valid(r with{Board="x\n"})||Valid(r with{StationId="other"}))throw new Exception("Station preparation validation");
        var failed=r with{SshPolicy="failed",SshService="not-detected",SshSetupIssue="account"};
        if(!Valid(failed)||!Valid(failed with{SshSetupIssue=null})||Valid(failed with{SshSetupIssue="exception text"})||
           Valid(failed with{SshPolicy="configured"})||Valid(failed with{SshPolicy="unknown"}))
            throw new Exception("Invalid SSH installation diagnostics");
        foreach(var stage in new[]{1,27,28,31,32,33,34,35,36,37,38,39}){
            var error=new SshSetupException(stage);
            if(error.Code!=(stage is 27 or 28?stage:22)||!Valid(failed with{SshSetupIssue=error.Issue})||
               stage>=27&&error.Issue=="setup")throw new Exception("SSH install code classification");
        }
        var dell=r with{Board="Dell Inc. 0TEST",FirmwareProfile="dell-optiplex-wol"};
        if(!Valid(dell)||!Valid(dell with{WakeOnLan="enabled"})||ManualGuidance(dell)?.Contains("Dell OptiPlex",StringComparison.Ordinal)!=true||
           ManualGuidance(dell with{WakeOnLan="enabled"})!=null||Valid(dell with{Board="MSI unknown"})||
           Valid(dell with{Bios=null})||Valid(dell with{WakeOnLan="manual-review"}))throw new Exception("Dell read-only firmware evidence validation");
        foreach(var m in MsiModels){
            var board="Micro-Star International Co., Ltd. "+m.Model+" ("+m.Code+")";
            var msi=r with{Board=board,FirmwareProfile=m.Profile,WakeOnLan="manual-review"};
            if(MsiProfile(board,"1.0")!=m.Profile||!Valid(msi)||ManualGuidance(msi)==null||
               Valid(msi with{WakeOnLan="enabled"})||Valid(msi with{WakeOnLan="manual-required"})||
               Valid(msi with{Board="Other "+m.Model})||Valid(msi with{Bios=null})||
               MsiProfile("MSI "+m.Code,"1.0")!=null||MsiProfile("MSI "+m.Model+" OEM","1.0")!=null||
               MsiProfile("MSI "+m.Model+" (MS-9999)","1.0")!=null)throw new Exception("MSI documented profile validation");
        }
        if(MsiProfile("MSI B450 TOMAHAWK MAX","1.0")!=null||MsiProfile("MSI UNKNOWN","1.0")!=null||
           ManualGuidance(r with{Board="MSI unknown",FirmwareProfile="unknown",WakeOnLan="unknown"})!=null)throw new Exception("Unknown MSI must not request manual settings");
        var z790=r with{Board="Micro-Star International Co., Ltd. PRO Z790-P WIFI (MS-7E06)",FirmwareProfile="msi-pro-z790-p-wifi",WakeOnLan="manual-review"};
        if(!Valid(z790)||ManualGuidance(z790)?.Contains("Resume By Intel Onboard LAN",StringComparison.Ordinal)!=true||
           !Valid(z790 with{Board="MSI Z790 GAMING PLUS WIFI (MS-7E06)",FirmwareProfile="msi-z790-gaming-plus-wifi"})||
           Valid(z790 with{Board="MSI Z790 GAMING PLUS WIFI (MS-7E06)"})||
           MsiProfile("MSI PRO Z790-P WIFI DDR4 (MS-7E06)","1.0")!=null||
           MsiProfile("MSI MS-7E06","1.0")!=null||
           MsiProfile("MSI PRO Z690-P WIFI DDR4","1.0")!=null||
           MsiProfile("MSI PRO Z690-P WIFI (MS-7D36)","1.0")!=null||
           MsiProfile("MSI PRO Z690-A DDR4 (MS-7D25)","1.0")!="msi-pro-z690-a-ddr4"||
           MsiProfile("MSI PRO Z690-A WIFI DDR4 (MS-7D25)","1.0")!="msi-pro-z690-a-wifi-ddr4")throw new Exception("F5 club Z690/Z790 profile identity");
        var hostBlob=new byte[51];System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(hostBlob,11);Encoding.ASCII.GetBytes("ssh-ed25519").CopyTo(hostBlob,4);System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(hostBlob.AsSpan(15),32);
        var hostKey="ssh-ed25519 "+Convert.ToBase64String(hostBlob);hostBlob[50]=1;var serverKey="ssh-ed25519 "+Convert.ToBase64String(hostBlob);
        var host=NormalizeHost(new("pc-01",hostKey+" comment",serverKey,"Admin"));
        if(host==null||host.Machine!="PC-01"||!Valid(r with{SshHost=host})||Valid(r with{SshHost=host,SshService="stopped"})||NormalizeHost(host with{HostPublicKey=serverKey})!=null||NormalizeHost(host with{Machine="bad host"})!=null)throw new Exception("SSH public host observation");
        var nic=new PreparationNic("Ethernet","Test controller","enabled","unsupported");
        if(!Valid(r with{WindowsWakeAdapters=[nic]})||!Valid(r with{WindowsWakeAdapters=[]})||
            !Valid(r with{WindowsWakeAdapters=[nic with{MagicPacket="unknown"}]})||
            Valid(r with{WindowsWakeAdapters=[nic,nic with{Name="ethernet"}]})||
            Valid(r with{WindowsWakeAdapters=[nic with{MagicPacket="ready"}]})||
            Valid(r with{WindowsWakeAdapters=[nic with{Name=""}]})||
            Valid(r with{WindowsWakeAdapters=Enumerable.Range(0,17).Select(i=>nic with{Name="Ethernet "+i}).ToArray()}))
            throw new Exception("Windows wake driver observation validation");
        if(!Valid(r with{WindowsWakeAdapters=[nic],WindowsWakeAction="configured-pending"})||
           !Valid(r with{WindowsWakeAction="uncertain"})||
           Valid(r with{WindowsWakeAction="configured-pending"})||
           Valid(r with{WindowsWakeAdapters=[nic with{MagicPacket="disabled"}],WindowsWakeAction="configured-pending"})||
           Valid(r with{WindowsWakeAdapters=[nic],WindowsWakeAction="ready"}))throw new Exception("Windows wake action evidence");
        var evidence=r with{SshHost=host,SshPolicy="configured"};
        var expectedProfile=new SshProfile(host.AdminUser,host.ServerPublicKey);
        if(!ConfirmsLocalSsh(evidence,expectedProfile,host.Machine)||
           ConfirmsLocalSsh(evidence,expectedProfile,"OTHER-PC")||
           ConfirmsLocalSsh(evidence,expectedProfile with{PublicKey=host.HostPublicKey},host.Machine)||
           ConfirmsLocalSsh(evidence with{SshPolicy="failed"},expectedProfile,host.Machine)||
           ConfirmsLocalSsh(evidence with{SshHost=null},expectedProfile,host.Machine))
            throw new Exception("Local SSH preparation proof mismatch");
        var good=r with{SshHost=host,WindowsWakeAdapters=[nic],WindowsWakeAction="configured-pending"};
        var badNic=good with{WindowsWakeAdapters=[nic,nic with{Name="ethernet"}]};
        var normalized=NormalizeLocalObservation(badNic);
        if(Valid(badNic)||!Valid(normalized)||normalized.WindowsWakeAdapters!=null||normalized.WindowsWakeAction!="uncertain"||
            normalized.SshHost!=host||normalized.WakeOnLan!=good.WakeOnLan)throw new Exception("Invalid NIC must not erase independent SSH or firmware evidence");
        var badFirmware=good with{FirmwareProfile="unknown"};
        normalized=NormalizeLocalObservation(badFirmware);
        if(Valid(badFirmware)||!Valid(normalized)||normalized.WakeOnLan!="unknown"||normalized.SshHost!=host||
            normalized.WindowsWakeAction!="configured-pending")throw new Exception("Invalid firmware must not erase verified NIC evidence");
        var badHost=good with{SshService="stopped"};
        normalized=NormalizeLocalObservation(badHost);
        if(Valid(badHost)||!Valid(normalized)||normalized.SshHost!=null||normalized.SshService!="stopped"||
            normalized.WindowsWakeAction!="configured-pending")throw new Exception("Invalid SSH candidate must not erase independent observations");
        if(Valid(NormalizeLocalObservation(good with{StationId="other"}))||Valid(NormalizeLocalObservation(good with{SshPolicy="ready"})))throw new Exception("Invalid report identity or policy must still fail");
        var dir=Path.Combine(Path.GetTempPath(),"f5-preparation-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(dir);
        try{
            if(!ClaimWakeAttempt(dir)||ClaimWakeAttempt(dir))throw new Exception("Initial wake attempt must not repeat");
            File.WriteAllText(Path.Combine(dir,Name),JsonSerializer.Serialize(r,Json));
            if(Due(r,r.At.AddMinutes(4))||!Due(r,r.At.AddMinutes(5))||!Due(null,r.At)||Read(dir,id)!=r||Read(dir,new string('b',32))!=null||CaptureInitial(dir,id,"failed",CancellationToken.None).GetAwaiter().GetResult()!=r||Read(dir,id,true)!=null)throw new Exception("Station preparation one-time evidence");
            var newer=r with{At=r.At.AddSeconds(5),WakeOnLan="enabled"};
            File.WriteAllText(Path.Combine(dir,RecheckName),JsonSerializer.Serialize(newer,Json));
            if(Read(dir,id,true)!=newer||Read(dir,id)!=r||Read(dir,new string('b',32),true)!=null)throw new Exception("Recheck must not replace original evidence");
            var large=newer with{WindowsWakeAdapters=Enumerable.Range(0,16).Select(i=>new PreparationNic(i+new string('Ж',120),new string('Я',256),"enabled","unknown")).ToArray()};
            File.WriteAllText(Path.Combine(dir,RecheckName),JsonSerializer.Serialize(large,Json));
            if(new FileInfo(Path.Combine(dir,RecheckName)).Length<=8192||Read(dir,id,true)?.WindowsWakeAdapters?.Length!=16||Read(dir,id)!=r)
                throw new Exception("Large bounded preparation report");
            using var input=new MemoryStream(Encoding.UTF8.GetBytes(new string('x',MaxOutputChars+1)));
            using var reader=new StreamReader(input);
            if(ReadBounded(reader,CancellationToken.None).GetAwaiter().GetResult()!=null)throw new Exception("Preparation output limit");
            var unicodeJson=JsonSerializer.Serialize(large, new JsonSerializerOptions(Json){Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping});
            using var unicodeInput=new MemoryStream(Encoding.UTF8.GetBytes(unicodeJson));
            using var unicodeReader=new StreamReader(unicodeInput,Encoding.UTF8);
            var decoded=ReadBounded(unicodeReader,CancellationToken.None).GetAwaiter().GetResult();
            if(decoded!=unicodeJson||JsonSerializer.Deserialize<StationPreparationReport>(decoded!,Json)?.WindowsWakeAdapters?[0].Description!=large.WindowsWakeAdapters![0].Description)
                throw new Exception("Preparation UTF-8 observation roundtrip");
            using var exactInput=new MemoryStream(Encoding.UTF8.GetBytes(new string('x',MaxOutputChars)));
            using var exactReader=new StreamReader(exactInput,Encoding.UTF8);
            if(ReadBounded(exactReader,CancellationToken.None).GetAwaiter().GetResult()?.Length!=MaxOutputChars)
                throw new Exception("Preparation exact output limit");
        }finally{Directory.Delete(dir,true);}
        Console.WriteLine("PASS: station preparation immutable report and validation (no firmware access)");
    }
}
