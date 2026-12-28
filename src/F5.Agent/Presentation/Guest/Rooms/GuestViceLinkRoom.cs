using F5.Shared;
using System.Net.Http.Json;

namespace F5.AgentInternal;

// Owned by the guest session, not by the visible LAN page. All state and
// credential checks run on the UI thread, including after the page is hidden.
internal sealed class GuestViceLinkRoom(
    Func<HttpMethod,string,object?,Task<HttpResponseMessage>> send, Func<bool> current, Func<Task<GuestLanPreparationResult>>? prepare=null) : IDisposable {
    ViceLinkHost? host;
    CancellationTokenSource? lifetime;
    DateTimeOffset expires,checkedAt;
    string? name,instance;
    bool openRequested;
    bool disposed;
    internal string? Password {get;private set;}
    internal bool RecentlyListed=>ReadyToPlay&&DateTimeOffset.UtcNow<expires&&DateTimeOffset.UtcNow-checkedAt<TimeSpan.FromSeconds(15);
    internal bool Active=>host!=null;
    internal bool ReadyToPlay=>Password!=null&&host?.Running==true;

    internal async Task Publish(GuestLanOpen request,Func<bool> allowed){
        if(disposed||!current()||!allowed()||request.Game!="gta6"||request.Port!=GuestLanGames.ViceLinkPort||
           request.PlanId!=null||request.VerifyServer||!GuestGamePresets.Valid(request.Game,request.Preset)||
           !request.Confirmed||!GuestLanGames.ValidGtaPassword(request.Password)||!GuestLanGames.ValidDuration(request.DurationMinutes))
            throw new InvalidDataException("Проверьте параметры комнаты Vice Link.");
        if(Active)throw new InvalidDataException("Сначала закройте текущую комнату Vice Link.");
        var server=host=new ViceLinkHost();
        var ct=(lifetime=new CancellationTokenSource()).Token;
        bool published=false;
        bool Live()=>!ct.IsCancellationRequested&&current()&&
            (published?DateTimeOffset.UtcNow<expires&&DateTimeOffset.UtcNow-checkedAt<TimeSpan.FromSeconds(30):allowed());
        try{
            var preparation=prepare==null?new GuestLanPreparationResult(GuestLanPreparationState.Unknown):await prepare();
            if(!Live())throw new InvalidDataException(new GuestLanPreparationResult(GuestLanPreparationState.SessionChanged).PlayerMessage);
            if(!preparation.Ready)throw new InvalidDataException(preparation.PlayerMessage);
            if(!await server.Start(request.Password!,Live,ct)||!Live()||!server.Running)
                throw new InvalidDataException("Не удалось запустить Vice Link. Проверьте установку мода и доступность UDP 27460.");
            using var response=await send(HttpMethod.Post,"game-rooms/open",request);
            if(!response.IsSuccessStatusCode||ct.IsCancellationRequested||!current()||!server.Running)
                throw new InvalidDataException("Публикация не подтверждена. Сервер Vice Link остановлен.");
            Password=request.Password;
            name=request.Name;openRequested=request.OpenToClub;
            checkedAt=DateTimeOffset.UtcNow;
            expires=checkedAt.AddMinutes(request.DurationMinutes);
            published=true;
            _=Monitor(server,ct);
        }finally{
            if(!published&&host==server)Stop();
        }
    }

    internal void Update(GuestLanRoomView? own){
        if(Password==null)return;
        if(!current()||own==null||own.Game!="gta6"||!own.Locked||own.Name!=name||own.Expires<=DateTimeOffset.UtcNow||
           instance!=null&&own.RoomInstance!=instance||openRequested!=GuestLanGames.OpenGtaRoom(own)){
            Stop();
            return;
        }
        instance??=own.RoomInstance;
        checkedAt=DateTimeOffset.UtcNow;
        expires=own.Expires;
    }

    // A close by the administrator, logout, elapsed lease, or lost heartbeat
    // also ends the private process while the guest is in the game.
    async Task Monitor(ViceLinkHost server,CancellationToken ct){
        try{
            while(!ct.IsCancellationRequested){
                await Task.Delay(TimeSpan.FromSeconds(5),ct);
                if(ct.IsCancellationRequested||!current()||DateTimeOffset.UtcNow>=expires)break;
                if(server.Running&&DateTimeOffset.UtcNow-checkedAt<TimeSpan.FromSeconds(5))continue;
                try{
                    using var response=await send(HttpMethod.Get,"game-rooms/lobby",null);
                    if(!response.IsSuccessStatusCode)break;
                    var lobby=await response.Content.ReadFromJsonAsync<GuestLanLobby>(ct);
                    if(ct.IsCancellationRequested||!current()||lobby==null)break;
                    Update(lobby.Rooms.FirstOrDefault(r=>r.HostId==lobby.SelfId));
                    if(!ct.IsCancellationRequested&&!server.Running){
                        using var close=await send(HttpMethod.Post,"game-rooms/close",new GuestLanDecision(false,true));
                        break;
                    }
                }catch(Exception e) when(e is IOException or HttpRequestException or TaskCanceledException){
                    if(DateTimeOffset.UtcNow-checkedAt>=TimeSpan.FromSeconds(30))break;
                }
            }
        }catch(Exception e) when(e is OperationCanceledException or System.Text.Json.JsonException or InvalidOperationException){
            // Canceled session or invalid lobby. Neither may keep the host alive.
        }finally{if(host==server)Stop();}
    }

    internal void Stop(){
        var server=host;
        host=null;
        Password=name=instance=null;openRequested=false;
        var source=lifetime;
        lifetime=null;
        source?.Cancel();
        source?.Dispose();
        server?.Dispose();
    }

    public void Dispose(){
        disposed=true;
        Stop();
    }
}
