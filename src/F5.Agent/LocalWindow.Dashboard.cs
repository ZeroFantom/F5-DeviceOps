using F5.Shared;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Portal=F5.AgentInternal.GuestPortalUi;

namespace F5.AgentInternal;

internal sealed partial class LocalWindow {
    readonly Dictionary<string,TextBlock> navigationTitles=new();

    StackPanel New(string name){
        var panel=new StackPanel{Spacing=15};
        if(name!="Обзор")panel.Children.Add(Portal.Text(name,25,strong:true));
        pages.Add(name,panel);
        AddNavigation(name);
        return panel;
    }

    void AddNavigation(string name){
        var item=Btn(name,()=>Go(name));
        var title=Portal.Text(name,13,Muted);
        navigationTitles.Add(name,title);
        item.Content=NeonUi.IconLabel(name==AssistantTitle?"Комнаты":name,title);
        item.Padding=new(10,9);item.Margin=new(0);item.MinHeight=42;
        item.HorizontalAlignment=HorizontalAlignment.Stretch;item.HorizontalContentAlignment=HorizontalAlignment.Left;
        item.BorderThickness=new(0);
        if(name is "Обслуживание" or "Передача файлов")
            nav.Children.Add(new Border{Height=1,Background=Line,Margin=new(8,9)});
        navigationButtons.Add(name,item);nav.Children.Add(item);
    }

    Task Go(string name){Navigate(name);return Task.CompletedTask;}

    void Navigate(string name){
        LeavePeripheralTest();
        if(name==AssistantTitle){OpenAdminAssistant();return;}
        if(currentPage==name)return;
        currentPage=name;
        foreach(var (key,item) in navigationButtons){
            var selected=key==name;
            item.Background=selected?Brush.Parse("#343046"):Brushes.Transparent;
            navigationTitles[key].Foreground=selected?Portal.Ink:Portal.Muted;
            navigationTitles[key].FontWeight=selected?FontWeight.SemiBold:FontWeight.Normal;
            AutomationProperties.SetName(item,selected?key+" · текущий раздел":key);
        }
        page.Children.Clear();page.Children.Add(pages[name]);pageScroll.Offset=default;
        if(IsVisible&&Unlocked)NeonUi.Animate(pages[name]);
        refreshBrowserModes?.Invoke();
    }

    const string AssistantTitle="ИИ-помощник";
    void OpenAdminAssistant(){
        if(!Unlocked||!IsActive)return;
        var epoch=lockEpoch;
        bool Permitted()=>epoch==lockEpoch&&PinValid&&RemoteReady&&IsVisible&&
            WindowState!=WindowState.Minimized&&!checkingPin&&!remoteJobPending&&!desktopJobPending&&
            active==null&&serviceJob==null&&!localBusy&&!testing&&!InteractionOpen&&!automationOpen;
        if(!Permitted()||guest.ActionRunning){
            stage.Text="Дождитесь завершения задания на ПК.";
            return;
        }
        void Closed(bool mayReturn){
            if(epoch!=lockEpoch||adminSession==null)return;
            if(!mayReturn||!Unlocked||!IsActive){LockAdmin();return;}
            adminBody.IsVisible=adminBody.IsEnabled=true;
            navigationButtons[AssistantTitle].Focus();
        }
        if(!guest.OpenAdminChat(Permitted,Closed)){
            stage.Text="Проверьте связь и включите ИИ-помощник для этого ПК в панели.";
            return;
        }
        adminBody.IsEnabled=adminBody.IsVisible=false;
    }

    static Border ArtBox(){
        var view=StationArt.Illustration();
        return new Border{Child=view,ClipToBounds=true,Padding=new(4),MaxWidth=370};
    }

    Control BuildPinCard(Button submitPin){
        var title=Portal.Text(Environment.MachineName,25,strong:true);
        title.MaxLines=1;title.TextTrimming=TextTrimming.CharacterEllipsis;
        var art=ArtBox();art.Height=147;
        var identity=new StackPanel{Spacing=8,VerticalAlignment=VerticalAlignment.Center,Children={
            art,Portal.Text("РАБОЧАЯ СТАНЦИЯ",11,Portal.Accent,true),title,
            Portal.Text("F5 Agent  /  "+ReleaseVersion.Current,12,Portal.Muted)}};
        var visual=new Border{Child=identity,Padding=new(28,26),Background=NeonUi.Gradient("#28233C","#191B24")};
        var controls=new StackPanel{Spacing=15,VerticalAlignment=VerticalAlignment.Center,Children={
            Portal.Text("Вход администратора",23,strong:true),pinConnection,Portal.Input("PIN-код станции",pinBox),pinHint,submitPin}};
        var form=new Border{Child=controls,Padding=new(32,34)};
        Grid.SetColumn(form,1);
        var layout=new Grid{ColumnDefinitions=new("4*,5*"),Children={visual,form}};
        var card=new Border{Background=Portal.Panel,MaxWidth=790,CornerRadius=new(19),ClipToBounds=true,BorderBrush=Line,
            BorderThickness=new(1),Margin=new(18,8),Child=layout,VerticalAlignment=VerticalAlignment.Center};
        var scroll=new ScrollViewer{Content=card,HorizontalScrollBarVisibility=Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled};
        bool? small=null;
        scroll.SizeChanged+=(_,_)=>{
            bool compact=scroll.Bounds.Width<735||scroll.Bounds.Height<335;
            if(small==compact)return;small=compact;
            visual.IsVisible=!compact;
            card.MaxWidth=compact?462:790;controls.Spacing=compact?10:15;
            form.Padding=compact?new(22,16):new(32,34);
            layout.ColumnDefinitions=new(compact?"0,*":"4*,5*");
        };
        return scroll;
    }

    Button Shortcut(string name,string hint,string color){
        var button=Btn(name,()=>Go(name));var tone=Brush.Parse(color);
        var icon=new Border{Background=Brush.Parse("#22"+color[1..]),CornerRadius=new(12),
            Width=39,Height=39,Child=NeonUi.Icon(name,tone),VerticalAlignment=VerticalAlignment.Center};
        var copy=new StackPanel{Spacing=4,VerticalAlignment=VerticalAlignment.Center,Children={
            Portal.Text(name,15,strong:true),Portal.Text(hint,12,Muted)}};
        Grid.SetColumn(copy,1);
        var arrow=Portal.Text("›",20,Muted);arrow.VerticalAlignment=VerticalAlignment.Center;Grid.SetColumn(arrow,2);
        button.Content=new Grid{ColumnDefinitions=new("Auto,*,Auto"),ColumnSpacing=12,Children={icon,copy,arrow}};
        button.Margin=new(0);button.Padding=new(16,14);button.CornerRadius=new(14);button.Background=Portal.Panel;
        button.HorizontalAlignment=HorizontalAlignment.Stretch;button.HorizontalContentAlignment=HorizontalAlignment.Stretch;
        button.VerticalAlignment=VerticalAlignment.Stretch;button.BorderBrush=Line;button.BorderThickness=new(1);
        return button;
    }

    void BuildDashboard(){
        var dashboard=New("Обзор");
        var copy=Btn("Скопировать сводку",CopyStationSummary);copy.Margin=new(0);
        var title=Portal.Text("Обзор станции",25,strong:true);title.VerticalAlignment=VerticalAlignment.Center;
        Grid.SetColumn(copy,1);dashboard.Children.Add(new Grid{ColumnDefinitions=new("*,Auto"),Children={title,copy}});
        var machine=Portal.Text(Environment.MachineName,32,strong:true);
        machine.MaxLines=1;machine.TextTrimming=TextTrimming.CharacterEllipsis;
        var connection=new StackPanel{Orientation=Orientation.Horizontal,Spacing=10,Children={
            NeonUi.Icon("Сеть",Portal.Accent),overviewConnection}};
        overviewConnection.FontSize=14;overviewConnection.FontWeight=FontWeight.SemiBold;
        var statusLine=new WrapPanel{Children={connection,overviewEndpoint}};
        overviewEndpoint.Margin=new(14,2,0,0);
        var actions=new WrapPanel{Margin=new(0,8,0,0),Children={
            Btn("Проверить устройства",async()=>{Navigate("Периферия");await OpenPeripheralHealth();},true),
            Btn("Обновить инвентарь",()=>Local("Инвентаризация",Scan))}};
        var lead=new StackPanel{Spacing=7,VerticalAlignment=VerticalAlignment.Center,Children={
            statusLine,machine,overviewLastSeen,actions}};
        var art=ArtBox();art.Height=165;Grid.SetColumn(art,1);
        var banner=new Grid{ColumnDefinitions=new("3*,2*"),ColumnSpacing=9,Children={lead,art}};
        var hero=new Border{Child=banner,CornerRadius=new(17),BorderBrush=Brush.Parse("#393348"),BorderThickness=new(1),
            Background=NeonUi.Gradient("#1E1F2A","#31274D"),Padding=new(24,16,16,14)};
        bool? slim=null;
        banner.SizeChanged+=(_,_)=>{
            bool compact=banner.Bounds.Width<620;
            if(slim==compact)return;slim=compact;art.IsVisible=!compact;
            banner.ColumnDefinitions=new(compact?"*,0":"3*,2*");machine.FontSize=compact?25:32;
        };
        dashboard.Children.Add(hero);
        dashboard.Children.Add(NeonUi.AdaptiveGrid(235,
            Shortcut("Подсветка","ПК и мышь","#C4A5FF"),Shortcut("ПО и игры","Проверка и ремонт","#71DCC4"),
            Shortcut("Обслуживание","Драйверы и система","#89BEFF")));
        overviewDevices.FontSize=15;overviewDevices.Foreground=Portal.Accent;
        var devices=NeonUi.Section("Устройства",new StackPanel{Spacing=10,Children={
            new WrapPanel{Children={overviewDevices,overviewDeviceNote}},overviewPeripheralRows,
            Btn("Открыть периферию",()=>Go("Периферия"))}},"Периферия");
        overviewDeviceNote.Margin=new(10,2,0,0);
        var legend=new WrapPanel{Children={Portal.Text("ЦП",12,Violet,true),Portal.Text("    GPU",12,NeonUi.Cyan,true),
            Portal.Text("    Последние 5 минут",12,Muted)}};
        var waiting=Portal.Text("График загрузки процессора и видеокарты появится после первых замеров в игре.",13,Muted);
        var empty=new Border{Child=waiting,Padding=new(16),Background=Portal.Field,CornerRadius=new(10)};
        legend.IsVisible=usageChart.IsVisible;
        usageChart.PropertyChanged+=(_,e)=>{
            if(e.Property==IsVisibleProperty){
                legend.IsVisible=usageChart.IsVisible;empty.IsVisible=!usageChart.IsVisible;
            }
        };
        usageChart.Height=104;
        var usage=NeonUi.Section("Игры и лаунчеры",new StackPanel{Spacing=10,Children={
            usageLabel,empty,usageChart,legend,Btn("Открыть процессы",()=>Go("Процессы"))}},"Процессы");
        dashboard.Children.Add(NeonUi.AdaptiveGrid(345,devices,usage));
        overviewPin.FontSize=13;overviewActivity.FontSize=16;
        dashboard.Children.Add(NeonUi.Section("Состояние",new StackPanel{Spacing=8,Children={
            overviewActivity,detail,new WrapPanel{Children={
                Portal.Text("PIN   ",13,Muted),overviewPin,Portal.Text("     Agent "+ReleaseVersion.Current,13,Muted)}},
            Btn("Открыть журнал",()=>Go("Журнал"))}},"Журнал"));
    }
}
