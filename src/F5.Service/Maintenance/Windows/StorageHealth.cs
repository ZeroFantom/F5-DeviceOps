using System.Diagnostics;
using System.Text;
using System.Text.Json;
internal static class StorageHealth {
    sealed record Disk(string Health,string Bus,ulong? Size,ulong? Temperature,ulong? Wear,ulong? PowerOnHours,ulong? ReadErrorsUncorrected,ulong? WriteErrorsUncorrected);
    sealed record Report(Disk[] Disks,int Total,int? PredictFailures,int? PredictionCount);
    static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    /// <summary>Названия и числовые значения STORAGE_BUS_TYPE от разных версий поставщика Windows.</summary>
    static string? Bus(string? bus)=>bus?.Trim().ToUpperInvariant() switch{
        "9" or "ISCSI"=>"iSCSI",
        "14" or "VIRTUAL"=>"Virtual",
        "15" or "FILE BACKED VIRTUAL" or "FILEBACKEDVIRTUAL"=>"File Backed Virtual",
        _=>bus
    };
    internal static bool Indirect(string? bus)=>Bus(bus) is "Virtual" or "File Backed Virtual" or "iSCSI";
    internal static string Summary(string json){
        var r=JsonSerializer.Deserialize<Report>(json,Json)??throw new InvalidDataException("Нет отчёта накопителей.");
        if(r.Disks==null||r.Disks.Length>8||r.Total<r.Disks.Length||r.PredictFailures<0||r.PredictionCount<0||r.PredictFailures>r.PredictionCount)throw new InvalidDataException("Некорректный отчёт накопителей.");
        var lines=new List<string>{$"Физические диски: показано {r.Disks.Length} из {r.Total}."};
        static string Metric(ulong? v,string unit="")=>v is {} n?n.ToString()+unit:"нет данных";
        for(int i=0;i<r.Disks.Length;i++){
            var d=r.Disks[i];if(d==null)throw new InvalidDataException("Пустая запись диска.");
            var health=d.Health switch{"Healthy"=>"Healthy (провайдер Windows)","Warning"=>"предупреждение","Unhealthy"=>"неисправность по провайдеру","Unknown"=>"неизвестно",_=>throw new InvalidDataException("Неизвестный статус диска.")};
            var bus=Bus(d.Bus);
            if(bus is not ("NVMe" or "SATA" or "ATA" or "SAS" or "USB" or "RAID" or "SCSI" or "Virtual" or "File Backed Virtual" or "iSCSI" or "Unknown"))bus="Other";
            // Virtual disks and iSCSI targets may return placeholder zeroes for physical media.
            var indirect=Indirect(bus);
            var temperature=indirect&&d.Temperature==0?null:d.Temperature;
            var wear=indirect&&d.Wear==0?null:d.Wear;
            lines.Add($"Диск {i+1} ({bus}, {Metric(d.Size is {} bytes?bytes/1073741824:null," GiB")}): {health}; температура {Metric(temperature," °C")}; износ {Metric(wear,"%")}; наработка {Metric(d.PowerOnHours," ч")}; неисправимые ошибки чтения/записи {Metric(d.ReadErrorsUncorrected)}/{Metric(d.WriteErrorsUncorrected)}.");
        }
        lines.Add(r.PredictionCount is >0&&r.PredictFailures!=null?$"Legacy SMART: прогноз отказа у {r.PredictFailures} из {r.PredictionCount} доступных записей; сопоставление с дисками не подтверждено.":"Legacy SMART: данные недоступны.");
        lines.Add("Источник счётчиков — Windows (Get-StorageReliabilityCounter). Для виртуальных дисков и iSCSI нулевой износ не подтверждён и показан как «нет данных». Для физических дисков нулевое значение не гарантирует исправность, неизвестные поля не заменяются нулём. Самотесты и запись на диски не выполнялись.");
        return string.Join("\n",lines);
    }
    internal static async Task<string> Run(Action<string> progress){
        progress("Чтение счётчиков надёжности накопителей");
        var p=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"WindowsPowerShell","v1.0","powershell.exe")){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
        foreach(var a in new[]{"-NoLogo","-NoProfile","-NonInteractive","-EncodedCommand",Convert.ToBase64String(Encoding.Unicode.GetBytes(Probe))})p.ArgumentList.Add(a);
        using var proc=Process.Start(p)??throw new IOException("PowerShell недоступен.");
        using var ct=new CancellationTokenSource(TimeSpan.FromSeconds(90));
        try{
            var output=proc.StandardOutput.ReadToEndAsync(ct.Token);var errors=proc.StandardError.ReadToEndAsync(ct.Token);
            await proc.WaitForExitAsync(ct.Token);var raw=await output;_ = await errors;
            if(proc.ExitCode!=0||raw.Length>16384)throw new IOException("Отчёт накопителей не подтверждён.");
            return Summary(raw);
        }catch{try{if(!proc.HasExited)proc.Kill(true);}catch{}throw;}
    }
    internal static void SelfTest(){
        var r=new Report([new("Healthy","NVMe",1073741824,42,12,1000,0,null)],1,null,null);
        var s=Summary(JsonSerializer.Serialize(r,Json));
        foreach(var bus in new[]{"Virtual","File Backed Virtual","iSCSI","NVMe"}){
            var zero=Summary(JsonSerializer.Serialize(r with{Disks=[r.Disks[0] with{Bus=bus,Temperature=0,Wear=0}]},Json));
            if(!zero.Contains("("+bus+", ")||!zero.Contains(bus=="NVMe"?"температура 0 °C; износ 0%":"температура нет данных; износ нет данных"))
                throw new Exception("Virtual storage placeholder counters");
        }
        var inventory=HardwareMonitor.ReadInventory("""
            {"disks":[{"name":"same","bus":"Virtual","wear":0},{"name":"same","bus":"NVMe","wear":0},
                      {"name":"same","bus":"iSCSI","wear":0},{"name":"same","bus":"FileBackedVirtual","wear":0},
                      {"name":"same","bus":"9","wear":0},{"name":"same","bus":"NVMe","wear":null},
                      {"name":"same","bus":"iSCSI","wear":3}]}
            """);
        if(!inventory.Disks.Select(x=>x.Wear).SequenceEqual(new double?[]{null,0,null,null,null,null,3}))
            throw new Exception("Per-row inventory wear evidence");
        if(!s.Contains("42 °C")||!s.Contains("12%")||!s.Contains("0/нет данных")||!s.Contains("Legacy SMART: данные недоступны"))throw new Exception("Storage report validation failed");
        bool reject=false;try{Summary(JsonSerializer.Serialize(r with{Total=0},Json));}catch(InvalidDataException){reject=true;}if(!reject)throw new Exception("Invalid disk report accepted");
        Console.WriteLine("PASS: storage counters, unknown fields and bounded disk report");
    }
    const string Probe="""
$ErrorActionPreference='Stop'
$WarningPreference='SilentlyContinue'
$ProgressPreference='SilentlyContinue'
function Counter($c,$name){
    if($null -eq $c){return $null}
    $v=$c.$name
    if($null -eq $v){return $null}
    try{return [uint64]$v}catch{return $null}
}
$d=@(Get-PhysicalDisk)
$rows=@(foreach($p in ($d|Select-Object -First 8)){
    $c=$null
    try{$c=Get-StorageReliabilityCounter -PhysicalDisk $p}catch{}
    $health=[string]$p.HealthStatus
    if($health -notin @('Healthy','Warning','Unhealthy')){$health='Unknown'}
    @{health=$health;bus=[string]$p.BusType;size=(Counter $p 'Size');temperature=(Counter $c 'Temperature');wear=(Counter $c 'Wear');powerOnHours=(Counter $c 'PowerOnHours');readErrorsUncorrected=(Counter $c 'ReadErrorsUncorrected');writeErrorsUncorrected=(Counter $c 'WriteErrorsUncorrected')}
})
$count=$null;$fail=$null
try{
    $pred=@(Get-CimInstance -Namespace root\wmi -ClassName MSStorageDriver_FailurePredictStatus -OperationTimeoutSec 10)
    if($pred.Count -gt 0){$count=$pred.Count;$fail=@($pred|Where-Object {$_.PredictFailure -eq $true}).Count}
}catch{}
[Console]::WriteLine((@{disks=$rows;total=$d.Count;predictFailures=$fail;predictionCount=$count}|ConvertTo-Json -Depth 4 -Compress))
""";
}
