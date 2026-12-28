using Avalonia.Threading;
using F5.Shared;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;

namespace F5.AgentInternal;

internal sealed record GtaLanPolicy(bool? ViceLink,string? ViceLinkLanguage=null);

internal sealed record GtaLaunchHooks(Func<Task<string?>> Begin,Func<Task<GtaLanPolicy?>> Lan,
    Func<ProcessStartInfo,Task<GtaPlaySession?>> Prepare,bool? Multiplayer=null);

internal sealed partial class LocalWindow {
    int gtaSession;
    async Task<GtaLanPolicy?> ReadGtaLanPolicy(Settings station,CancellationToken stop){
        if(!GameChannel(station))return null;
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(TimeSpan.FromSeconds(10));
        var origin=new Uri(station!.Server);
        using var pin=ModelCacheReceiver.PinnedClient(origin,station.TlsPin);
        using var request=new HttpRequestMessage(HttpMethod.Get,new Uri(origin,"/api/v1/agent/"+station.Id+"/gta6-settings"));
        request.Headers.Authorization=new("Bearer",station.Token);
        using var response=await (pin??ModelCacheReceiver.Http).SendAsync(request,HttpCompletionOption.ResponseHeadersRead,limit.Token);
        if(response.StatusCode==HttpStatusCode.NotFound)return null;
        response.EnsureSuccessStatusCode();
        await response.Content.LoadIntoBufferAsync(4096,limit.Token);
        var settings=await response.Content.ReadFromJsonAsync<GtaLanPolicy>(limit.Token);
        return await Dispatcher.UIThread.InvokeAsync(()=>cfg==station&&RemoteReady)?settings:null;
    }
    async Task<GtaLanPolicy?> CurrentGtaLanPolicy(CancellationToken stop){
        var station=await Dispatcher.UIThread.InvokeAsync(()=>cfg);
        return station==null?null:await ReadGtaLanPolicy(station,stop);
    }

    // Each run captures its own grant before the warm-up. Never read a different
    // profile after a long shader compilation or a station hand-off.
    GtaLaunchHooks GameHooks(string kind,Func<bool> job,CancellationToken stop,bool? multiplayer=null,string? expectedGuestToken=null){
        GuestAccountGrant? owner=null;
        async Task<string?> Begin(){
            if(kind==DesktopApps.Gta6Plus){
                if(!await Dispatcher.UIThread.InvokeAsync(()=>GameChannel(cfg)))return "game-setup";
                owner=multiplayer.HasValue
                    ?await Dispatcher.UIThread.InvokeAsync(()=>guest.CurrentGtaPlayer(expectedGuestToken))
                    :await Dispatcher.UIThread.InvokeAsync(()=>guest.GtaPlayer(job));
                if(owner==null)return "game-account";
            }
            return null;
        }
        return new(Begin,()=>CurrentGtaLanPolicy(stop),start=>PrepareGta(start,job,owner,stop),multiplayer);
    }

    async Task<GuestLanPreparationResult> PrepareGuestLan(){
        GuestLanPreparationResult Result(GuestLanPreparationState state){
            // Fixed enum only: no path, account, credential, URL or provider text in the log.
            if(state!=GuestLanPreparationState.Ready)WriteLog("GTA 6 · LAN · "+state);
            return new(state);
        }
        if(!RemoteReady||cfg is not {} station)return Result(GuestLanPreparationState.Offline);
        if(!guest.LanAvailable||guest.WarmupGuestToken is not {} token)return Result(GuestLanPreparationState.SessionChanged);
        if(!GameChannel(station))return Result(GuestLanPreparationState.SecureChannelRequired);
        bool Current()=>RemoteReady&&guest.LanAvailable&&cfg==station&&guest.WarmupGuestToken==token;
        GuestLanPreparationResult Changed()=>Result(RemoteReady?GuestLanPreparationState.SessionChanged:GuestLanPreparationState.Offline);
        try{
            var enabled=(await ReadGtaLanPolicy(station,lifetime.Token))?.ViceLink;
            if(!Current())return Changed();
            if(enabled!=true)return Result(enabled==false?GuestLanPreparationState.Disabled:GuestLanPreparationState.PolicyUnknown);
        }catch(Exception e) when(e is not OutOfMemoryException){return Current()?Result(GuestLanPreparationResult.PolicyError(e)):Changed();}
        if(!Current())return Changed();
        try{
            return await Task.Run(async()=>{
                if(LocalGameFiles.Find() is not [{Game:not null} app])return Result(GuestLanPreparationState.GameNotUnique);
                bool Allowed()=>Dispatcher.UIThread.InvokeAsync(Current).GetTask().WaitAsync(TimeSpan.FromSeconds(4)).GetAwaiter().GetResult();
                if(!Allowed())return Result(GuestLanPreparationState.SessionChanged);
                try{
                    await ViceLinkPackage.Ensure(app,Allowed,lifetime.Token);
                    return Allowed()?Result(GuestLanPreparationState.Ready):Result(GuestLanPreparationState.SessionChanged);
                }catch(Exception e) when(e is not OutOfMemoryException){
                    return Result(Allowed()?GuestLanPreparationState.PackageUnavailable:GuestLanPreparationState.SessionChanged);
                }
            });
        }catch(Exception e) when(e is not OutOfMemoryException){return Result(GuestLanPreparationState.Unknown);}
    }

    /// <summary>Объясняет занятость станции, не снимая проверок сеанса, сохранений и обслуживания.</summary>
    string? GuestLaunchBlock(bool personalSave, bool multiplayer)
    {
        if (!RemoteReady) return "Нет связи с F5 или рабочий стол недоступен. Проверьте подключение станции.";
        if (!guest.GtaAvailable || personalSave != guest.HasGuestSession || multiplayer && !personalSave)
            return "Гостевой сеанс изменился. Откройте профиль и повторите запуск.";
        if (GuestGtaLaunch.SessionHint((GtaSessionPhase)Volatile.Read(ref gtaSession)) is {} sessionHint)
            return sessionHint;
        if (guestWarmup != null) return "GTA 6 уже готовится к запуску. Дождитесь завершения подготовки.";
        if (InteractionOpen || automationOpen) return "Открыто окно операции F5. Завершите её, затем повторите запуск.";
        if (remoteJobPending || desktopJobPending || serviceJob != null || !CanOpenClient() ||
            appTask is { IsCompleted: false } || !guest.GuestEntryAvailable)
            return "Станция занята. Завершите текущее действие F5 или дождитесь окончания обслуживания.";
        return busy ? "Агент обновляет состояние. Через несколько секунд нажмите «Играть» снова." : null;
    }

    async Task<(bool Started, string Message)> PlayGuestGta(bool personalSave, bool multiplayer)
    {
        if (cfg is not {} station) return (false, "Станция не подключена к клубу. Обратитесь к администратору.");
        if (GuestLaunchBlock(personalSave, multiplayer) is {} block) return (false, block);
        var stop=lifetime.Token;
        var kind=personalSave?DesktopApps.Gta6Plus:DesktopApps.Gta6;
        var warmup=new GuestWarmup(station,personalSave,guest.WarmupGuestToken);guestWarmup=warmup;localBusy=true;
        bool Current()=>WarmupCurrent(warmup);
        bool Guard(){
            try{return Dispatcher.UIThread.InvokeAsync(()=>{
                if(!Current())return false;
                if(WarmupDesktop())return true;
                WarmupUnavailable(warmup,"Рабочий стол Windows стал недоступен.",false);return false;
            }).GetTask().WaitAsync(TimeSpan.FromSeconds(5),stop).GetAwaiter().GetResult();}
            catch{warmup.Valid=false;warmup.Message??="Проверка рабочего сеанса не завершилась. Запуск остановлен.";return false;}
        }
        var hooks=GameHooks(kind,Current,stop,multiplayer,warmup.GuestToken);
        void Report(GameProgress value)=>Dispatcher.UIThread.Post(()=>{if(localBusy&&!exiting)ShowGameProgress(value);});
        try{
            // Fail before launching anything if the old Service/Server cannot refresh guest policy safely.
            if(!await RefreshGuestWarmupPolicy(warmup,first:true)||!Current())
                return (false, warmup.Message ?? "Гостевой сеанс недоступен. Проверьте подключение станции.");
            var result=await Task.Run(()=>LocalGameLaunch.Open(kind,Guard,stop,Report,hooks),stop);
            var outcome=GuestGtaLaunch.Describe(result);
            if(!outcome.Started && warmup.Message is {} message) return (false, message);
            return outcome;
        }catch(Exception e) when(e is not OutOfMemoryException){
            WriteLog("GTA 6 · guest · "+e.GetType().Name);
            return (false, "Не удалось запустить GTA 6. Попросите администратора проверить станцию.");
        }finally{guestWarmup=null;localBusy=false;ShowGameProgress(null);RefreshActivity();if(!exiting)_=Tick();}
    }

    // Called after shader preparation, from the application worker. Credentials
    // are read on the UI thread, never forwarded to VODKA or included in a job.
    async Task<GtaPlaySession?> PrepareGta(ProcessStartInfo start,Func<bool> job,GuestAccountGrant? owner,CancellationToken stop){
        var station=await Dispatcher.UIThread.InvokeAsync(()=>cfg);
        if(station==null||owner!=null&&!GameChannel(station))return null;
        if(Interlocked.CompareExchange(ref gtaSession,(int)GtaSessionPhase.Preparing,0)!=0)throw new IOException();
        GtaSaveSlots? slots=null;
        void ReportStage(GtaSessionPhase phase)=>Volatile.Write(ref gtaSession,(int)phase);
        void Release()=>Interlocked.Exchange(ref gtaSession,0);
        bool Available()=>!stop.IsCancellationRequested&&RemoteReady&&station==cfg&&!PinValid&&!checkingPin;
        bool Job()=>!stop.IsCancellationRequested&&RemoteReady&&station==cfg&&job();
        void Notice(string text)=>Dispatcher.UIThread.Post(()=>{if(Available())guest.GtaMessage(text);});
        try{
            var client=new GtaProgressClient(station);
            // The starter is built in. Only a protected server may override it.
            // Never send a station credential over plaintext to obtain a save.
            var baseline=GameChannel(station)?await client.Base(stop):null;
            async Task<bool> Current()=>await Dispatcher.UIThread.InvokeAsync(()=>
                Available()&&owner!=null&&guest.OwnsGta(owner));
            if(owner!=null&&!await Current())throw new OperationCanceledException();
            var personal=owner!=null?await client.Load(owner,stop):null;
            if(owner!=null&&!await Current())throw new OperationCanceledException();
            if(start.Environment["LARP_DATA_DIR"] is not {} data)throw new InvalidDataException();
            var starter=baseline?.Bytes??GtaProgressClient.Starter();
            var choice=GtaSaveChoice.Merge;
            if(owner!=null&&GtaSaveSlots.HasClubCollision(starter,personal?.Bytes)){
                var selected=await Dispatcher.UIThread.InvokeAsync(()=>guest.ChooseGtaSaveCollision(owner,()=>Available()&&Job()));
                if(selected==null||!await Current()||!await Dispatcher.UIThread.InvokeAsync(Job))throw new OperationCanceledException();
                choice=selected.Value;
            }
            // No slot lease or live directory is acquired before a conflict choice.
            if(!await Dispatcher.UIThread.InvokeAsync(Job)||owner!=null&&!await Current())throw new OperationCanceledException();
            slots=new GtaSaveSlots(starter,GtaSaveSlots.SaveDirectory(data));
            slots.Prepare(personal?.Bytes,choice);
            if(!await Dispatcher.UIThread.InvokeAsync(Job)||owner!=null&&!await Current())throw new OperationCanceledException();
            Notice(choice switch {
                GtaSaveChoice.Club=>"Клубный слот готов. Этот запуск не изменит личные сохранения профиля.",
                GtaSaveChoice.Personal=>"Выбран личный слот. Клубная версия того же слота не подменена.",
                _ when personal!=null=>"Клубная история и ваши сохранения доступны в меню «Загрузить игру».",
                _=>"Клубный слот готов. В меню игры выберите «Игра → Загрузить игру → Конец пути»."
            });
            async Task Save(byte[] snapshot){
                if(owner==null||choice==GtaSaveChoice.Club)return;
                for(int attempt=0;attempt<2;attempt++){
                    async Task<bool> Ask(){
                        ReportStage(GtaSessionPhase.SaveDecision);
                        var accepted=await Dispatcher.UIThread.InvokeAsync(()=>guest.GtaConsent(owner,Available,attempt>0));
                        if(accepted)ReportStage(GtaSessionPhase.Uploading);
                        return accepted;
                    }
                    try{
                        bool stored=await client.Offer(owner,snapshot,personal?.Tag,Current,Ask,stop);
                        if(stored)Dispatcher.UIThread.Post(()=>{if(Available()&&guest.OwnsGta(owner))guest.RefreshGtaStatus();});
                        if(await Current())Notice(stored?"Прогресс сохранён. Продолжайте игру с любого ПК клуба.":
                            (attempt==0?"Прогресс не отправлен.":"Повторная отправка отменена.")+" На ПК восстановлен клубный слот.");
                        return;
                    }catch(HttpRequestException e) when(e.StatusCode==HttpStatusCode.PreconditionFailed){
                        Notice("На сервере уже есть другая версия. Она сохранена без изменений.");
                        return;
                    }catch(Exception e) when(!stop.IsCancellationRequested&&e is IOException or HttpRequestException or TaskCanceledException){
                        WriteLog("GTA 6 · upload · "+e.GetType().Name);
                        if(attempt==1)Notice("Запись на сервер не подтверждена. На ПК восстановлен клубный слот.");
                    }
                }
            }
            return new(slots,Current,Save,Release,ReportStage,e=>{
                WriteLog("GTA 6 · progress · "+e.GetType().Name);
                Notice("Не удалось обработать слоты GTA 6. Попросите администратора проверить станцию.");
            });
        }catch(Exception e){
            WriteLog("GTA 6 · prepare · "+e.GetType().Name);
            try{slots?.Dispose();}finally{Release();}
            throw;
        }
    }
}

// The job may finish minutes or hours before the game. Keep proven process
// handles and only the slot lease, not the launcher DLL locks.
internal sealed class GtaPlaySession(GtaSaveSlots slots,Func<Task<bool>> current,Func<byte[],Task> save,
    Action release,Action<GtaSessionPhase> reportStage,Action<Exception> error) : IDisposable {
    // One unresolved station session is intentionally held until Agent restart/manual recovery.
    // Never let an exception release the exclusive slot lease and invite a second launch.
    static GtaPlaySession? retainedForReview;
    void RetainForReview()=>Interlocked.CompareExchange(ref retainedForReview,this,null);
    bool watching;
    internal void Follow(LocalGameWindow.Observation observation,bool confirmed){
        watching=true;
        _=Finish(observation,confirmed);
    }
    async Task Finish(LocalGameWindow.Observation observation,bool confirmed){
        byte[]? snapshot=null;bool safeExit=false;
        try{
            using(observation){
                while(true){
                    var upload=await observation.WaitUntilInactive(confirmed,
                        state=>reportStage(GuestGtaLaunch.Phase(state))).ConfigureAwait(false);
                    reportStage(GtaSessionPhase.Restoring);
                    if(upload&&await current()&&observation.InactiveNow(confirmed)&&observation.CanUpload(confirmed)){
                        try{snapshot=slots.SnapshotIfChanged();}
                        catch(Exception e) when(e is not OutOfMemoryException){observation.Unconfirm();error(e);}
                    }
                    // A new launch may appear while checking the profile or reading its slots. No
                    // captured snapshot or cleanup is accepted until the negative fence is fresh again.
                    if(!observation.InactiveNow(confirmed)){
                        if(snapshot!=null){CryptographicOperations.ZeroMemory(snapshot);snapshot=null;}
                        observation.Unconfirm();continue;
                    }
                    if(!observation.CanUpload(confirmed)&&snapshot!=null){CryptographicOperations.ZeroMemory(snapshot);snapshot=null;}
                    // No await between the final absence check and restoration. Only a successful
                    // reset permits disposal; never retry a destructive reset on an uncertain error.
                    slots.Reset();safeExit=true;break;
                }
            }
            // Do not leave personal files on a shared machine during consent or a network retry.
            if(snapshot!=null)await save(snapshot);
        }catch(Exception e) when(e is not OutOfMemoryException){error(e);}
        finally{
            if(snapshot!=null)CryptographicOperations.ZeroMemory(snapshot);
            if(safeExit)Close();
            else {
                reportStage(GtaSessionPhase.Review);
                RetainForReview(); // Never invoke Dispose/Reset on an unresolved game.
            }
        }
    }
    void Close(){
        try{slots.Dispose();}
        catch(Exception e) when(e is not OutOfMemoryException){error(e);}
        finally{release();}
    }
    public void Dispose(){if(!watching)Close();}
}
