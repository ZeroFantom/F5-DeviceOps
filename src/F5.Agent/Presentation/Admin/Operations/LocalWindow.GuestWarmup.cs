using F5.Shared;
using Avalonia.Threading;
using System.Net.Http.Json;
namespace F5.AgentInternal;
internal sealed partial class LocalWindow {
    sealed class GuestWarmup(Settings station,bool advanced,string? guestToken){
        internal Settings Station{get;}=station;
        internal bool Advanced{get;}=advanced;
        internal string? GuestToken=guestToken;
        internal string Attempt{get;}=Guid.NewGuid().ToString("N");
        internal long Started{get;}=Environment.TickCount64;
        internal long Next;
        internal volatile bool Valid=true;
        internal volatile string? Message;
    }
    GuestWarmup? guestWarmup;
    bool WarmupCurrent(GuestWarmup value){
        if(!ReferenceEquals(guestWarmup,value)||!value.Valid)return false;
        var currentToken=guest.WarmupGuestToken;
        if(value.GuestToken!=null&&value.GuestToken!=currentToken||value.GuestToken==null&&currentToken!=null&&!value.Advanced){
            value.Valid=false;value.Message="Гостевой профиль изменился. Запуск остановлен.";return false;
        }
        // The existing expanded launch dialog may explicitly sign in once, never change the bound grant.
        if(value.Advanced&&value.GuestToken==null)value.GuestToken=currentToken;
        if(localBusy&&!lifetime.IsCancellationRequested&&Environment.TickCount64-value.Started<GuestWarmupPolicy.Budget.TotalMilliseconds&&
            RemoteReady&&cfg==value.Station&&guest.GtaAvailable&&!PinValid&&!checkingPin&&!automationOpen&&!InteractionOpen&&active==null&&serviceJob==null&&!guest.ActionRunning)return true;
        value.Valid=false;value.Message??="Запуск остановлен: гостевые разрешения или рабочий сеанс изменились.";return false;
    }
    bool WarmupDesktop()=>GuestUiAutomation.GuestDesktop()&&Automation.Program.DesktopReady();
    void WarmupUnavailable(GuestWarmup value,string message,bool disconnect){
        if(!ReferenceEquals(guestWarmup,value))return;
        value.Valid=false;value.Message=message;
        if(!disconnect)return;
        connected=false;delta=false;UpdateNetworkBadges(null);ShowAutomationProgress(null);guest.UpdateRegion(null);SetDeviceUse(false);audioStatusEnabled=false;transferPending=false;remoteJobPending=false;desktopJobPending=false;guest.RevokeGuestAccess();
        connectionRetry.Failed(Environment.TickCount64,Random.Shared.Next(0,1001));
        status.Text="● Нет связи";status.Foreground=Accent;pinConnection.Text=message;pinConnection.Foreground=Muted;
        timer.Interval=TimeSpan.FromSeconds(10);
    }
    async Task<bool> RefreshGuestWarmupPolicy(GuestWarmup value,bool first=false){
        if(!WarmupCurrent(value))return false;
        if(!WarmupDesktop()){WarmupUnavailable(value,"Рабочий стол Windows стал недоступен.",false);return false;}
        if(busy)return !first&&value.Valid;
        if(!first&&Environment.TickCount64<value.Next)return value.Valid;
        busy=true;value.Next=Environment.TickCount64+5000;
        var started=DateTimeOffset.UtcNow;
        try{
            using var response=await SendGuest(HttpMethod.Post,LocalTransport.GuestWarmupPath,new GuestWarmupRequest(value.Attempt,value.Advanced),value.GuestToken);
            if(!ReferenceEquals(guestWarmup,value))return false;
            if(!response.IsSuccessStatusCode){
                if(response.StatusCode==System.Net.HttpStatusCode.Forbidden){guest.RevokeGuestAccess();WarmupUnavailable(value,"Гостевой сеанс или поддержка безопасного запуска не подтверждены.",false);}
                else WarmupUnavailable(value,"Не удалось подтвердить гостевой сеанс для запуска. Проверьте связь и версии Agent, Service и Server.",true);
                return false;
            }
            var result=await response.Content.ReadFromJsonAsync<GuestWarmupStatus>(cancellationToken:lifetime.Token);
            if(!ReferenceEquals(guestWarmup,value))return false;
            if(result==null||result.Guest is not {AccountsEnabled:not null,Notices:{Length:0}} policy||result.Conflict==null){
                WarmupUnavailable(value,"Сервер не подтвердил гостевые разрешения.",true);return false;
            }
            // No late reply can renew an expired lease or resurrect a previous guest session.
            if(!WarmupCurrent(value))return false;
            if(!WarmupDesktop()||!GuestWarmupPolicy.Fresh(started,DateTimeOffset.UtcNow)){WarmupUnavailable(value,"Рабочий сеанс или подтверждение гостя устарели.",false);return false;}
            if(result.Conflict==true){
                if(policy.AccountsEnabled!=true)guest.RevokeGuestAccess();
                WarmupUnavailable(value,"Запуск приостановлен: на станции появилась другая операция.",false);return false;
            }
            await guest.Apply(policy,policyOnly:true,observedAt:started);
            if(!WarmupCurrent(value))return false;
            // Never refresh general automation/lighting freshness using this narrower policy-only response.
            status.Text="● В сети · игровой прогрев";status.Foreground=Green;
            return true;
        }catch(Exception e) when(e is not OutOfMemoryException){
            WriteLog("GTA 6 · warmup status · "+e.GetType().Name);
            if(!exiting)WarmupUnavailable(value,"Связь со службой или сервером потеряна при запуске игры.",true);
            return false;
        }finally{
            busy=false;
            if(!exiting&&wake){wake=false;Dispatcher.UIThread.Post(async()=>await Tick());}
        }
    }
}
