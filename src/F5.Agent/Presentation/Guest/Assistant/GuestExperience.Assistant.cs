using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using F5.Shared;

namespace F5.AgentInternal;

internal sealed partial class GuestExperience {
    bool desktopWidget=true;
    bool embeddedAssistant;
    Window? AssistantOwner=>embeddedAssistant?
        (IsAssistantVisible&&VisibleAssistant!=null?TopLevel.GetTopLevel(VisibleAssistant) as Window:null):widget;
    bool AssistantActive=>embeddedAssistant?IsAssistantActive:widget?.IsActive==true;

    // Keep only this guest's visible conversation in memory, never pending approvals.
    ChatLine[]? transcript;
    string? draftQuestion;
    void StowChat(){
        if(history==null)return;
        if(GuestSignedIn&&GuestEntryAvailable){
            transcript=history.Snapshot();
            draftQuestion=question?.Text;
        }
        history.Clear();
        if(question!=null)question.Text="";
        question=null;history=null;
        pause=ask=confirmAction=cancelAction=null;
        workerPicker=null;
        progress=null;
        status=tariffNote=null;updateChatState=null;
    }
    void ForgetChat(){
        StowChat();
        transcript=null;draftQuestion=null;
    }

    // Both entry points share a single request, controls, confirmations and guest grant.
    // Avoid a second floating chat competing with the page or owning its consent prompts.
    Control BuildAssistantPage(Action back){
        animationEpoch++;
        chatAnimating=false;
        StowChat();
        widget?.Hide();
        ClearAction();
        embeddedAssistant=true;
        expanded=true;
        var panel=CreateChat(back);
        var page=new Border{
            HorizontalAlignment=HorizontalAlignment.Stretch,VerticalAlignment=VerticalAlignment.Stretch,
            MaxWidth=1240,Padding=new Thickness(26,18),Child=panel
        };
        page.SizeChanged+=(_,_)=>page.Padding=page.Bounds.Height<410?new Thickness(14,8):new Thickness(26,18);
        return page;
    }

    void CleanupAssistantPage(){
        if(!embeddedAssistant)return;
        embeddedAssistant=false;
        expanded=false;
        PauseGuestActions();
        StowChat();
    }

    void HideDesktopChat(){
        if(widget?.IsVisible!=true)return;
        animationEpoch++;
        chatAnimating=false;
        widget.Hide();
        if(!embeddedAssistant&&expanded){
            StowChat();
            expanded=false;
            ClearAction();
            _=Suspend();
        }
    }

    Border ChatBubble(){
        var letters=Text("ИИ",19);
        letters.FontWeight=FontWeight.Bold;
        letters.Foreground=Brush.Parse("#211931");
        letters.HorizontalAlignment=HorizontalAlignment.Center;
        letters.VerticalAlignment=VerticalAlignment.Center;
        var bubble=new Border{
            Width=64,Height=64,CornerRadius=new CornerRadius(32),Background=Violet,Focusable=true,
            BorderBrush=Brush.Parse("#DDCFFF"),BorderThickness=new Thickness(2),Child=letters
        };
        AutomationProperties.SetName(bubble,"Открыть ИИ-помощник");
        ToolTip.SetTip(bubble,"ИИ-помощник · нажмите для чата или перетащите");
        GuestFloating.Drag(widget!,bubble,p=>chatAnchor=p,click:()=>_ = AnimateChat(true),permitted:()=>!chatAnimating);
        bubble.KeyDown+=(_,e)=>{if(e.Key is Key.Enter or Key.Space){e.Handled=true;_ = AnimateChat(true);}};
        return bubble;
    }

    Control CreateChat(Action? back){
        bool floating=back==null,administrator=AdminChatOpen;
        var body=new Grid{RowDefinitions=new RowDefinitions("Auto,Auto,*,Auto,Auto,Auto,Auto")};
        var head=new Grid{ColumnDefinitions=new ColumnDefinitions("*,Auto")};
        var title=Text(administrator?"ИИ-помощник · Администратор":"ИИ-помощник",floating?19:25);
        title.FontWeight=FontWeight.SemiBold;
        var dragHeader=new Border{Background=Brushes.Transparent,Child=NeonUi.IconLabel("Помощник",title),Padding=new Thickness(0,4)};
        head.Children.Add(dragHeader);
        if(floating&&widget!=null)GuestFloating.Drag(widget,dragHeader,p=>{
            if(ChatLayout() is not {} old)return;
            var scale=GuestFloating.ScreenAt(widget,p)?.Scaling??1;
            int button=(int)Math.Ceiling(64*scale);
            chatAnchor=new PixelPoint(p.X+(old.Right?0:(int)Math.Ceiling(widget.Width*scale)-button),
                                      p.Y+(old.Down?0:(int)Math.Ceiling(widget.Height*scale)-button));
        },permitted:()=>!chatAnimating&&!working);
        var close=Btn(floating?"−":"Назад",back??(()=>_ = AnimateChat(false)));
        AutomationProperties.SetName(close,floating?"Свернуть чат":"Назад");
        Grid.SetColumn(close,1);head.Children.Add(close);body.Children.Add(head);
        status=Text(InitialChatStatus(),13);
        var currentStatus=status;
        var info=new Grid{Children={currentStatus}};
        var activity=Text("",13);
        activity.Foreground=NeonUi.Cyan;
        info.Children.Add(activity);
        info.VerticalAlignment=VerticalAlignment.Center;
        status.Foreground=Violet;
        Grid.SetRow(info,1);body.Children.Add(info);
        var log=new ChatLog(floating);
        history=log;
        if(administrator)log.Add(AdminGreeting());
        else if(transcript!=null){
            foreach(var line in transcript)log.Add(line.Body,line.Mine);
        }else log.Add(GuestPrompt.Greeting+" Не присылайте личные данные."+
            (lastUiResult!=null&&DateTimeOffset.UtcNow-lastUiResultAt<TimeSpan.FromMinutes(1)?"\n\nПоследнее действие · "+lastUiResult:""));
        var conversation=new Grid{Children={log.Scroll}};
        Grid.SetRow(conversation,2);body.Children.Add(conversation);
        var compose=new Grid{ColumnDefinitions=new ColumnDefinitions("*,Auto")};
        var input=new TextBox{Watermark="Напишите вопрос…",MaxLength=profile.QuestionChars,MinHeight=42,
            CornerRadius=new CornerRadius(9),VerticalContentAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,6,0)};
        input.Background=NeonUi.Raised;input.Foreground=NeonUi.Ink;
        input.Padding=new(12,8);input.BorderThickness=new(0);
        AutomationProperties.SetName(input,"Вопрос помощнику");
        if(draftQuestion is {Length:>0} draft){
            input.Text=draft[..Math.Min(draft.Length,profile.QuestionChars)];
            input.CaretIndex=input.Text.Length;
        }
        transcript=null;draftQuestion=null;
        question=input;
        input.KeyDown+=(_,e)=>{if(e.Key==Key.Enter){e.Handled=true;_ = Ask();}};
        input.TextChanged+=(_,_)=>UpdateButtons();
        compose.Children.Add(input);
        ask=Btn(!administrator&&poolEnabled?"В пул клуба":"Отправить",()=>_ = Ask());ask.Background=Violet;ask.Foreground=Bg;
        if(!floating){ask.Margin=new(0);ask.BorderThickness=new(0);}
        var sendButton=ask;
        ask.MinHeight=42;Grid.SetColumn(ask,1);compose.Children.Add(ask);
        Grid.SetRow(compose,3);body.Children.Add(compose);
        var actions=new WrapPanel{Orientation=Orientation.Horizontal};
        pause=Btn("",()=>{if(ReferenceEquals(history,log)&&ChatAvailable&&expanded)_ = Toggle();});
        pause.Margin=new(0);
        pause.Padding=new(8,5);
        pause.FontSize=13;

        confirmAction=Btn("Подтвердить",()=>{
            if(!ReferenceEquals(history,log))return;
            if(workerApproval is {} step){
                if(ReferenceEquals(explorationConsent,step.Consent)&&workerPicker is {IsVisible:true} picker)
                    step.Confirm(picker.SelectedIndex);
                return;
            }
            if(explorationConsent!=null)explorationConsent.TrySetResult(true);
            else if(displayConsent!=null)displayConsent.TrySetResult(true);
            else _ = RunAction();
        });
        cancelAction=Btn("Отмена",()=>{
            if(!ReferenceEquals(history,log))return;
            if(explorationConsent!=null)explorationConsent.TrySetResult(false);
            else if(displayConsent!=null)displayConsent.TrySetResult(false);
            else if(pendingAction!=null){ClearAction();log.Add("Действие отменено.");}
        });
        confirmAction.Background=NeonUi.Selected();
        confirmAction.Foreground=Violet;
        actions.Children.Add(BuildWorkerPicker());
        actions.Children.Add(confirmAction);actions.Children.Add(cancelAction);
        var shortcuts=BuildShortcuts(input,log,administrator,body,conversation,confirmAction);
        var power=pause;
        var help=Text(PauseHint,12);
        help.Foreground=NeonUi.Muted;help.TextAlignment=TextAlignment.Right;
        help.VerticalAlignment=VerticalAlignment.Center;help.MaxWidth=380;help.HorizontalAlignment=HorizontalAlignment.Right;
        var approvalButton=confirmAction;
        var tools=new Grid{ColumnDefinitions=new("Auto,*,Auto"),ColumnSpacing=10,Children={shortcuts,help,power}};
        Grid.SetColumn(help,1);
        updateChatState=decision=>{
            activity.Text=!enabled?"Помощник отключён в клубе":unloading?"Освобождаем память для игры…":
                decision?"Проверьте действие и подтвердите или отмените его":
                preparing?"Готовим помощника…":working&&!poolEnabled?"Обрабатываем запрос…":"";
            activity.IsVisible=activity.Text.Length>0;
            currentStatus.IsVisible=!activity.IsVisible;
            var hint=manualPaused?"Включите помощника, чтобы снова задавать вопросы.":PauseHint;
            help.Text=hint;
            ToolTip.SetTip(power,hint);
            AutomationProperties.SetHelpText(power,hint);
            help.IsVisible=body.Bounds.Width>=715&&body.Bounds.Height>=310&&!decision&&!unloading;
            shortcuts.IsEnabled=enabled&&!unloading&&!manualPaused&&!working&&!preparing;
            compose.IsVisible=!(decision&&body.Bounds.Height<310);
            tools.IsVisible=!(decision&&body.Bounds.Height<310);
        };
        Grid.SetColumn(power,2);
        var footer=new Grid{RowDefinitions=new("Auto,Auto"),Children={actions,tools},Margin=new(0,6,0,0)};

        Grid.SetRow(tools,1);
        Grid.SetRow(footer,4);body.Children.Add(footer);
        var note=Text(administrator?"После перехода в другое окно для возврата к управлению потребуется PIN.":TariffText(),12);
        if(!administrator)tariffNote=note;
        note.Foreground=Brush.Parse("#ADAFC2");
        Grid.SetRow(note,5);body.Children.Add(note);
        body.SizeChanged+=(_,_)=>{
            bool compact=body.Bounds.Height<365;
            title.FontSize=compact||floating?19:25;
            note.IsVisible=!compact;
            var tiny=body.Bounds.Height<265;
            dragHeader.IsVisible=!tiny||administrator;
            if(!administrator){
                if(tiny&&info.Parent==body){body.Children.Remove(info);head.Children.Add(info);Grid.SetRow(info,0);}
                else if(!tiny&&info.Parent==head){head.Children.Remove(info);body.Children.Add(info);Grid.SetRow(info,1);}
            }
            conversation.Margin=compact?new Thickness(0,4):new Thickness(0,14,0,10);
            var small=body.Bounds.Width<455;
            shortcuts.FontSize=small?12:14;
            shortcuts.Padding=new(small?7:12,6);
            power.FontSize=small?12:13;
            input.MinHeight=tiny?33:42;
            input.Padding=tiny?new(8,4):new(12,8);
            sendButton.MinHeight=tiny?33:42;
            if(ReferenceEquals(history,log))updateChatState?.Invoke(approvalButton.IsVisible);
            shortcuts.Content=log.Scroll.IsVisible?(small?"Действия":"Быстрые действия"):"К чату";
        };
        progress=new ProgressBar{IsIndeterminate=true,IsVisible=working||preparing||unloading,Height=3};
        Grid.SetRow(progress,6);body.Children.Add(progress);
        Dispatcher.UIThread.Post(()=>{if(input.IsEffectivelyVisible&&ReferenceEquals(question,input))input.Focus();},DispatcherPriority.Loaded);
        UpdateButtons();
        return body;
    }
}
