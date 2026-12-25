using F5.Shared;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

internal sealed class StationNetworkControl {
    static readonly string RecoveryFile=Path.Combine(Operations.Root,"adapter-recovery.json");
    static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    NetworkOutcome? result;
    NetworkAction? expected;
    // The marker stores the rollback operation, never a remote instruction to replay.
    NetworkCommand? recovery;
    bool markerInvalid;
    long restoreAt;
    StationNetwork? snapshot;
    long refreshAt;
    public StationNetworkControl(){
        if(!File.Exists(RecoveryFile))return;
        try{
            var marker=JsonSerializer.Deserialize<NetworkCommand>(File.ReadAllText(RecoveryFile),Json);
            if(marker?.Request is not {Action:"enable" or "link"} r||!r.Valid())throw new InvalidDataException();
            recovery=marker;
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException){
            markerInvalid=true;
            result=new(Guid.NewGuid(),false,"Проверьте adapter-recovery.json на ПК. Управление сетью приостановлено.");
        }
    }

    // Only the adapter GUID and a bounded integer cross into the fixed Windows cmdlets.
    const string Script="""
        $ErrorActionPreference='Stop'
        $ProgressPreference='SilentlyContinue'
        [Console]::OutputEncoding=[Text.UTF8Encoding]::new($false)
        $name='F5-DeviceOps-Upload'
        function Read-F5Limit($store='localhost') {
            $rules=@(Get-NetQosPolicy -PolicyStore $store | Where-Object Name -eq $name)
            if ($rules.Count -eq 0) { return [long]0 }
            if ($rules.Count -ne 1) { throw 'Ambiguous QoS policy' }
            return [long]$rules[0].ThrottleRateAction
        }
        function Wait-F5Verified([scriptblock]$check) {
            # Driver restart and effective policy propagation are asynchronous.
            for ($attempt=0; $attempt -lt 6; $attempt++) {
                try { if (& $check) { return } } catch { }
                if ($attempt -lt 5) { Start-Sleep -Seconds 2 }
            }
            throw 'Windows verification failed'
        }
        # NDIS *SpeedDuplex. Only auto and the explicitly advertised full duplex modes.
        $speeds=@{'0'=0;'2'=10;'4'=100;'6'=1000}
        function Read-F5Link($nic) {
            $kind=$nic.InterfaceType
            if ($null -eq $kind) { $kind=$nic.ifType }
            if (!$nic.HardwareInterface -or $kind -ne 6) { return }
            $prop=Get-NetAdapterAdvancedProperty -Name ([WildcardPattern]::Escape($nic.Name)) -RegistryKeyword '*SpeedDuplex' -AllProperties | Where-Object RegistryKeyword -eq '*SpeedDuplex'
            if (@($prop).Count -ne 1 -or $null -eq $prop.RegistryValue) { return }
            $current=$speeds[[string]@($prop.RegistryValue)[0]]
            $options=@($prop.ValidRegistryValues | ForEach-Object { if ($speeds.ContainsKey([string]$_)) { $speeds[[string]$_] } } | Sort-Object -Unique)
            if ($options.Count -gt 1 -and $options -contains 0 -and $null -ne $current -and $options -contains $current) {
                [pscustomobject]@{current=$current;options=$options}
            }
        }
        function Get-F5Adapters {
            $candidate=[guid]::Empty
            Get-NetAdapter | Where-Object { [guid]::TryParse([string]$_.InterfaceGuid,[ref]$candidate) -and $candidate -ne [guid]::Empty }
        }
        if ($env:F5_ACTION -eq 'read') {
            $list=@(Get-F5Adapters | Select-Object -First 128 | ForEach-Object {
                $nic=$_
                try { $link=Read-F5Link $nic } catch { $link=$null }
                [pscustomobject]@{linkMbps=$link.current;linkOptions=$link.options;id=([guid]$_.InterfaceGuid).ToString(); name=$_.Name; description=[string]$_.InterfaceDescription; enabled=($_.Status -ne 'Disabled'); connected=($_.Status -eq 'Up')}
            })
            try { $limit=[int]((Read-F5Limit) / 1000000) } catch { $limit=$null }
            [pscustomobject]@{adapters=$list;uploadLimitMbps=$limit} | ConvertTo-Json -Compress -Depth 4
        } elseif ($env:F5_ACTION -eq 'limit') {
            $before=Read-F5Limit
            $rate=[long]$env:F5_MBPS
            if ($rate -eq 0) {
                if ($before -gt 0) { Remove-NetQosPolicy -Name $name -PolicyStore localhost -Confirm:$false }
            } elseif ($before -gt 0) {
                Set-NetQosPolicy -Name $name -PolicyStore localhost -ThrottleRateActionBitsPerSecond ($rate*1000000) -Confirm:$false | Out-Null
            } else {
                New-NetQosPolicy -Name $name -PolicyStore localhost -Default -ThrottleRateActionBitsPerSecond ($rate*1000000) | Out-Null
            }
            Wait-F5Verified { (Read-F5Limit) -eq ($rate*1000000) -and (Read-F5Limit 'ActiveStore') -eq ($rate*1000000) }
        } else {
            $id=[guid]$env:F5_ADAPTER
            function Find-F5Adapter {
                $items=@(Get-F5Adapters | Where-Object { [guid]$_.InterfaceGuid -eq $id })
                if ($items.Count -ne 1) { throw 'Adapter unavailable' }
                return $items[0]
            }
            $adapter=Find-F5Adapter
            switch ($env:F5_ACTION) {
                'link' {
                    $link=Read-F5Link $adapter
                    $rate=[int]$env:F5_MBPS
                    if (!$link -or $link.options -notcontains $rate -or $adapter.Status -eq 'Disabled') { throw 'Unsupported link mode' }
                    if ($env:F5_PREVIOUS -and $link.current -ne [int]$env:F5_PREVIOUS) { exit 19 }
                    if ($link.current -ne $rate) {
                        $code=$speeds.Keys | Where-Object { $speeds[$_] -eq $rate }
                        Set-NetAdapterAdvancedProperty -Name ([WildcardPattern]::Escape($adapter.Name)) -RegistryKeyword '*SpeedDuplex' -RegistryValue ([string]$code) -Confirm:$false
                    }
                }
                'enable' { if ($adapter.Status -eq 'Disabled') { $adapter | Enable-NetAdapter -Confirm:$false } }
                'disable' { $adapter | Disable-NetAdapter -Confirm:$false }
                'restart' { if ($adapter.Status -eq 'Disabled') { throw 'Disabled' }; $adapter | Restart-NetAdapter -Confirm:$false }
                default { throw 'Unknown action' }
            }
            Wait-F5Verified {
                $current=Find-F5Adapter
                if (($current.Status -eq 'Disabled') -ne ($env:F5_ACTION -eq 'disable')) { return $false }
                if ($env:F5_ACTION -eq 'link') {
                    $observed=Read-F5Link $current
                    return ($null -ne $observed -and $observed.current -eq $rate)
                }
                return $true
            }
        }
        """;
    sealed class StaleLinkException:IOException { }
    static async Task<string> Invoke(NetworkAction? action,CancellationToken ct,int? previous=null){
        var info=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"WindowsPowerShell","v1.0","powershell.exe")){
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=Encoding.UTF8
        };
        foreach(var arg in new[]{"-NoProfile","-NonInteractive","-Command",Script})info.ArgumentList.Add(arg);
        info.Environment["F5_ACTION"]=action?.Action??"read";
        info.Environment["F5_ADAPTER"]=action?.AdapterId?.ToString();
        info.Environment["F5_PREVIOUS"]=previous?.ToString(System.Globalization.CultureInfo.InvariantCulture);
        info.Environment["F5_MBPS"]=action?.Mbps.ToString(System.Globalization.CultureInfo.InvariantCulture);
        using var process=Process.Start(info)??throw new IOException();
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(action?.Action is "link" or "restart" or "limit" ? 45 : 25));
        try{
            var output=process.StandardOutput.ReadToEndAsync(timeout.Token);
            var error=process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            await error;
            if(process.ExitCode==19&&previous!=null)throw new StaleLinkException();
            if(process.ExitCode!=0)throw new IOException("Windows network command failed");
            return await output;
        }catch{try{process.Kill(true);}catch{}throw;}
    }
    internal bool AwaitingConfirmation => recovery!=null&&result?.Success==true;
    public void Invalidate(){refreshAt=0;snapshot=null;}
    public async Task<StationNetwork?> Read(CancellationToken ct){
        if(Environment.TickCount64>=refreshAt){
            // Retry failed reads on the next sample instead of suppressing state for a minute.
            snapshot=null;
            var data=JsonSerializer.Deserialize<StationNetwork>(await Invoke(null,ct),Json);
            if(data?.Valid()==true){snapshot=data;refreshAt=Environment.TickCount64+60000;}
        }
        if(snapshot!=null&&result is {Success:true} acknowledged&&expected!=null&&!snapshot.Confirms(expected)){
            result=acknowledged with{Success=false,Message="Windows не подтвердила новое состояние."};
            if(recovery!=null)restoreAt=0;
        }
        return snapshot is null?null:snapshot with{Result=result};
    }
    void ClearRecovery(){
        File.Delete(RecoveryFile);
        recovery=null;
    }
    public void ConfirmConnection(NetworkOutcome? sent){
        if(recovery!=null&&sent?.Id==recovery.Id&&sent.Success)ClearRecovery();
        if(sent!=null&&sent.Id==result?.Id)expected=null;
    }
    public async Task Recover(CancellationToken ct){
        if(recovery==null||Environment.TickCount64<restoreAt)return;
        var marker=recovery;
        try{
            await Invoke(marker.Request,ct);
            ClearRecovery();
            result=new(marker.Id,false,"Предыдущее состояние адаптера восстановлено. Изменение не подтверждено.");
        }catch(Exception) when(!ct.IsCancellationRequested){
            restoreAt=Environment.TickCount64+60000;
            result=new(marker.Id,false,"Не удалось восстановить адаптер. Повтор через минуту. Проверьте подключение на месте.");
        }
        refreshAt=0;
    }
    public async Task Apply(NetworkCommand cmd,CancellationToken ct){
        if(markerInvalid||cmd.Id==Guid.Empty||cmd.Id==result?.Id||recovery!=null||cmd.Request?.Valid()!=true||
           cmd.Expires<=DateTimeOffset.UtcNow||cmd.Expires>DateTimeOffset.UtcNow.AddMinutes(2))return;
        var action=cmd.Request;
        expected=null;
        try{
            if(snapshot?.Supports(action)!=true||File.Exists(Path.Combine(Operations.Root,"migration.json")))throw new IOException();
            int? previous=null;
            if(action.Action is "disable" or "restart" or "link"){
                var adapter=snapshot?.Adapters.FirstOrDefault(a=>a.Id==action.AdapterId&&a.Enabled)??throw new IOException();
                if(action.Action=="link"){
                    if(adapter.LinkOptions?.Contains(action.Mbps)!=true||adapter.LinkMbps==null)throw new IOException();
                    previous=adapter.LinkMbps;
                }
                var rollback=cmd with{Request=new(previous==null?"enable":"link",adapter.Id,previous??0,true)};
                InstallerProtocol.Write(RecoveryFile,rollback);
                recovery=rollback;
                restoreAt=Environment.TickCount64+45000;
            }
            await Invoke(action,ct,previous);
            // Start the confirmation window after Windows finishes, not before a driver restart.
            if(recovery!=null)restoreAt=Environment.TickCount64+90000;
            expected=action;
            result=new(cmd.Id,true,action.Action=="limit"?"Windows подтвердила активную политику QoS (исходящие потоки).":"Windows подтвердила настройку адаптера.");
        }catch(StaleLinkException){
            result=new(cmd.Id,false,"Режим адаптера уже изменился. Проверьте новое состояние перед повтором.");
            ClearRecovery();
        }catch(Exception) when(!ct.IsCancellationRequested){
            result=new(cmd.Id,false,"Команда не подтверждена. Проверьте занятость службы, адаптер и поддержку Windows QoS.");
            restoreAt=0;
        }finally{Invalidate();}
    }
}
