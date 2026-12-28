using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using F5.Shared;
using DisplayMode=F5.AgentInternal.GuestDisplayPreview.Mode;

namespace F5.AgentInternal;

/// <summary>Разделяет измеренные значения и черновик профиля. Выбор варианта ничего не записывает в Windows.</summary>
internal sealed partial class GuestGameHubWindow
{
    readonly TextBlock activeSummary=Label("Читаем параметры…"),draftSummary=Label("");
    readonly TextBlock displayReason=Label("",13),pointerReason=Label("",13);
    readonly TextBlock confirmationTitle=Label("",17);
    readonly StackPanel screenChoices=new(){Spacing=5};
    readonly List<(Button Item,int Speed)> mouseChoices=[];
    bool readingMouse;
    int readingsRevision;

    static Border Comparison(string title,TextBlock details)
    {
        var heading=GuestPortalUi.Text(title,14,GuestPortalUi.Accent,true);
        return PreferenceCard(new StackPanel{Spacing=5,Children={heading,details}});
    }

    static Button ChoiceButton(string label,string name,Action select)
    {
        var b=Btn(name,select);b.Content=GuestPortalUi.Text(label,13,strong:true);
        b.HorizontalAlignment=HorizontalAlignment.Stretch;
        b.MinHeight=34;b.Margin=new(0);b.Padding=new(7,5);
        return b;
    }

    Control PointerChoices()
    {
        var options=new WrapPanel();
        foreach(var (label,speed) in new[]{("Точно",6),("Баланс",10),("Быстро",14)})
        {
            var text=label+" · "+speed;
            var button=ChoiceButton(text,"Указатель · "+text,()=>{
                pointer.Text=speed.ToString(System.Globalization.CultureInfo.InvariantCulture);
                Update();
            });
            button.Margin=new(0,0,6,5);
            options.Children.Add(button);
            mouseChoices.Add((button,speed));
        }
        return options;
    }

    /// <summary>Выбирает до трёх различных вариантов только из поддерживаемых драйвером режимов.</summary>
    static ModeChoice[] Suggestions(ModeChoice[] modes)
    {
        var available=modes.Where(m=>GuestDisplayPreview.Valid(m.Width,m.Height,m.Hz)&&m.Hz>0&&m.Width>0).Distinct().ToList();
        List<ModeChoice> result=[];
        void Take(Func<ModeChoice,long> rank)
        {
            var option=available.OrderBy(rank).ThenByDescending(m=>m.Hz).FirstOrDefault();
            if(option==null)return;
            result.Add(option);available.Remove(option);
        }
        Take(m=>-(long)m.Width*m.Height);
        Take(m=>Math.Abs(m.Width-1920)+Math.Abs(m.Height-1080));
        Take(m=>-(long)m.Hz*100_000_000-(long)m.Width*m.Height);
        return [..result];
    }

    void MarkChoices()
    {
        void Mark(Button button,bool selected)
        {
            button.Background=selected?GuestPortalUi.Accent:GuestPortalUi.Field;
            if(button.Content is TextBlock title)title.Foreground=selected?GuestPortalUi.Background:GuestPortalUi.Ink;
            AutomationProperties.SetHelpText(button,selected?"Выбрано в профиле":"Выбрать для пробы");
        }
        foreach(var (button,speed) in mouseChoices)Mark(button,pointer.Text==speed.ToString());
        foreach(var button in screenChoices.Children.OfType<Button>())
            if(button.Tag is ModeChoice m)Mark(button,width.Text==m.Width.ToString()&&height.Text==m.Height.ToString()&&hz.Text==m.Hz.ToString());
    }

    void RenderReadings(ModeChoice? current,ModeChoice[] modes,int? speed)
    {
        var previous=mode.SelectedItem as ModeChoice;
        mode.ItemsSource=modes;
        if(previous!=null&&modes.Contains(previous)&&width.Text==previous.Width.ToString()&&height.Text==previous.Height.ToString()&&hz.Text==previous.Hz.ToString())
            mode.SelectedItem=previous;
        screenChoices.Children.Clear();
        foreach(var choice in Suggestions(modes))
        {
            var button=ChoiceButton(choice.ToString(),"Экран · "+choice,()=>{
                mode.SelectedItem=choice;SetMode(choice);
            });
            button.Tag=choice;
            screenChoices.Children.Add(button);
        }
        screen.Text=modes.Length==0?"Режимы не подтверждены. Для пробы нужен один физический монитор.":
            "Другие варианты доступны в подробных настройках.";
        activeSummary.Text=(current?.ToString()??"Экран не проверен")+"\n"+
            (speed.HasValue?$"Указатель Windows · {speed}/20":"Скорость указателя не подтверждена");
        MarkChoices();
    }

    void SetMode(ModeChoice m)
    {
        width.Text=m.Width.ToString();height.Text=m.Height.ToString();hz.Text=m.Hz.ToString();
        Update();
    }

    async Task ReadActual()
    {
        int request=++readingsRevision;
        bool readPointer=readingMouse;
        static ModeChoice Map(DisplayMode m)=>new(m.Width,m.Height,m.Hz);
        try
        {
            var snapshot=await Task.Run(()=>(
                Current:global::DisplayInventory.CurrentGuestMode(),
                Modes:OperatingSystem.IsWindows()?global::DisplayInventory.SupportedGuestModes():[],
                Pointer:readPointer?GuestMouseTuning.Read()?.Speed:null));
            if(!lifetime.IsCancellationRequested&&request==readingsRevision)
                RenderReadings(snapshot.Current==null?null:Map(snapshot.Current),snapshot.Modes.Select(Map).ToArray(),snapshot.Pointer);
        }
        catch(Exception ex) when(ex is not OutOfMemoryException)
        {
            if(!lifetime.IsCancellationRequested&&request==readingsRevision)RenderReadings(null,[],null);
        }
    }

    void PermissionHints(bool automation,bool display,bool peripheral)
    {
        void Explain(TextBlock text,List<Button> group,string missing)
        {
            text.IsVisible=group.Any(b=>!b.IsEnabled);
            text.Text=text.IsVisible?(automation?missing:"Клуб отключил управление Windows. Можно изменить предпочтения профиля."):"";
            foreach(var button in group)AutomationProperties.SetHelpText(button,text.Text);
        }
        Explain(displayReason,displayButtons,"Клуб запретил изменение режима экрана. Выбор сохранится только в черновике.");
        Explain(pointerReason,mouseButtons,"Клуб запретил настройку указателя Windows. Можно изменить предпочтения.");
        if(readingMouse==(automation&&peripheral))return;
        readingMouse=automation&&peripheral;
        if(TopLevel.GetTopLevel(this)!=null)_=ReadActual();
    }
}
