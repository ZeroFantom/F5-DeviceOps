using StationFiles = F5.Shared.DeviceOpsDefaults.Station;
using System.Net.Http.Json;
using System.Net;
using System.Net.NetworkInformation;
using F5.Shared;
using Microsoft.Extensions.Logging;

/// <summary>Независимые циклы мониторинга и доставки событий службы.</summary>
/// <remarks>Оркестратор владеет ресурсами, флагами состояния, токеном остановки и временем жизни задач.
/// Изменения сети используют тот же operation.lock, что обслуживание и обновления.</remarks>
internal static class ServiceBackgroundTasks
{
    /// <summary>Собирает оборудование независимо от цикла heartbeat, сохраняя исходные интервалы и обработку отмены.</summary>
    internal static async Task MonitorHardware(HardwareMonitor hardwareCollector,Func<bool> connected,Func<string,object,Task<HttpResponseMessage>> Post,EventJournal journal,ILogger log,CancellationToken stoppingToken){try{await Task.Delay(TimeSpan.FromSeconds(Random.Shared.Next(5,31)),stoppingToken);}catch(OperationCanceledException){return;}while(!stoppingToken.IsCancellationRequested){try{if(connected()){var sample=await hardwareCollector.Collect(stoppingToken,false);using var result=await Post("hardware",sample);if(result.StatusCode!=HttpStatusCode.TooManyRequests)result.EnsureSuccessStatusCode();}}catch(OperationCanceledException) when(stoppingToken.IsCancellationRequested){break;}catch(Exception e){journal.Add("hardware-failed");log.LogWarning("Hardware monitoring: {ExceptionType}",e.GetType().Name);}try{await Task.Delay(TimeSpan.FromSeconds(60),stoppingToken);}catch(OperationCanceledException){break;}}}

    // Bounded, read-only recheck. The existing hardware stream publishes its result.
    internal static async Task MonitorPreparation(string station,Func<bool> connected,Func<bool> idle,ILogger log,CancellationToken ct){
        try{
            await Task.Delay(TimeSpan.FromSeconds(Random.Shared.Next(30,91)),ct);
            while(!ct.IsCancellationRequested){
                if(connected()&&idle()){
                    try{await StationPreparation.CaptureRecheckIfDue(Operations.Root,station,ct);}
                    catch(Exception e) when(!ct.IsCancellationRequested){log.LogWarning("Preparation inventory: {Type}",e.GetType().Name);}
                    await Task.Delay(TimeSpan.FromSeconds(Random.Shared.Next(300,421)),ct);
                }else await Task.Delay(TimeSpan.FromSeconds(30),ct);
            }
        }catch(OperationCanceledException) when(ct.IsCancellationRequested){}
    }

    /// <summary>Собирает сетевые измерения и отправляет их при действующем соединении.</summary>
    internal static async Task MonitorNetwork(NetworkMonitor network,HttpClient publicHttp,Action<string[]> reportAddress,Func<bool> idle,Func<bool> connected,Func<string,object,Task<HttpResponseMessage>> Post,EventJournal journal,ILogger log,CancellationToken stoppingToken){
        StationNetworkControl? control=null;
        using var addressChanged=new SemaphoreSlim(0,1);
        void OnChange(object? sender,EventArgs args){
            try{addressChanged.Release();}catch(SemaphoreFullException){}catch(ObjectDisposedException){}
        }
        long nextPost=0;
        bool first=true,watching=false;
        try{
            try{NetworkChange.NetworkAddressChanged+=OnChange;watching=true;}
            catch(Exception e) when(e is NetworkInformationException or PlatformNotSupportedException){/* Periodic sampling still works. */}
            while(!stoppingToken.IsCancellationRequested){
                try{
                    control??=new();
                    await control.Recover(stoppingToken);
                    await addressChanged.WaitAsync(TimeSpan.FromSeconds(first?2:10),stoppingToken);
                    // The server admits one traffic sample every five seconds. Coalesce
                    // address notifications without dropping the latest route change.
                    var wait=nextPost-Environment.TickCount64;
                    if(wait>0)await Task.Delay((int)wait,stoppingToken);
                    addressChanged.Wait(0);
                    await control.Recover(stoppingToken);
                    if(!connected()&&!control.AwaitingConfirmation)continue;
                    var sample=await network.Collect(publicHttp,stoppingToken);
                    // Never put a slow PowerShell adapter inventory ahead of a new IP.
                    if(network.NetworkChanged||first)control.Invalidate();
                    // A pending adapter change needs the first fresh report, even while the
                    // route is changing and heartbeat reconnect is backing off.
                    if(control.AwaitingConfirmation||!network.NetworkChanged&&!first)try{sample=sample with{StationNetwork=await control.Read(stoppingToken)};}
                    catch(Exception e) when(!stoppingToken.IsCancellationRequested){log.LogWarning("Adapter inventory: {Error}",e.GetType().Name);}
                    first=false;
                    using var result=await Post("network-traffic",sample);
                    nextPost=Environment.TickCount64+5100;
                    if(result.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.TooManyRequests)continue;
                    result.EnsureSuccessStatusCode();
                    reportAddress(sample.LocalIps);
                    control.ConfirmConnection(sample.StationNetwork?.Result);
                    if(idle()&&result.StatusCode==HttpStatusCode.OK&&await result.Content.ReadFromJsonAsync<NetworkCommand>(cancellationToken:stoppingToken) is {} cmd)
                    {
                        // Heartbeats release the updater gate between polls. Own it for the
                        // complete mutation instead of sampling another task's lock state.
                        FileStream gate;
                        try{gate=new(Path.Combine(Operations.Root,StationFiles.OperationLock),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);}
                        catch(IOException){continue;} // Server redelivers until the request expires.
                        using(gate){
                            if(idle()&&connected())await control.Apply(cmd,stoppingToken);
                        }
                    }
                }catch(OperationCanceledException) when(stoppingToken.IsCancellationRequested){break;}
                catch(Exception e){
                    journal.Add("network-monitor-failed");log.LogWarning("Network monitoring: {ExceptionType}",e.GetType().Name);
                    await Task.Delay(5000,stoppingToken);
                }
            }
        }finally{if(watching)NetworkChange.NetworkAddressChanged-=OnChange;}
    }

    /// <summary>Последовательно собирает и отправляет инвентаризацию ПО, освобождая общий семафор при ошибке.</summary>
    internal static async Task<string> RefreshSoftware(SemaphoreSlim softwareGate,Func<string,object,Task<HttpResponseMessage>> Post,
        EventJournal journal,CancellationToken stoppingToken,string? scanJobId=null,CancellationToken cancel=default){
        using var waiting=CancellationTokenSource.CreateLinkedTokenSource(stoppingToken,cancel);
        try{await softwareGate.WaitAsync(waiting.Token);}
        catch(OperationCanceledException) when(cancel.IsCancellationRequested){throw new OperationCanceledException(cancel);}
        try{
            cancel.ThrowIfCancellationRequested();
            var sample=await SoftwareInventory.Collect();
            cancel.ThrowIfCancellationRequested();
            using var response=await Post("software",sample with{ScanJobId=scanJobId});
            response.EnsureSuccessStatusCode();journal.Add("software-completed");
            return "Инвентаризация ПО, лаунчеров и игр отправлена на сервер.";
        }finally{softwareGate.Release();}
    }

    /// <summary>Восстанавливает фоновую опись после пропуска или кратковременного обрыва связи.</summary>
    internal static async Task MonitorSoftware(Func<bool> connected, Func<bool> maintenanceActive,
        Func<Task<string>> refresh, EventJournal journal, ILogger log, CancellationToken stoppingToken)
    {
        var schedule = new SoftwareRefreshSchedule();
        var delay = TimeSpan.FromSeconds(Random.Shared.Next(5, 60));
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(delay, stoppingToken);
                if (!connected() || maintenanceActive())
                {
                    delay = SoftwareRefreshSchedule.Deferred;
                    continue;
                }
                await refresh();
                delay = schedule.Reset();
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception error)
            {
                if (stoppingToken.IsCancellationRequested) break;
                delay = schedule.AfterFailure(error);
                journal.Add("software-failed");
                log.LogWarning("Software inventory: {ExceptionType}. Next check in {Seconds}s.",
                    error.GetType().Name, delay.TotalSeconds);
            }
        }
    }

    /// <summary>Доставляет события Worker и Updater; не запускает обслуживающие действия.</summary>
    internal static async Task FlushComponentLogs(string id,Func<string,object,Task<HttpResponseMessage>> Post,EventJournal journal,CancellationToken stoppingToken){while(!stoppingToken.IsCancellationRequested){try{await Task.Delay(TimeSpan.FromSeconds(30+Random.Shared.Next(0,10)),stoppingToken);foreach(var source in new[]{"worker","updater"})await ComponentEventSpool.Flush(Operations.Root,source,id,batch=>Post("component-events/"+source,batch),code=>journal.Add(code));}catch(OperationCanceledException){break;}}}

    /// <summary>Обновляет разрешённый адрес управляющего SSH, сохраняя действующие ограничения.</summary>
    internal static async Task RefreshSsh(Uri u,ServiceSettings cfg,ILogger log,CancellationToken stoppingToken,Func<bool> idle){
            while(!stoppingToken.IsCancellationRequested){
                try{await Task.Delay(TimeSpan.FromMinutes(1),stoppingToken);if(!idle()||!File.Exists(Path.Combine(Operations.Root,"managed-ssh.json")))continue;var ip=await SshManagement.Discover(u,cfg.Id,cfg.Token,stoppingToken,cfg.TlsPin);if(ip!=null)await ManagedSsh.Run(Operations.Root,"refresh",ip,null,stoppingToken);}
                catch(OperationCanceledException) when(stoppingToken.IsCancellationRequested){break;}
                catch(Exception){log.LogWarning("Managed SSH address refresh was not confirmed.");}
            }
        }
}
