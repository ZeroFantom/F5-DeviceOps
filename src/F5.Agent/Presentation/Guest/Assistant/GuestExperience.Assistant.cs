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

    // Avalonia 11 can repeatedly measure a completely empty paragraph inside a
    // wrapping text control. Supply one space on blank lines only in the view.
    sealed class ChatLog(SelectableTextBlock view) {
        string text="";
        public string Text {
            get=>text;
            set{
                text=value;
                view.Text=DisplayText(text);
            }
        }
        internal static string DisplayText(string text)=>text.Length==0?"":
            string.Join("\n",text.ReplaceLineEndings("\n").Split('\n').Select(line=>line.Length==0?" ":line));
    }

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
        question=null;history=null;
        pause=ask=confirmAction=cancelAction=null;
        workerPicker=null;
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
        var page=new Border{
            HorizontalAlignment=HorizontalAlignment.Stretch,VerticalAlignment=VerticalAlignment.Stretch,
            MaxWidth=900,Padding=new Thickness(26,18),Child=panel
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
        var messageView=new SelectableTextBlock{
            TextWrapping=TextWrapping.Wrap,FontSize=floating?14:16,Focusable=true,Foreground=NeonUi.Ink
        };
        var log=new ChatLog(messageView){
            Text=administrator?AdminGreeting():transcript??GuestPrompt.Greeting+" Не присылайте личные данные."+
                (lastUiResult!=null&&DateTimeOffset.UtcNow-lastUiResultAt<TimeSpan.FromMinutes(1)?"\n\nПоследнее действие · "+lastUiResult:"")
        };
        history=log;
        AutomationProperties.SetName(messageView,"Ответы помощника");
        var scroller=new ScrollViewer{
            Content=messageView,HorizontalScrollBarVisibility=Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility=Avalonia.Controls.Primitives.ScrollBarVisibility.Auto
        };
        var conversation=new Border{Child=scroller,Padding=new Thickness(floating?12:20),Margin=new Thickness(0,14,0,10),
            CornerRadius=new CornerRadius(12),Background=Brush.Parse("#191D27")};
        void ScrollToLatest()=>Dispatcher.UIThread.Post(()=>{
            if(ReferenceEquals(history,log)&&messageView.IsEffectivelyVisible)scroller.ScrollToEnd();
        },DispatcherPriority.Loaded);
        if(transcript!=null)messageView.Loaded+=(_,_)=>ScrollToLatest();
        messageView.PropertyChanged+=(_,e)=>{if(e.Property==TextBlock.TextProperty)ScrollToLatest();};
        Grid.SetRow(conversation,2);body.Children.Add(conversation);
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
        ask=Btn(!administrator&&poolEnabled?"В пул клуба":"Отправить",()=>_ = Ask());ask.Background=Violet;ask.Foreground=Bg;
        ask.MinHeight=42;Grid.SetColumn(ask,1);compose.Children.Add(ask);
        Grid.SetRow(compose,3);body.Children.Add(compose);
        var actions=new WrapPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,6,0,0)};
        pause=Btn(manualPaused?"Включить чат":"Пауза",()=>_ = Toggle());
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
            else ClearAction();
        });
        actions.Children.Add(BuildWorkerPicker());
        actions.Children.Add(confirmAction);actions.Children.Add(cancelAction);
        actions.Children.Add(pause);
        var quick=new ComboBox{PlaceholderText="Быстрые действия",MinWidth=152,MaxWidth=235,HorizontalAlignment=HorizontalAlignment.Left};
        AutomationProperties.SetName(quick,"Быстрые действия");
        void Fill(string query,bool submit=false){
            input.Text=query;input.CaretIndex=query.Length;input.Focus();
            if(submit)_ = Ask();
        }
        (string Name,Action Run)[] examples=[
            ("Возможности ИИ",()=>Fill("Возможности AI",true)),
            ("Библиотека Steam",()=>Fill("В Steam открой библиотеку")),
            ("Поиск в интернете",()=>Fill("Найди в интернете поддержку Steam")),
            ("Окно звука",()=>Fill("Изучи окно звука"))
        ];
        (string Name,Action Run)[] options=administrator?examples:[
            ..examples,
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
            if(ChatAvailable&&expanded&&ReferenceEquals(question,input))options[index].Run();
        };
        var confirmation=confirmAction;
        confirmation.PropertyChanged+=(_,e)=>{if(e.Property==Control.IsVisibleProperty)quick.IsVisible=!confirmation.IsVisible;};
        actions.Children.Add(quick);
        Grid.SetRow(actions,4);body.Children.Add(actions);
        var note=Text(administrator?"После перехода в другое окно для возврата к управлению потребуется PIN.":TariffText(),12);
        if(!administrator)tariffNote=note;
        note.Foreground=Brush.Parse("#ADAFC2");
        Grid.SetRow(note,5);body.Children.Add(note);
        body.SizeChanged+=(_,_)=>{
            bool compact=body.Bounds.Height<365;
            title.FontSize=compact||floating?19:25;
            note.IsVisible=!compact;
            conversation.Margin=compact?new Thickness(0,4):new Thickness(0,14,0,10);
            conversation.Padding=new Thickness(compact?8:floating?12:20);
            messageView.FontSize=compact||floating?14:16;
        };
        progress=new ProgressBar{IsIndeterminate=true,IsVisible=working||preparing||unloading,Height=3};
        Grid.SetRow(progress,6);body.Children.Add(progress);
        Dispatcher.UIThread.Post(()=>{if(input.IsEffectivelyVisible&&ReferenceEquals(question,input))input.Focus();},DispatcherPriority.Loaded);
        UpdateButtons();
        return body;
    }
}
