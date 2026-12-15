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
        (IsAssistantVisible&&assistantPage!=null?TopLevel.GetTopLevel(assistantPage) as Window:null):widget;
    bool AssistantActive=>embeddedAssistant?IsAssistantActive:widget?.IsActive==true;

    // Keep only this guest's visible conversation in memory, never pending approvals.
    string? transcript,draftQuestion;
    void StowChat(){
        if(history==null)return;
        if(GuestSignedIn&&GuestEntryAvailable){
            var text=history.Text??"";
            transcript=text.Length>8000?text[^8000..]:text;
            draftQuestion=question?.Text;
        }
        history.Text="";
        if(question!=null)question.Text="";
        question=history=null;
        pause=ask=confirmAction=cancelAction=null;
        progress=null;
        status=tariffNote=null;
    }
    void ForgetChat(){
        StowChat();
        transcript=draftQuestion=null;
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
        return new Border{
            HorizontalAlignment=HorizontalAlignment.Stretch,VerticalAlignment=VerticalAlignment.Stretch,
            MaxWidth=900,Padding=new Thickness(26,18),Child=panel
        };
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
        bool floating=back==null;
        var body=new Grid{RowDefinitions=new RowDefinitions("Auto,Auto,*,Auto,Auto,Auto,Auto")};
        var head=new Grid{ColumnDefinitions=new ColumnDefinitions("*,Auto")};
        var title=Text("ИИ-помощник",floating?19:25);
        title.FontWeight=FontWeight.SemiBold;
        var dragHeader=new Border{Background=Brushes.Transparent,Child=title,Padding=new Thickness(0,4)};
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
        status=Text(manualPaused?"Помощник на паузе":preparing?"Готовим модель…":"Можно задать вопрос",13);
        status.Foreground=Violet;
        Grid.SetRow(status,1);body.Children.Add(status);
        var log=new TextBox{
            IsReadOnly=true,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,FontSize=floating?14:16,
            Text=transcript??GuestPrompt.Greeting+" Не присылайте личные данные."+
                (lastUiResult!=null&&DateTimeOffset.UtcNow-lastUiResultAt<TimeSpan.FromMinutes(1)?"\n\nПоследнее действие · "+lastUiResult:""),
            Padding=new Thickness(floating?12:20),Margin=new Thickness(0,14,0,10),CornerRadius=new CornerRadius(12),
            BorderThickness=new Thickness(0),Background=Brush.Parse("#191D27"),VerticalAlignment=VerticalAlignment.Stretch
        };
        history=log;
        log.TextChanged+=(_,_)=>log.CaretIndex=log.Text?.Length??0;
        AutomationProperties.SetName(log,"Ответы помощника");
        Grid.SetRow(log,2);body.Children.Add(log);
        var compose=new Grid{ColumnDefinitions=new ColumnDefinitions("*,Auto")};
        var input=new TextBox{Watermark="Напишите вопрос…",MaxLength=profile.QuestionChars,MinHeight=42,
            CornerRadius=new CornerRadius(9),VerticalContentAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,6,0)};
        AutomationProperties.SetName(input,"Вопрос помощнику");
        if(draftQuestion is {Length:>0} draft){
            input.Text=draft[..Math.Min(draft.Length,profile.QuestionChars)];
            input.CaretIndex=input.Text.Length;
        }
        transcript=draftQuestion=null;
        question=input;
        input.KeyDown+=(_,e)=>{if(e.Key==Key.Enter){e.Handled=true;_ = Ask();}};
        input.TextChanged+=(_,_)=>UpdateButtons();
        compose.Children.Add(input);
        ask=Btn(poolEnabled?"В пул клуба":"Отправить",()=>_ = Ask());ask.Background=Violet;ask.Foreground=Bg;
        ask.MinHeight=42;Grid.SetColumn(ask,1);compose.Children.Add(ask);
        Grid.SetRow(compose,3);body.Children.Add(compose);
        var actions=new WrapPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,6,0,0)};
        pause=Btn(manualPaused?"Включить чат":"Пауза",()=>_ = Toggle());
        confirmAction=Btn("Подтвердить",()=>{
            if(explorationConsent!=null)explorationConsent.TrySetResult(true);
            else if(displayConsent!=null)displayConsent.TrySetResult(true);
            else _ = RunAction();
        });
        cancelAction=Btn("Отмена",()=>{
            if(explorationConsent!=null)explorationConsent.TrySetResult(false);
            else if(displayConsent!=null)displayConsent.TrySetResult(false);
            else ClearAction();
        });
        actions.Children.Add(confirmAction);actions.Children.Add(cancelAction);
        actions.Children.Add(pause);
        var quick=new ComboBox{PlaceholderText="Быстрые действия",MinWidth=152,MaxWidth=235,HorizontalAlignment=HorizontalAlignment.Left};
        AutomationProperties.SetName(quick,"Быстрые действия");
        void Fill(string query,bool submit=false){
            input.Text=query;input.CaretIndex=query.Length;input.Focus();
            if(submit)_ = Ask();
        }
        (string Name,Action Run)[] options=[
            ("Позвать администратора",()=>Fill("Позови администратора",true)),
            ("Таймер",()=>Fill("Поставь таймер на ")),
            ("Играть вместе",()=>{Fill("Приглашения",true);log.Text+="\n\n"+GameHelp;}),
            ("Сценарии помощи",()=>Fill("Сценарии помощи",true)),
            ("Мой тариф",()=>Fill("Тарифы",true)),("Бонусы",()=>{Fill("Бонусы: ");log.Text+="\n\n"+GuestBonusCalculator.Help;}),
            ("Предложить идею",()=>Fill("Идея: ")),("Discord / YouTube",()=>Fill("Включи Zapret",true)),
            ("Мой профиль",OpenGuestAccount),("Game Hub",()=>{if(AssistantOwner is {} owner)_ = OpenGameHub(owner);}),
            ("Правила F5",()=>Open(GuestSources.Rules)),("LANGAME",()=>Open(GuestSources.Langame)),
            ("Режим администратора",()=>OpenAdministrator?.Invoke())
        ];
        quick.ItemsSource=options.Select(x=>x.Name).ToArray();
        quick.SelectionChanged+=(_,_)=>{
            int index=quick.SelectedIndex;
            if(index<0||index>=options.Length)return;
            quick.SelectedIndex=-1;
            if(LanAvailable&&expanded&&ReferenceEquals(question,input))options[index].Run();
        };
        actions.Children.Add(quick);
        Grid.SetRow(actions,4);body.Children.Add(actions);
        tariffNote=Text(TariffText(),12);tariffNote.Foreground=Brush.Parse("#ADAFC2");
        Grid.SetRow(tariffNote,5);body.Children.Add(tariffNote);
        progress=new ProgressBar{IsIndeterminate=true,IsVisible=working||preparing||unloading,Height=3};
        Grid.SetRow(progress,6);body.Children.Add(progress);
        Dispatcher.UIThread.Post(()=>{if(input.IsEffectivelyVisible&&ReferenceEquals(question,input))input.Focus();},DispatcherPriority.Loaded);
        UpdateButtons();
        return body;
    }
}
