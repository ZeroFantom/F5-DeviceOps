using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using System.Diagnostics;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using F5.Shared;
using Portal = F5.AgentInternal.GuestPortalUi;

namespace F5.AgentInternal;

internal sealed partial class GuestExperience {
    // Разрешения, подтверждение, исполнение действий и отзыв согласия.
    GuestCapabilityInventory.Availability CurrentAvailability()=>new(
        GuestSignedIn&&enabled&&expanded&&!manualPaused&&!stopping&&AssistantActive&&DateTimeOffset.UtcNow-policyAt<TimeSpan.FromSeconds(30)&&canAct(),
        profile.Gaming,networkTools,CanPlan(),displayChanges,peripheralChanges,GuestBrowserPilot.Ready,!mcp.RegionBlocks("zapret_start"));
    bool CanPlan()=>uiAutomation&&!profile.Gaming&&enabled&&expanded&&!manualPaused&&!stopping&&AssistantActive&&DateTimeOffset.UtcNow-policyAt<TimeSpan.FromSeconds(30)&&canAct()&&GuestUiAutomation.GuestDesktop();
    bool CanExecute(GuestAction a)=>AssistantNavigation.IsWorker(a.Name)
        ? a.RemoteId==null&&NavigationAvailable&&AssistantActive&&(a.Name!=AssistantNavigation.Web||GuestBrowserPilot.Ready)
        : AdminChatOpen ? a.RemoteId==null&&a.Name==GuestWindowExplorer.ActionName&&NavigationAvailable&&AssistantActive
        : GuestSignedIn&&enabled&&expanded&&!manualPaused&&!stopping&&AssistantActive&&DateTimeOffset.UtcNow-policyAt<TimeSpan.FromSeconds(30)&&canAct()&&(!GuestMcp.Network(a.Name)||(networkTools&&!profile.Gaming))&&(!GuestBrowserCommands.Pilot(a.Name)||CanPlan()&&GuestBrowserPilot.Ready)&&(!GuestPlanner.IsPlanned(a.Name)||CanPlan())&&(a.Name!=GuestPlanner.DisplayPreview||displayChanges)&&(!GuestPlanner.IsPeripheral(a.Name)||peripheralChanges)&&(a.Name!=GuestWindowExplorer.ActionName&&!GuestScenarioClient.IsPlayback(a.Name)||windowExploration&&CanPlan());
    void Offer(GuestAction action){
        if(mcp.RegionBlocks(action.Name)){
            if(history!=null)history.Text+="\n\nF5 · AI: "+GuestMcp.RegionDenied;
            return;
        }
        pendingAction=action;pendingUntil=DateTimeOffset.UtcNow.AddSeconds(45);if(history!=null)history.Text+="\n\nF5 · AI: "+action.Label+"? "+(action.Name==GuestFaceitRepair.ActionName?"Сохраните прогресс и закройте игры и документы: Windows начнёт обычную перезагрузку. ":GuestMcp.Network(action.Name)?"Сетевое соединение может временно прерваться. ":"")+"Пожалуйста, подтвердите действие.";UpdateButtons();}
    bool UiHandoffAllowed(int pid)=>pid>0&&uiTargetPid==pid&&ChatAvailable&&(!AdminChatOpen||AssistantHandoff&&!HasGuestSession)&&
        uiAutomation&&(!explorationRunning||windowExploration)&&expanded&&!manualPaused&&!profile.Gaming&&
        (AssistantActive||GuestUiAutomation.ForegroundPid()==pid||explorationRunning&&GuestAppPilot.ForegroundMatches(pid));
    bool CheckUiOnDispatcher(int pid,CancellationToken ct){
        var check=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Dispatcher.UIThread.Post(()=>check.TrySetResult(UiHandoffAllowed(pid)));
        try{return check.Task.WaitAsync(TimeSpan.FromSeconds(1),ct).GetAwaiter().GetResult();}catch{return false;}
    }
    async Task<GuestActionResult> RunUi(GuestAction action,CancellationToken ct){
        await model.Pause(Set);ct.ThrowIfCancellationRequested();if(!CanPlan())return new(false,GuestMcp.Denied);
        using var target=GuestUiAutomation.Start();uiTargetPid=target.Id;var pid=uiTargetPid;
        try{return await Task.Run(()=>GuestUiaIsolation.Select(target,action.Name,()=>CheckUiOnDispatcher(pid,ct),ct),ct);}
        finally{uiTargetPid=0;}
    }
    bool CheckAudioOnDispatcher(CancellationToken ct){
        var check=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Dispatcher.UIThread.Post(()=>check.TrySetResult(audioActionRunning&&CanPlan()));
        try{return check.Task.WaitAsync(TimeSpan.FromSeconds(1),ct).GetAwaiter().GetResult();}catch{return false;}
    }
    async Task<GuestActionResult> RunAudio(GuestAction action,CancellationToken ct){
        audioActionRunning=true;
        try{
            await model.Pause(Set);ct.ThrowIfCancellationRequested();if(!CanPlan())return new(false,GuestMcp.Denied);
            return await Task.Run(()=>action.Name==GuestPlanner.DisplayCheck?GuestDisplay.Run(action,()=>CheckAudioOnDispatcher(ct),ct):action.Name==GuestPlanner.AudioDevices?GuestAudio.Inventory(action,()=>CheckAudioOnDispatcher(ct),ct):GuestAudio.Run(action,()=>CheckAudioOnDispatcher(ct),ct),ct);
        }finally{audioActionRunning=false;}
    }
    async Task<GuestActionResult> RunExplorer(GuestAction action,CancellationToken ct){
        if(action.Value==null||GuestWindowExplorer.Parse(action.Value) is not {} request||!CanExecute(action)||AssistantOwner==null)return new(false,GuestMcp.Denied);
        var chat=CaptureChat();
        explorationRunning=true;var window=AssistantOwner!;var oldTop=window.Topmost;if(!embeddedAssistant)window.Topmost=true;
        try{
            using var target=GuestWindowExplorer.Start(request.Kind);uiTargetPid=target.Id;var pid=uiTargetPid;
            bool Allowed()=>CheckUiOnDispatcher(pid,ct);
            if(history!=null)history.Text+="\n\nИсследуем окно. Если оно не активировалось, щёлкните по нему. Не переключайтесь на другие приложения.";
            var completed=new List<string>();var used=new HashSet<string>(StringComparer.Ordinal);var overall=Stopwatch.StartNew();
            for(int step=0;step<GuestWindowExplorer.MaxSteps&&overall.Elapsed<TimeSpan.FromMinutes(3);step++){
                ct.ThrowIfCancellationRequested();
                activityStage="Исследуем окно · "+(step+1)+"/"+GuestWindowExplorer.MaxSteps;SyncActivityNotice();
                var snap=await Task.Run(()=>GuestUiaIsolation.Inspect(target,request.Kind,Allowed,ct),ct);
                if(!SameChat(chat))return new(false,GuestMcp.Denied);
                if(snap==null)return new(false,completed.Count==0?"Окно не удалось безопасно исследовать.":"Выполнено шагов: "+completed.Count+". Следующее окно не поддерживается или недоступно; цепочка остановлена.");
                var summary=GuestWindowExplorer.Describe(snap);if(history!=null)history.Text+="\n\n"+summary;
                if(string.IsNullOrWhiteSpace(request.Goal))return new(snap.Complete,summary);
                var available=GuestWindowExplorer.Available(snap,used);
                if(!snap.Complete||available.Items.Length==0)return new(false,"Подтверждённых шагов: "+completed.Count+". Больше нет однозначных доступных действий.");
                var proposed=await model.PlanWindow(request.Goal,available,completed,profile,Set,ct);
                if(!SameChat(chat)||proposed==null||!UiHandoffAllowed(pid))return new(false,completed.Count==0?"Не найдено однозначное разрешённое действие. Нажатия не было.":"Подтверждённых шагов: "+completed.Count+". Модель не предложила следующий шаг; итог задачи не подтверждён.");
                await model.Pause(Set);ct.ThrowIfCancellationRequested();if(!SameChat(chat)||!UiHandoffAllowed(pid))return new(false,GuestMcp.Denied);
                if(history!=null)history.Text+="\n\nШаг "+(step+1)+": «"+proposed.Name+"». После подтверждения вернитесь фокусом в исследованное окно в течение 8 секунд.";
                activityStage="Ожидаем подтверждения";
                explorationConsent=new(TaskCreationOptions.RunContinuationsAsynchronously);
                bool approved=false;
                try{UpdateButtons();approved=await explorationConsent.Task.WaitAsync(TimeSpan.FromSeconds(30),ct);}catch(TimeoutException){}finally{explorationConsent=null;UpdateButtons();}
                if(!approved||!SameChat(chat)||!UiHandoffAllowed(pid))return new(false,"Цепочка остановлена. Подтверждённых шагов: "+completed.Count+".");
                activityStage="Выполняем шаг "+(step+1);SyncActivityNotice();
                var result=await Task.Run(()=>GuestUiaIsolation.Invoke(target,snap,proposed,Allowed,ct),ct);
                if(!SameChat(chat))return new(false,GuestMcp.Denied);
                Reply(chat,result.Message);
                if(!result.Ok)return new(false,"Действие не подтверждено; цепочка остановлена. "+result.Message);
                used.Add(GuestWindowExplorer.Key(proposed));completed.Add(proposed.Name);
                // A verified child dialog is a terminal result until a separate adapter permits its controls.
                if(proposed.Kind=="button")return new(true,result.Message);
            }
            return new(false,"Достигнут лимит цепочки. Подтверждённых шагов: "+completed.Count+". Итог задачи требует проверки.");
        }catch(OperationCanceledException){throw;}
        catch(GuestUiaIsolation.UncertainException ex){return new(false,ex.Message);}
        catch{return new(false,"Не удалось подтвердить исследование или действие. Автоматического повтора не было.");}
        finally{explorationConsent=null;uiTargetPid=0;explorationRunning=false;window.Topmost=oldTop;UpdateButtons();}
    }
    async Task<GuestActionResult> RunPeripheral(GuestAction action,CancellationToken ct){
        peripheralRunning=true;
        try{
            await model.Pause(Set);ct.ThrowIfCancellationRequested();if(!CanPlan()||!peripheralChanges)return new(false,GuestMcp.Denied);
            bool Check(){
                var result=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                Dispatcher.UIThread.Post(()=>result.TrySetResult(peripheralRunning&&peripheralChanges&&CanPlan()));
                try{return result.Task.WaitAsync(TimeSpan.FromSeconds(1),ct).GetAwaiter().GetResult();}catch{return false;}
            }
            return await Task.Run(()=>GuestPeripheral.Run(action,Check,ct),ct);
        }finally{peripheralRunning=false;}
    }
    async Task<bool> ConfirmDisplay(ChatTarget chat,CancellationToken ct){
        if(!SameChat(chat)||!displayChanges||!CanPlan()||AssistantOwner==null)return false;
        PlaceChat();displayConsent=new(TaskCreationOptions.RunContinuationsAsynchronously);
        if(history!=null)history.Text+="\n\nНовый режим применён временно. Если всё видно, нажмите «Сохранить». Иначе прежний режим будет восстановлен.";
        try{UpdateButtons();return await displayConsent.Task.WaitAsync(ct);}
        finally{displayConsent=null;UpdateButtons();}
    }
    async Task<GuestActionResult> RunDisplay(GuestAction action,CancellationToken ct){
        var chat=CaptureChat();
        displayRunning=true;
        try{
            await model.Pause(Set);ct.ThrowIfCancellationRequested();
            return await GuestDisplayPreview.Run(action.Value,()=>displayChanges&&CanPlan(),token=>ConfirmDisplay(chat,token),ct);
        }finally{displayRunning=false;}
    }
    bool browserRequestPolling;
    async Task PollBrowserRequest(){
        if(browserRequestPolling||working||preparing||unloading||pendingAction!=null||!CanExecute(new("open_browser",null,"")))return;
        browserRequestPolling=true;var chat=CaptureChat();
        try{using var response=await send(HttpMethod.Post,"guest-browser-request/claim",new{});if(response.StatusCode!=System.Net.HttpStatusCode.OK)return;
            var request=await response.Content.ReadFromJsonAsync<GuestBrowserRequest>();if(request==null||request.State!="offered"||request.Expires<=DateTimeOffset.UtcNow||chat.Epoch!=accountEpoch||pendingAction!=null||working||!GuestBrowserCommands.Valid(request.Kind,request.Value))return;
            var action=new GuestAction(request.Kind,request.Value,"Администратор предлагает: "+GuestBrowserCommands.Label(request.Kind,request.Value),request.Id);
            if(SameChat(chat)&&CanExecute(action)){Offer(action);if(pendingUntil>request.Expires)pendingUntil=request.Expires;}else await BrowserDecision(request.Id,"declined");
        }catch{}finally{browserRequestPolling=false;}
    }
    async Task<bool> BrowserDecision(string id,string state){try{using var response=await send(HttpMethod.Post,"guest-browser-request/decision",new GuestBrowserDecision(id,state));return response.IsSuccessStatusCode;}catch{return false;}}
    void ClearAction(bool report=true){if(report&&pendingAction?.RemoteId is {} remote)_=BrowserDecision(remote,"declined");pendingAction=null;pendingUntil=default;displayConsent?.TrySetResult(false);explorationConsent?.TrySetResult(false);UpdateButtons();}
    // A guest can ask for a maintenance operation, but cannot authorize it in chat.
    InteractionLayer? chatOverlay;
    Control WithChatOverlay(Control control){
        var layer=new InteractionLayer();
        chatOverlay=layer;
        layer.DetachedFromVisualTree+=(_,_)=>{if(chatOverlay==layer)chatOverlay=null;};
        return new Grid{Children={control,layer}};
    }
    async Task<bool> ApproveLocalMaintenance(GuestAction action,DateTimeOffset expires,CancellationToken cancel){
        if(AssistantOwner is not {} owner||!CanExecute(action))return false;
        var layer=owner is LocalWindow local?local.interactionLayer:owner==widget?chatOverlay:null;
        var remaining=expires-DateTimeOffset.UtcNow;
        if(layer==null||layer.IsVisible||remaining<=TimeSpan.Zero)return false;
        var epoch=accountEpoch;
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(remaining);
        var input=new TextBox{PasswordChar='●',MaxLength=10,Watermark="От 6 до 10 цифр"};
        var approve=Portal.Button("Подтвердить",primary:true);
        var dismiss=Portal.Button("Отмена");
        var body=new StackPanel{Spacing=14,Children={
            Portal.Text(action.Label,15),Portal.Input("PIN администратора",input),approve,dismiss}};
        bool Valid()=>input.Text is {Length:>=6 and <=10} text&&text.All(char.IsAsciiDigit);
        bool SameSession()=>!limit.IsCancellationRequested&&DateTimeOffset.UtcNow<expires&&
            epoch==accountEpoch&&owner==AssistantOwner&&owner.IsVisible&&owner.IsActive;
        // The modal keeps the underlying assistant disabled. Restore it before evaluating
        // CanExecute and require all permissions again before sending even the PIN attempt.
        bool Allowed()=>SameSession()&&!layer.IsVisible&&CanExecute(action);
        void Submit(){if(layer.Current(body)&&Valid()&&SameSession())layer.Finish(body,true);}
        approve.IsEnabled=false;
        input.TextChanged+=(_,_)=>approve.IsEnabled=Valid();
        input.KeyDown+=(_,e)=>{if(e.Key==Key.Enter){e.Handled=true;Submit();}};
        approve.Click+=(_,_)=>Submit();
        dismiss.Click+=(_,_)=>layer.Finish(body,false);
        // Keep watching the same visible session until the one-shot PIN grant is revoked.
        void Invalidate(object? sender,EventArgs e)=>limit.Cancel();
        owner.Deactivated+=Invalidate;
        try{
            if(!await layer.ShowAsync("Действие на станции",body,input,limit.Token)||!Allowed()||!Valid())return false;
            var code=input.Text!;
            input.Text="";
            using var response=await send(HttpMethod.Post,"admin-pin/verify",new AdminPinAttempt(code));
            if(!response.IsSuccessStatusCode)return false;
            var grant=await response.Content.ReadFromJsonAsync<AdminPinGrant>();
            if(grant==null||grant.Session is not {Length:64}||grant.ExpiresAt<=DateTimeOffset.UtcNow)return false;
            using var logout=await send(HttpMethod.Post,"admin-pin/logout",new AdminPinSession(grant.Session));
            return logout.IsSuccessStatusCode&&Allowed()&&grant.ExpiresAt>DateTimeOffset.UtcNow;
        }finally{owner.Deactivated-=Invalidate;input.Text="";}
    }
    internal event Action? MouseLightingFailed;
    async Task RunAction(){
        var action=pendingAction;if(action==null||working||unloading)return;var expires=pendingUntil;ClearAction(false);if(DateTimeOffset.UtcNow>=expires)return;
        if(mcp.RegionBlocks(action.Name)){if(history!=null)history.Text+="\n\nF5 · AI: "+GuestMcp.RegionDenied;return;}
        if(!CanExecute(action)){if(history!=null)history.Text+="\n\nF5 · AI: "+GuestMcp.Denied;return;}
        var chat=CaptureChat();
        working=true;ActionRunning=true;activityStage="Выполняем действие";active=new();UpdateButtons();
        try{
            if(action.RemoteId is {} remoteId&&(!await BrowserDecision(remoteId,"approved")||
               !SameChat(chat)||DateTimeOffset.UtcNow>=expires||!CanExecute(action))){
                Reply(chat,"F5 · Запрос администратора больше не доступен.");
                return;
            }
            if(!AdminChatOpen&&!AssistantNavigation.IsWorker(action.Name)&&action.RemoteId==null&&action.Name is not ("ticket_create" or "ticket_status" or "guest_idea")&&!action.Name.StartsWith("lan_",StringComparison.Ordinal)){
                if(!await ApproveLocalMaintenance(action,expires,active.Token)){
                    Reply(chat,"F5 · Для обслуживания на станции нужен PIN администратора. Действие отменено.");
                    return;
                }
            }
            if(!SameChat(chat))return;
            var result=AssistantNavigation.IsWorker(action.Name)?await Navigate(action,chat,active.Token):action.Name==GuestFaceitRepair.ActionName?await GuestFaceitRepair.Run(action,()=>CanExecute(action),active.Token):action.Name.StartsWith("lan_",StringComparison.Ordinal)?await GameAction(action,chat):action.Name=="guest_idea"?await SendIdea(action):action.Name is "ticket_create" or "ticket_status"?await Ticket(action):action.Name==GuestScenarioClient.GraphPlaybackAction?await RunSignedGraph(action,active.Token):action.Name==GuestScenarioClient.PlaybackAction?await RunSignedScenario(action,active.Token):action.Name==GuestWindowExplorer.ActionName?await RunExplorer(action,active.Token):GuestPlanner.IsPeripheral(action.Name)?await RunPeripheral(action,active.Token):action.Name==GuestPlanner.DisplayPreview?await RunDisplay(action,active.Token):GuestPlanner.IsUi(action.Name)?await RunUi(action,active.Token):GuestPlanner.IsPlanned(action.Name)?await RunAudio(action,active.Token):await mcp.Invoke(action,networkTools,()=>CanExecute(action),active.Token);
            if(action.Name=="rgb_mouse"&&!result.Ok&&result.Message!=GuestMcp.Denied&&!active.IsCancellationRequested)
                MouseLightingFailed?.Invoke();
            if(SameChat(chat)&&(GuestPlanner.IsPlanned(action.Name)||action.Name==GuestWindowExplorer.ActionName||GuestScenarioClient.IsPlayback(action.Name))){
                lastUiResult=result.Message;lastUiResultAt=DateTimeOffset.UtcNow;
            }
            if(action.RemoteId is {} remoteResult&&chat.Epoch==accountEpoch&&GuestSignedIn)
                await BrowserDecision(remoteResult,result.Ok?(action.Name=="browser_wiki_sections"?"completed":"requested"):"failed");
            Reply(chat,"F5 · AI: "+result.Message);
        }catch(OperationCanceledException){}
        catch{Reply(chat,"F5 · AI: "+GuestPrompt.UnknownReply);}
        finally{working=false;ActionRunning=false;active.Dispose();active=null;UpdateButtons();}
    }
}
