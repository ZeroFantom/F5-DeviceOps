using System.Net.Http.Json;
using System.Net;
using F5.Shared;
using Microsoft.Extensions.Logging;

/// <summary>Независимые циклы мониторинга и доставки событий службы.</summary>
/// <remarks>Оркестратор владеет ресурсами, флагами состояния, токеном остановки и временем жизни задач.
/// Изменения сети используют тот же operation.lock, что обслуживание и обновления.</remarks>
internal static class ServiceBackgroundTasks
{
    /// <summary>Собирает оборудование независимо от цикла heartbeat, сохраняя исходные интервалы и обработку отмены.</summary>
    internal static async Task MonitorHardware(HardwareMonitor hardwareCollector,Func<bool> connected,Func<string,object,Task<HttpResponseMessage>> Post,EventJournal journal,ILogger log,CancellationToken stoppingToken){try{await Task.Delay(TimeSpan.FromSeconds(Random.Shared.Next(5,31)),stoppingToken);}catch(OperationCanceledException){return;}while(!stoppingToken.IsCancellationRequested){try{if(connected()){var sample=await hardwareCollector.Collect(stoppingToken,false);using var result=await Post("hardware",sample);if(result.StatusCode!=HttpStatusCode.TooManyRequests)result.EnsureSuccessStatusCode();}}catch(OperationCanceledException) when(stoppingToken.IsCancellationRequested){break;}catch(Exception e){journal.Add("hardware-failed");log.LogWarning("Hardware monitoring: {ExceptionType}",e.GetType().Name);}try{await Task.Delay(TimeSpan.FromSeconds(60),stoppingToken);}catch(OperationCanceledException){break;}}}

    /// <summary>Собирает сетевые измерения и отправляет их при действующем соединении.</summary>
    internal static async Task MonitorNetwork(NetworkMonitor network,HttpClient publicHttp,Func<bool> idle,Func<bool> connected,Func<string,object,Task<HttpResponseMessage>> Post,EventJournal journal,ILogger log,CancellationToken stoppingToken){
        StationNetworkControl? control=null;
        while(!stoppingToken.IsCancellationRequested){
            try{
                control??=new();
                await control.Recover(stoppingToken);
                await Task.Delay(TimeSpan.FromSeconds(10),stoppingToken);
                await control.Recover(stoppingToken);
                if(!connected())continue;
                var sample=await network.Collect(publicHttp,stoppingToken);
                try{sample=sample with{StationNetwork=await control.Read(stoppingToken)};}
                catch(Exception e) when(!stoppingToken.IsCancellationRequested){log.LogWarning("Adapter inventory: {Error}",e.GetType().Name);}
                using var result=await Post("network-traffic",sample);
                if(result.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.TooManyRequests)continue;
                result.EnsureSuccessStatusCode();
                control.ConfirmConnection(sample.StationNetwork?.Result);
                if(idle()&&result.StatusCode==HttpStatusCode.OK&&await result.Content.ReadFromJsonAsync<NetworkCommand>(cancellationToken:stoppingToken) is {} cmd)
                {
                    // Heartbeats release the updater gate between polls. Own it for the
                    // complete mutation instead of sampling another task's lock state.
                    FileStream gate;
                    try{gate=new(Path.Combine(Operations.Root,"operation.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);}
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

    internal static async Task MonitorSoftware(Func<bool> connected,Func<bool> maintenanceActive,Func<Task<string>> RefreshSoftware,EventJournal journal,ILogger log,CancellationToken stoppingToken){try{await Task.Delay(TimeSpan.FromSeconds(Random.Shared.Next(5,60)),stoppingToken);}catch(OperationCanceledException){return;}while(!stoppingToken.IsCancellationRequested){try{if(connected()&&!maintenanceActive())await RefreshSoftware();}catch(Exception e) when(!stoppingToken.IsCancellationRequested){journal.Add("software-failed");log.LogWarning("Software inventory: {ExceptionType}",e.GetType().Name);}catch(OperationCanceledException){return;}try{await Task.Delay(TimeSpan.FromMinutes(connected()?30:1),stoppingToken);}catch(OperationCanceledException){return;}}}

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
