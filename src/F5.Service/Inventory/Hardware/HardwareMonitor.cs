using System.Diagnostics;
using System.Text;
using System.Text.Json;
using F5.Shared;

// Fixed, local read-only collector. Never accepts executable text or arguments from the API.
sealed class HardwareMonitor(string? stationId=null) {
    readonly FastHardware fast=new();
    HardwareSample? cached; DateTimeOffset? detailedAt; DateTimeOffset nextDetailed; bool detailFailed;
    static readonly TimeSpan DetailedInterval=TimeSpan.FromMinutes(10);
    WindowsEventHealth? eventHealth;DateTimeOffset nextEvents;
    const string Script = """
$ErrorActionPreference='Stop'
[Console]::OutputEncoding=[Text.Encoding]::UTF8
$warnings=[Collections.Generic.List[string]]::new()
$r=@{cpu=$null;cpuLoad=$null;cpuTemperature=$null;ramTotal=$null;ramFree=$null;board=$null;bios=$null;windows=$null;gpus=@();disks=@();volumes=@();warnings=@();software=@();monitors=@();parts=@{processors=$null;memory=$null;storage=$null;network=$null};configuration=@{powerScheme=$null;powerSchemeName=$null;displayDrivers=$null}}
try { $p=@(Get-CimInstance Win32_Processor); $r.cpu=($p.Name -join ' / '); $r.cpuLoad=($p | Where-Object {$null -ne $_.LoadPercentage} | Measure-Object LoadPercentage -Average).Average } catch {$warnings.Add('CPU: CIM unavailable')}
try { $o=Get-CimInstance Win32_OperatingSystem; $r.windows=$o.Caption+' / '+$o.Version+' / '+$o.BuildNumber; $r.ramTotal=[long]$o.TotalVisibleMemorySize*1024; $r.ramFree=[long]$o.FreePhysicalMemory*1024 } catch {$warnings.Add('RAM/OS: CIM unavailable')}
try { $b=Get-CimInstance Win32_BaseBoard | Select-Object -First 1; $r.board=$b.Manufacturer+' '+$b.Product; $r.bios=(Get-CimInstance Win32_BIOS | Select-Object -First 1).SMBIOSBIOSVersion } catch {$warnings.Add('Board/BIOS: CIM unavailable')}
# Model/capacity only: no serial numbers, MAC addresses, user names or hardware instance identifiers.
try {
    $items=@(Get-CimInstance Win32_Processor | Select-Object -First 17)
    if($items.Count -gt 0 -and $items.Count -le 16){$r.parts.processors=@($items | ForEach-Object {@{model=([string]$_.Name).Trim();cores=if($_.NumberOfCores -gt 0){[int]$_.NumberOfCores}else{$null};threads=if($_.NumberOfLogicalProcessors -gt 0){[int]$_.NumberOfLogicalProcessors}else{$null}}})}
} catch {}
try {
    $items=@(Get-CimInstance Win32_PhysicalMemory | Select-Object -First 65)
    if($items.Count -gt 0 -and $items.Count -le 64){$r.parts.memory=@($items | ForEach-Object {@{slot=([string]$_.DeviceLocator).Trim();manufacturer=([string]$_.Manufacturer).Trim();partNumber=([string]$_.PartNumber).Trim();capacity=if($_.Capacity -gt 0){[long]$_.Capacity}else{$null};configuredSpeed=if($_.ConfiguredClockSpeed -gt 0){[int]$_.ConfiguredClockSpeed}else{$null}}})}
} catch {}
try {
    $items=@(Get-PhysicalDisk | Select-Object -First 33)
    if($items.Count -gt 0 -and $items.Count -le 32){$r.parts.storage=@($items | ForEach-Object {@{model=([string]$_.FriendlyName).Trim();bus=[string]$_.BusType;media=[string]$_.MediaType;capacity=if($_.Size -gt 0){[long]$_.Size}else{$null}}})}
} catch {}
try {
    $items=@(Get-CimInstance Win32_NetworkAdapter -Filter 'PhysicalAdapter=True' | Select-Object -First 33)
    if($items.Count -gt 0 -and $items.Count -le 32){$r.parts.network=@($items | ForEach-Object {@{model=([string]$_.Name).Trim()}})}
} catch {}
# Optional existing LibreHardwareMonitor WMI provider. No driver installation or security changes.
try { $t=@(Get-CimInstance -Namespace root/LibreHardwareMonitor -ClassName Sensor | Where-Object {$_.SensorType -eq 'Temperature' -and $_.Identifier -match '^/(intelcpu|amdcpu)/' -and $_.Name -match 'Package|Tctl/Tdie|CPU Core \(Tdie\)' -and $null -ne $_.Value}); if($t.Count){$r.cpuTemperature=($t | Measure-Object Value -Maximum).Maximum} } catch {}
if($null -eq $r.cpuTemperature){$warnings.Add('CPU temperature: compatible sensor unavailable')}
try { $r.volumes=@(Get-CimInstance Win32_LogicalDisk -Filter 'DriveType=3' | Where-Object {$null -ne $_.Size -and $_.Size -gt 0 -and $null -ne $_.FreeSpace} | Select-Object -First 32 | ForEach-Object {@{name=$_.DeviceID;total=[long]$_.Size;free=[long]$_.FreeSpace}}) } catch {$warnings.Add('Volumes: CIM unavailable')}
try { $r.disks=@(Get-PhysicalDisk | Select-Object -First 16 | ForEach-Object { $d=$_; $t=$null; try {$t=$d | Get-StorageReliabilityCounter -ErrorAction Stop} catch {}; @{name=[string]$d.FriendlyName;bus=[string]$d.BusType;health=[string]$d.HealthStatus;temperature=if($null -ne $t.Temperature -and $t.Temperature -gt 0){[double]$t.Temperature}else{$null};wear=if($null -ne $t.Wear){[double]$t.Wear}else{$null};powerOnHours=if($null -ne $t.PowerOnHours){[long]$t.PowerOnHours}else{$null}} }) } catch {$warnings.Add('Physical disks: Storage provider unavailable')}
try { $r.gpus=@(Get-CimInstance Win32_VideoController | Select-Object -First 16 | ForEach-Object {@{name=[string]$_.Name;driver=[string]$_.DriverVersion;bus=$null;temperature=$null;load=$null;usedMiB=$null;totalMiB=$null}}) } catch {$warnings.Add('GPU: CIM unavailable')}
# Read-only active machine power scheme and consistent CIM driver versions.
try {
    $plans=@(Get-CimInstance -Namespace root\cimv2\power -ClassName Win32_PowerPlan -Filter 'IsActive=True')
    if($plans.Count -eq 1 -and $plans[0].InstanceID -match '\{([0-9a-fA-F-]{36})\}'){
        $r.configuration.powerScheme=$Matches[1].ToLowerInvariant()
        $r.configuration.powerSchemeName=([string]$plans[0].ElementName).Trim()
    }
} catch {}
if(-not $warnings.Contains('GPU: CIM unavailable') -and $r.gpus.Count -gt 0 -and $r.gpus.Count -lt 16){
    $r.configuration.displayDrivers=@($r.gpus | ForEach-Object {@{model=$_.name;version=$_.driver}})
}
try { $r.software=@(Get-ItemProperty -Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*','HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*' -ErrorAction SilentlyContinue | Where-Object {$_.DisplayName -match '^(Logitech G HUB|NVIDIA App|NVIDIA Graphics Driver|NVIDIA GeForce Experience|MSI Center)(\s|$)'} | Select-Object -First 32 | ForEach-Object {@{name=[string]$_.DisplayName;version=[string]$_.DisplayVersion}}) } catch {$warnings.Add('Software versions: registry unavailable')}
try {
    $sizes=@()
    try { $sizes=@(Get-CimInstance -Namespace root\wmi -ClassName WmiMonitorBasicDisplayParams -ErrorAction Stop | Where-Object Active | Select-Object -First 17); if($sizes.Count -gt 16){$sizes=@()} } catch {}
    $r.monitors=@(Get-CimInstance -Namespace root\wmi -ClassName WmiMonitorID | Where-Object Active | Select-Object -First 16 | ForEach-Object {
        $m=$_; $name=-join @($m.UserFriendlyName | Where-Object {$_ -gt 0} | ForEach-Object {[char]$_})
        $parts=$m.InstanceName.Split('\');$code=if($parts.Length -gt 1){$parts[1]}else{''}
        if(-not $name){$name=$code}
        if($name -and $code){
            $size=@($sizes | Where-Object {$_.InstanceName -eq $m.InstanceName})
            $w=$null;$h=$null
            if($size.Count -eq 1 -and $size[0].MaxHorizontalImageSize -ge 10 -and $size[0].MaxHorizontalImageSize -le 120 -and $size[0].MaxVerticalImageSize -ge 10 -and $size[0].MaxVerticalImageSize -le 120){$w=[int]$size[0].MaxHorizontalImageSize;$h=[int]$size[0].MaxVerticalImageSize}
            @{model=$name;code=$code;widthCm=$w;heightCm=$h}
        }
    })
} catch {$warnings.Add('Monitor EDID: WMI unavailable')}
try {
    $r.wiredAdapters=@(Get-CimInstance Win32_NetworkAdapter -Filter 'PhysicalAdapter=True AND AdapterTypeID=0' | Where-Object {$_.MACAddress -match '^[0-9A-Fa-f][02468AaCcEe](:[0-9A-Fa-f]{2}){5}$' -and $_.MACAddress -ne '00:00:00:00:00:00' -and $_.Name -and $_.Name.Length -le 128} | Select-Object -First 16 | ForEach-Object {@{name=[string]$_.Name;mac=[string]$_.MACAddress}})
} catch {$warnings.Add('Ethernet adapters: CIM unavailable')}
# Local observations only; never activate AMT, probe ports, or send device instance IDs.
$h=@{meiDetected=$null;lmsState='unknown'}
try {
    $devices=@(Get-PnpDevice -PresentOnly -Class System -ErrorAction Stop)
    $h.meiDetected=[bool](@($devices | Where-Object {$_.InstanceId -match '^PCI\\VEN_8086&' -and $_.FriendlyName -match 'Management Engine Interface'}).Count -gt 0)
} catch {}
try {
    $lms=@(Get-CimInstance Win32_Service -Filter "Name='LMS'" -ErrorAction Stop)
    $h.lmsState=if($lms.Count -eq 0){'not-detected'}elseif($lms.Count -eq 1){switch($lms[0].State){'Running'{'running'} 'Stopped'{'stopped'} default{'other'}}}else{'unknown'}
} catch {}
$r.manageability=$h
$r.warnings=@($warnings.ToArray())
ConvertTo-Json -InputObject $r -Depth 6 -Compress
""";
    static async Task<string> Run(string file,IEnumerable<string> args,CancellationToken ct,int seconds){
        var si=new ProcessStartInfo(file){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=Encoding.UTF8};
        foreach(var a in args)si.ArgumentList.Add(a);
        using var p=Process.Start(si)??throw new IOException("Collector did not start");
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromSeconds(seconds));
        var stdout=p.StandardOutput.ReadToEndAsync(timeout.Token);var stderr=p.StandardError.ReadToEndAsync(timeout.Token);
        try{await p.WaitForExitAsync(timeout.Token);var s=await stdout;_ = await stderr;if(p.ExitCode!=0||s.Length>256*1024)throw new IOException("Collector failed");return s;}
        catch{try{if(!p.HasExited)p.Kill(true);}catch{} throw;}
    }
    static double? Number(string s)=>double.TryParse(s,System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out var d)&&double.IsFinite(d)?d:null;
    /// <summary>Берёт тип шины из той же строки, что и износ. Диски с одинаковой моделью нельзя сопоставлять по имени.</summary>
    internal static HardwareSample ReadInventory(string output){
        using var document=JsonDocument.Parse(output);
        var root=document.RootElement;
        var sample=root.Deserialize<HardwareSample>(new JsonSerializerOptions{PropertyNameCaseInsensitive=true})
            ??throw new InvalidDataException("Invalid hardware sample");
        var disks=root.GetProperty("disks");
        for(var i=0;i<sample.Disks.Length;i++){
            var disk=sample.Disks[i];
            if(disk.Wear==0&&disks[i].TryGetProperty("bus",out var bus)&&StorageHealth.Indirect(bus.GetString()))
                sample.Disks[i]=disk with{Wear=null};
        }
        return sample;
    }
    public async Task<HardwareSample> Collect(CancellationToken ct,bool includeProcesses){
        var now=DateTimeOffset.UtcNow; var freshDetail=false;
        if(now>=nextDetailed){
        nextDetailed=now+DetailedInterval;
        try{
        var ps=Path.Combine(Environment.SystemDirectory,"WindowsPowerShell","v1.0","powershell.exe");
        var output=await Run(ps,["-NoProfile","-NonInteractive","-EncodedCommand",Convert.ToBase64String(Encoding.Unicode.GetBytes(Script))],ct,45);
        cached=ReadInventory(output);
        detailedAt=DateTimeOffset.UtcNow;freshDetail=true;detailFailed=false;
        }catch(Exception) when(!ct.IsCancellationRequested){nextDetailed=now.AddMinutes(2);detailFailed=true;}
        }
        if(now>=nextEvents){nextEvents=now.AddMinutes(10);try{eventHealth=await WindowsEventHealthProbe.Read(ct);if(eventHealth==null)nextEvents=now.AddMinutes(2);}catch(Exception) when(!ct.IsCancellationRequested){eventHealth=null;nextEvents=now.AddMinutes(2);}}
        var sample=cached??new HardwareSample(null,null,null,null,null,null,null,null,[],[],[],["Detailed inventory unavailable"]);
        var (total,free)=FastHardware.Memory();
        var cpu=fast.Cpu();
        sample=sample with{CpuLoad=cpu??(freshDetail?sample.CpuLoad:null),RamTotal=total,RamFree=free,Volumes=FastHardware.Volumes(),DetailedAt=detailedAt,FreshDetail=freshDetail,EventHealth=eventHealth,UptimeSeconds=Math.Max(0,Environment.TickCount64/1000),Preparation=stationId==null?null:StationPreparation.Read(Operations.Root,stationId),PreparationRecheck=stationId==null?null:StationPreparation.Read(Operations.Root,stationId,true),PreparationSupported=stationId!=null,PreparationAutomatic=stationId!=null};
        if(detailFailed&&cached!=null)sample=sample with{Warnings=[..sample.Warnings.Take(31),"Detailed inventory refresh pending"]};
        var smi=new[]{Path.Combine(Environment.SystemDirectory,"nvidia-smi.exe"),Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"NVIDIA Corporation","NVSMI","nvidia-smi.exe")}.FirstOrDefault(File.Exists);
        if(smi!=null){try{
            var csv=await Run(smi,["--query-gpu=name,pci.bus_id,driver_version,temperature.gpu,utilization.gpu,memory.used,memory.total","--format=csv,noheader,nounits"],ct,10);
            var g=csv.Split('\n',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries).Select(l=>l.Split(',',StringSplitOptions.TrimEntries)).Where(x=>x.Length==7).Take(16).Select(x=>new GpuMetric(x[0],x[2],x[1],Number(x[3]),Number(x[4]),Number(x[5]),Number(x[6]))).ToArray();
            if(g.Length>0)sample=sample with{Gpus=sample.Gpus.Where(x=>!x.Name.Contains("NVIDIA",StringComparison.OrdinalIgnoreCase)).Concat(g).Take(16).ToArray()};
            else sample=sample with{Warnings=[..sample.Warnings.Take(31),"NVIDIA SMI: no readings"]};
        }catch(Exception) when(!ct.IsCancellationRequested){sample=sample with{Warnings=[..sample.Warnings.Take(31),"NVIDIA SMI: unavailable"]};}}
        else if(sample.Gpus.Any(x=>x.Name.Contains("NVIDIA",StringComparison.OrdinalIgnoreCase)))sample=sample with{Warnings=[..sample.Warnings.Take(31),"NVIDIA SMI: not installed"]};
        if(includeProcesses){var names=new List<string>();foreach(var process in Process.GetProcesses()){using(process){try{var name=process.ProcessName;if(name.Length<=128)names.Add(name);}catch{}}}sample=sample with{Processes=names.GroupBy(x=>x,StringComparer.OrdinalIgnoreCase).OrderBy(x=>x.Key,StringComparer.OrdinalIgnoreCase).Take(256).Select(x=>new ProcessMetric(x.Key,x.Count())).ToArray()};}
        return sample;
    }
}
