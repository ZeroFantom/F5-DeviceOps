using ToolIds = F5.Shared.DeviceOpsDefaults.Agent.GuestTools;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using System.Diagnostics;

namespace F5.AgentInternal;

internal sealed partial class GuestExperience {
    bool ChatAvailable=>enabled&&PolicyFresh&&(AdminChatOpen?AdminChatActive:LanAvailable);
    bool AssistantHandoff=>explorationRunning&&ActionRunning&&expanded&&!manualPaused&&windowExploration;
    bool NavigationAvailable=>ChatAvailable&&(!AdminChatOpen||!HasGuestSession)&&windowExploration&&uiAutomation&&
        !manualPaused&&!stopping&&expanded&&AssistantOwner is {IsVisible:true}&&GuestUiAutomation.GuestDesktop();
    bool waitingForApp;
    GuestWebSession? webSession;
    ComboBox? workerPicker;
    const int OpenPage=-1;

    bool BrowserAllowed(GuestWebSession session)=>ReferenceEquals(webSession,session)&&NavigationAvailable&&
        (AssistantActive||session.BrowserPid>0&&GuestUiAutomation.ForegroundPid()==session.BrowserPid);

    Control BuildWorkerPicker(){
        var picker=new ComboBox{IsVisible=false,MinWidth=185,MaxWidth=290,Margin=new(0,0,6,0),HorizontalAlignment=HorizontalAlignment.Left,
            PlaceholderText="Выберите действие",MaxDropDownHeight=240};
        AutomationProperties.SetName(picker,"Доступные действия на текущем шаге");
        picker.SelectionChanged+=(_,_)=>{
            if(ReferenceEquals(workerPicker,picker)&&picker.IsVisible&&confirmAction!=null){
                confirmAction.IsEnabled=picker.SelectedIndex>=0;
                ToolTip.SetTip(picker,picker.SelectedItem as string);
            }
        };
        return workerPicker=picker;
    }
    sealed record StepChoice(int Id,string Name);
    // Capture the exact option while handling the click. The picker may change
    // before an asynchronously resumed worker gets another turn on the UI thread.
    sealed class StepApproval(StepChoice[] choices){
        internal TaskCompletionSource<bool> Consent {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int? Selected {get;private set;}
        internal void Confirm(int index){
            if(Consent.Task.IsCompleted||index<0||index>=choices.Length)return;
            Selected=choices[index].Id;
            Consent.TrySetResult(true);
        }
    }
    StepApproval? workerApproval;

    static void StepApprovalSelfTest(){
        StepChoice[] choices=[new(7,"Первая"),new(15,"Вторая")];
        var step=new StepApproval(choices);
        step.Confirm(-1);step.Confirm(2);
        if(step.Consent.Task.IsCompleted)throw new InvalidOperationException("Missing selection confirmed");
        step.Confirm(0);step.Confirm(1);
        if(!step.Consent.Task.IsCompletedSuccessfully||!step.Consent.Task.Result||step.Selected!=7)
            throw new InvalidOperationException("Confirmed selection changed");
        var cancelled=new StepApproval(choices);
        cancelled.Consent.TrySetResult(false);cancelled.Confirm(1);
        if(cancelled.Consent.Task.Result||cancelled.Selected!=null)throw new InvalidOperationException("Expired selection accepted");
    }

    // A proposal never authorizes a click. A fresh, short-lived selection is bound to this view and snapshot.
    async Task<int?> PickStep(ChatTarget chat,StepChoice[] choices,int? suggested,Func<bool> valid,CancellationToken ct){
        if(!SameChat(chat)||!valid()||workerPicker is not {} picker||confirmAction is not {} button||
           choices.Length==0||choices.DistinctBy(x=>x.Id).Count()!=choices.Length)return null;
        int index=Array.FindIndex(choices,x=>x.Id==suggested);
        Reply(chat,index<0?"Выберите действие из списка и подтвердите.":"Предлагаю «"+choices[index].Name+"». Можно изменить выбор.");
        activityStage="Ожидаем подтверждения";
        var approval=new StepApproval(choices);
        workerApproval=approval;
        explorationConsent=approval.Consent;
        try{
            picker.ItemsSource=choices.Select(x=>x.Name).ToArray();
            picker.IsVisible=true;
            picker.SelectedIndex=index;
            button.IsEnabled=index>=0;
            UpdateButtons();
            if(!await approval.Consent.Task.WaitAsync(TimeSpan.FromSeconds(45),ct)||ct.IsCancellationRequested||
                !SameChat(chat)||!ReferenceEquals(workerPicker,picker)||!valid())return null;
            return ReferenceEquals(workerApproval,approval)?approval.Selected:null;
        }catch(TimeoutException){return null;}
        finally{
            picker.IsVisible=false;
            picker.ItemsSource=null;
            ToolTip.SetTip(picker,null);
            button.IsEnabled=true;
            if(ReferenceEquals(workerApproval,approval))workerApproval=null;
            if(ReferenceEquals(explorationConsent,approval.Consent))explorationConsent=null;
            UpdateButtons();
        }
    }

    bool OfferNavigation(string q){
        if(GuestCapabilityInventory.IsHelp(q)){
            if(history!=null)history.Text+="\n\n"+NavigationHelp();
            return AdminChatOpen;
        }
        var request=AssistantNavigation.Parse(q);
        if(request==null)return false;
        // Preserve the established ordinary-browser path for stations without assisted browsing.
        if(!AdminChatOpen&&request.Worker==AssistantNavigation.Web&&(!windowExploration||!GuestBrowserPilot.Ready)
            &&GuestMcp.Interpret(q).Action is {Name:ToolIds.Search or ToolIds.Page})return false;
        var action=request.Offer(q);
        if(CanExecute(action))Offer(action);
        else if(history!=null)history.Text+="\n\nF5 · "+NavigationHelp();
        return true;
    }
    string NavigationHelp(){
        if(AdminChatOpen&&HasGuestSession)return "Для управления приложениями из режима администратора сначала выйдите из профиля гостя.";
        if(!windowExploration)return "Навигация отключена. В разрешениях ИИ для этого ПК включите «Гостевые сценарии» и «Окна и браузер».";
        if(!NavigationAvailable)return "Для навигации откройте чат на обычном рабочем столе Windows без повышения прав.";
        return "FlaUI · «В Steam открой библиотеку», «Посмотри вкладки в G HUB», «В MSI Center нажми Mystic Light», «В NVIDIA App открой драйверы».\n"+
            (GuestBrowserPilot.Ready?"Chrome · «Найди в интернете поддержку Steam». Поиск идёт в отдельном окне. Каждое нажатие требует подтверждения.":
             "Поиск с выбором ссылки недоступен. Проверьте Chrome, ChromeDriver и его контрольную сумму на этом ПК.");
    }

    async Task<GuestActionResult> Navigate(GuestAction action,ChatTarget chat,CancellationToken ct){
        if(!CanExecute(action)||action.RemoteId!=null||AssistantNavigation.Parse(action.Value) is not {} request||
            action!=request.Offer(action.Value!)||!SameChat(chat))return new(false,GuestMcp.Denied);
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromMinutes(3));
        explorationRunning=true;
        try{
            return request.Worker==AssistantNavigation.Web?await Browse(request,chat,limit.Token):await ExploreApp(request,chat,limit.Token);
        }catch(OperationCanceledException) when(!ct.IsCancellationRequested){return new(false,"Время навигации истекло. Повторных нажатий не было.");}
        catch(OperationCanceledException){throw;}
        catch(GuestUiaIsolation.UncertainException ex){return new(false,ex.Message);}
        catch{return new(false,request.Worker==AssistantNavigation.Web?
            "Не удалось подтвердить страницу. Проверьте ChromeDriver, правила сети и доступность сайта. Повторного перехода не было.":
            "Окно изменилось или недоступно. Повторного нажатия не было.");}
        finally{webSession=null;waitingForApp=false;uiTargetPid=0;explorationRunning=false;UpdateButtons();}
    }

    async Task<GuestActionResult> Browse(AssistantNavigation.Request request,ChatTarget chat,CancellationToken ct){
        bool Valid()=>!ct.IsCancellationRequested&&SameChat(chat)&&webSession is {} current&&BrowserAllowed(current);
        await using var session=new GuestWebSession(Valid,ct);
        webSession=session;
        activityStage="Открываем отдельное окно Chrome";SyncActivityNotice();
        Reply(chat,"Chrome откроется без Вашего профиля. Вернитесь в чат для выбора ссылки. Не вводите личные данные.");
        var page=request.Visit?await session.VisitAsync(request.Target):await session.SearchAsync(request.Target);
        var visited=new List<string>();
        while(Valid()){
            var links=visited.Count>=GuestWindowExplorer.MaxSteps?[]:page.Links;
            var choices=links.Select(x=>new StepChoice(x.Id,x.Host+" · "+x.Name)).ToList();
            if(page.CanOpen)choices.Insert(0,new(OpenPage,"Открыть эту страницу в своём браузере · "+page.Host));
            if(choices.Count==0)return new(false,"На странице "+page.Host+" нет доступных ссылок. Уточните запрос или откройте сайт самостоятельно.");
            Reply(chat,$"Chrome · {page.Host} · доступно ссылок {links.Length}. При завершении сеанса отдельное окно закроется.");
            int? suggested=null;
            if((!poolEnabled||AdminChatOpen)&&model.Prepared&&links.Length!=0){
                try{suggested=await model.PlanLink(request.Goal,page,visited.ToArray(),profile,Set,ct);}
                catch(Exception) when(!ct.IsCancellationRequested){/* Only a manual choice remains. */}
            }
            if(!Valid())break;
            var choice=await PickStep(chat,choices.ToArray(),suggested,Valid,ct);
            if(choice==null||!Valid())break;
            if(choice==OpenPage)return await session.OpenAsync(page);
            var target=links.Single(x=>x.Id==choice);
            activityStage="Проверяем ссылку в Chrome";SyncActivityNotice();
            page=await session.ClickAsync(page,target.Id);
            visited.Add(target.Name);
            Reply(chat,"Открыта ссылка «"+target.Name+"» на "+page.Host+".");
        }
        return new(false,"Сеанс Chrome завершён. Переходов по ссылкам выполнено · "+visited.Count+".");
    }

    async Task<GuestActionResult> ExploreApp(AssistantNavigation.Request request,ChatTarget chat,CancellationToken ct){
        var label=GuestAppPilot.Label(request.Target);
        activityStage="Переключитесь в "+label;
        Reply(chat,"Переключитесь в открытое окно "+label+" в течение 10 секунд. Дождитесь списка кнопок, затем вернитесь в чат.");
        waitingForApp=true;SyncActivityNotice();
        using var target=await GuestAppPilot.WaitForTarget(request.Target,ct);
        waitingForApp=false;
        if(target==null)return new(false,"Не удалось подтвердить окно "+label+" в текущем сеансе. Откройте приложение и повторите запрос.");
        uiTargetPid=target.Id;
        bool Valid()=>!ct.IsCancellationRequested&&SameChat(chat)&&UiHandoffAllowed(target.Id);
        bool Allowed()=>CheckUiOnDispatcher(target.Id,ct);
        var completed=new List<string>();
        var used=new HashSet<string>(StringComparer.Ordinal);
        for(int step=0;step<GuestWindowExplorer.MaxSteps&&Valid();step++){
            activityStage="Проверяем окно "+label;SyncActivityNotice();
            var snap=await Task.Run(()=>GuestUiaIsolation.Inspect(target,request.Target,Allowed,ct),ct);
            if(!Valid()||snap is not {Complete:true})return new(false,"Не удалось прочитать все доступные элементы "+label+". Проверьте фокус и версию приложения.");
            Reply(chat,GuestWindowExplorer.Describe(snap));
            var available=GuestWindowExplorer.Available(snap,used);
            if(available.Items.Length==0)break;
            GuestWindowExplorer.Candidate? suggested=null;
            if((!poolEnabled||AdminChatOpen)&&model.Prepared){
                try{suggested=await model.PlanWindow(request.Goal,available,completed,profile,Set,ct);}
                catch(Exception) when(!ct.IsCancellationRequested){/* Never execute a fallback click. */}
            }
            if(!Valid())break;
            Reply(chat,"После подтверждения снова переключитесь в "+label+".");
            var id=await PickStep(chat,available.Items.Select(x=>new StepChoice(x.Id,x.Name)).ToArray(),suggested?.Id,Valid,ct);
            if(id==null||!Valid())break;
            var chosen=available.Items.Single(x=>x.Id==id);
            activityStage="Вернитесь в "+label;SyncActivityNotice();
            var result=await Task.Run(()=>GuestUiaIsolation.Invoke(target,snap,chosen,Allowed,ct),ct);
            if(!result.Ok)return result;
            Reply(chat,result.Message);
            completed.Add(chosen.Name);used.Add(GuestWindowExplorer.Key(chosen));
            if(request.Goal.Contains(chosen.Name,StringComparison.OrdinalIgnoreCase))return result;
        }
        return new(completed.Count>0,completed.Count>0?"Выполнены переходы · "+string.Join(" → ",completed):"Навигация завершена без нажатий.");
    }
}
