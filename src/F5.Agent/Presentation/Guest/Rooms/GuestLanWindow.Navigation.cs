using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using F5.Shared;

namespace F5.AgentInternal;

internal sealed partial class GuestLanWindow {
    static readonly IBrush CanvasColor=NeonUi.Canvas,Surface=NeonUi.Surface,Raised=Brush.Parse("#262932"),
        Active=Brush.Parse("#322C46"),Accent=NeonUi.Violet,Ink=NeonUi.Ink,Muted=NeonUi.Muted;
    const int Home=0,Rooms=1,Create=2,Hosting=3,Chat=4,Friends=5;
    sealed class Page {
        public required string Header,Icon,Title;
        public required Control Content;
        public Button Item=null!;
    }
    readonly Page[] pages;
    int current=-1;
    readonly ScrollViewer viewport=new(){HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,VerticalContentAlignment=VerticalAlignment.Stretch};
    readonly TextBlock pageTitle=Heading("",28),guestIdentity=Heading("",15),initial=Heading("",15);
    readonly StackPanel menu=new(){Spacing=5};
    readonly List<TextBlock> menuCaptions=[];
    static TextBlock Label(string s,int size=14)=>new(){Text=s,FontSize=size,Foreground=Ink,FontWeight=FontWeight.Normal,TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center};
    static TextBlock Hint(string s,int size=13){var t=Label(s,size);t.Foreground=Muted;return t;}
    static TextBlock Heading(string s,int size=18){var t=Label(s,size);t.FontWeight=FontWeight.SemiBold;return t;}
    static Border Card(Control c)=>new(){Child=c,Background=Surface,Padding=new Thickness(18),CornerRadius=new CornerRadius(12)};
    static StackPanel Stack(double gap,params Control[] children){
        var stack=new StackPanel{Spacing=gap};
        foreach(var c in children)stack.Children.Add(c);
        return stack;
    }
    static Grid Row(string widths,params Control[] children){
        var row=new Grid{ColumnDefinitions=new ColumnDefinitions(widths),ColumnSpacing=12};
        for(int i=0;i<children.Length;i++){Grid.SetColumn(children[i],i);row.Children.Add(children[i]);}
        return row;
    }
    static WrapPanel Actions(params Button[] buttons){
        var group=new WrapPanel{Margin=new Thickness(0,0,-8,-8)};
        foreach(var b in buttons){b.Margin=new Thickness(0,0,8,8);group.Children.Add(b);}
        return group;
    }
    static Button ActionStyle(string title,bool primary=false){
        var b=new Button{Theme=AgentButtonTheme.Shared,Content=new TextBlock{Text=title,TextWrapping=TextWrapping.Wrap},Foreground=primary?CanvasColor:Ink,
            BorderThickness=new Thickness(0),Background=primary?Accent:Raised,CornerRadius=new CornerRadius(9),
            MinHeight=38,Padding=new Thickness(15,9),FontSize=14,FontWeight=FontWeight.SemiBold,
            VerticalContentAlignment=VerticalAlignment.Center,HorizontalContentAlignment=HorizontalAlignment.Center};
        AutomationProperties.SetName(b,title);
        return b;
    }
    // Navigation remains available during the lobby poll. Only service actions use the busy gate.
    Button Local(string title,Action run,bool primary=false){
        var b=ActionStyle(title,primary);
        b.Click+=(_,_)=>{if(!closed)run();};
        return b;
    }
    static Control Symbol(string name,IBrush color,double size=19){
        var path=name switch{
            "ai"=>"M10 3 Q11 12 20 13 Q11 14 10 23 Q9 14 1 13 Q9 12 10 3 Z M19 1 V8 M15.5 4.5 H22.5",
            "next"=>"M9 5 L16 12 9 19",
            "plus"=>"M4 12 H20 M12 4 V20",
            "browse"=>"M3 3 H10 V10 H3 Z M14 3 H21 V10 H14 Z M3 14 H10 V21 H3 Z M14 14 H21 V21 H14 Z",
            "host"=>"M3 5 H21 V17 H3 Z M12 17 V21 M7 21 H17 M9 11 H15 M12 8 V14",
            "mail"=>"M2 5 H22 V19 H2 Z M2 6 L12 13 22 6",
            _=>null};
        if(path==null){var icon=NeonUi.Icon(name,color);icon.Height=icon.Width=size;return icon;}
        return new Avalonia.Controls.Shapes.Path{Data=Geometry.Parse(path),Stroke=color,StrokeThickness=1.6,Stretch=Stretch.Uniform,
            Width=size,Height=size,VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center,IsHitTestVisible=false};
    }
    Button MenuItem(string title,string icon,Action? run=null){
        var caption=Hint(title,16);
        menuCaptions.Add(caption);
        var b=run==null?ActionStyle(title):Local(title,run);
        b.Content=new StackPanel{Orientation=Orientation.Horizontal,Spacing=14,Children={Symbol(icon,Muted),caption}};
        b.Padding=new Thickness(13,10);b.MinHeight=44;b.HorizontalAlignment=HorizontalAlignment.Stretch;
        b.HorizontalContentAlignment=HorizontalAlignment.Left;b.Background=Brushes.Transparent;
        ToolTip.SetTip(b,title);
        return b;
    }
    void FitChat()=>viewport.VerticalScrollBarVisibility=current==Chat&&chatPanel.IsVisible?
        ScrollBarVisibility.Disabled:ScrollBarVisibility.Auto;
    internal void ShowCatalog()=>Navigate(Rooms);
    void Navigate(int index){
        if(closed||current==index)return;
        current=index;
        for(int i=0;i<pages.Length;i++){
            var item=pages[i].Item;
            item.Background=i==index?Active:Brushes.Transparent;
            var parts=(StackPanel)item.Content!;
            ((TextBlock)parts.Children[1]).Foreground=i==index?Accent:Muted;
            ((TextBlock)parts.Children[1]).FontWeight=i==index?FontWeight.SemiBold:FontWeight.Normal;
            if(parts.Children[0] is Avalonia.Controls.Shapes.Path glyph)glyph.Stroke=i==index?Accent:Muted;
            AutomationProperties.SetHelpText(item,i==index?"Текущий раздел":"");
        }
        pageTitle.Text=pages[index].Title;
        status.Text="";
        FitChat();viewport.Content=pages[index].Content;
        viewport.ScrollToHome();
        if(index is Chat or Friends && !busy)_=RefreshLive();
    }
    void UpdateIdentity(){
        var nick=accountLabel?.Invoke()?.Split(" · ")[0].Trim();
        if(string.IsNullOrEmpty(nick))nick="Гость";
        guestIdentity.Text=nick;
        initial.Text=System.Globalization.StringInfo.GetNextTextElement(nick).ToUpperInvariant();
    }
    Control BuildShell(Action? openProfile,Func<Window,Task>? openHub,Action? openAssistant,Func<Window,Task>? openSettings){
        for(int i=0;i<pages.Length;i++){
            var key=i;var page=pages[i];
            page.Item=MenuItem(page.Header,page.Icon,()=>Navigate(key));menu.Children.Add(page.Item);
        }
        if(openAssistant!=null)menu.Children.Add(MenuItem("ИИ-помощник","ai",openAssistant));
        void Tool(string title,string icon,Func<Window,Task> open){
            var studio=MenuItem(title,icon);
            studio.Click+=async(_,_)=>{
                if(closed||!allowed()||TopLevel.GetTopLevel(this) is not Window owner)return;
                studio.IsEnabled=false;
                try{await open(owner);}catch{status.Text="Не удалось открыть раздел «"+title+"».";}finally{studio.IsEnabled=true;}
            };
            menu.Children.Add(studio);
        }
        if(openHub!=null)Tool("Game Hub","Игры",openHub);
        if(openSettings!=null)Tool("Настройки","Настройки",openSettings);
        var side=new Grid{RowDefinitions=new RowDefinitions("*,Auto"),Margin=new Thickness(10,12)};
        side.Children.Add(new ScrollViewer{Content=menu,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled});
        connection.Margin=new Thickness(13,8);connection.FontSize=13;
        Grid.SetRow(connection,1);side.Children.Add(connection);

        UpdateIdentity();
        initial.Foreground=CanvasColor;initial.HorizontalAlignment=HorizontalAlignment.Center;
        var avatar=new Border{Width=34,Height=34,Background=Accent,CornerRadius=new CornerRadius(17),Child=initial};
        guestIdentity.MaxWidth=180;guestIdentity.TextWrapping=TextWrapping.NoWrap;guestIdentity.TextTrimming=TextTrimming.CharacterEllipsis;
        var profile=Local("Мой профиль",()=>openProfile?.Invoke());
        profile.Background=Brushes.Transparent;profile.Padding=new Thickness(6,4);
        profile.Content=new StackPanel{Orientation=Orientation.Horizontal,Spacing=10,Children={avatar,guestIdentity,Symbol("next",Muted,12)}};
        ToolTip.SetTip(profile,"Мой профиль");
        var header=Row("*,Auto",pageTitle,profile);

        var body=new Grid{RowDefinitions=new RowDefinitions("Auto,*,Auto"),MaxWidth=1280,HorizontalAlignment=HorizontalAlignment.Stretch};
        body.Children.Add(header);Grid.SetRow(viewport,1);body.Children.Add(viewport);
        status.Margin=new Thickness(0,10,0,0);status.FontSize=14;
        status.PropertyChanged+=(_,e)=>{if(e.Property==TextBlock.TextProperty)status.IsVisible=!string.IsNullOrWhiteSpace(status.Text);};
        status.IsVisible=false;Grid.SetRow(status,2);body.Children.Add(status);
        var root=Row("212,*",new Border{Background=Surface,CornerRadius=new CornerRadius(12),Child=side},body);
        root.ColumnSpacing=0;
        void Adapt(double width,double height){
            var compact=width<740;
            root.ColumnDefinitions[0].Width=new GridLength(compact?68:width<940?184:212);
            foreach(var text in menuCaptions)text.IsVisible=!compact;
            var shortPage=height<475;
            bool tight=height<365;
            side.Margin=tight?new Thickness(8,4):new Thickness(10,12);
            menu.Spacing=tight?1:shortPage?3:5;
            foreach(var text in menuCaptions)text.FontSize=width<940?13:16;
            foreach(var item in menu.Children.OfType<Button>()){
                item.MinHeight=tight?30:shortPage?36:44;
                item.Padding=new Thickness(compact?13:width<940?7:13,tight?4:shortPage?7:10);
                item.Margin=new Thickness(0);
            }
            if(openHub!=null&&!shortPage)menu.Children.Last().Margin=new Thickness(0,14,0,0);
            connection.IsVisible=!compact&&!shortPage;
            guestIdentity.MaxWidth=width<560?64:width<940?106:180;
            pageTitle.FontSize=width<560?17:width<940?22:28;
            body.Margin=compact||shortPage?new Thickness(16,6,16,12):new Thickness(28,14,24,20);
            header.Margin=new Thickness(0,0,0,height<250?2:compact||shortPage?10:20);
            if(height<250)body.Margin=new Thickness(6,0);
        }
        Adapt(1178,712);root.SizeChanged+=(_,_)=>Adapt(root.Bounds.Width,root.Bounds.Height);
        Navigate(Home);
        return root;
    }
    Control Empty(string icon,string title,string hint,params Button[] actions){
        var heading=Heading(title,22);heading.TextAlignment=TextAlignment.Center;
        var copy=Hint(hint,15);copy.TextAlignment=TextAlignment.Center;
        var stamp=new Border{Background=Active,Width=68,Height=68,CornerRadius=new CornerRadius(24),Child=Symbol(icon,Accent,30),HorizontalAlignment=HorizontalAlignment.Center};
        var group=Actions(actions);group.HorizontalAlignment=HorizontalAlignment.Center;group.Margin=new Thickness(0,8,-8,0);
        var content=Stack(12,stamp,heading,copy,group);
        content.HorizontalAlignment=HorizontalAlignment.Center;content.VerticalAlignment=VerticalAlignment.Center;
        content.MaxWidth=440;content.Margin=new Thickness(8,18);
        return content;
    }
    Button FindRooms()=>Local("Найти комнату",()=>Navigate(Rooms));
    Button NewRoom()=>Local("Создать комнату",()=>Navigate(Create),true);
    static string Kind(string game)=>game switch{"cs2"=>"Локальный матч","minecraft"=>"Совместный мир","gta6"=>"Свободная игра",_=>"Лобби"};
    readonly StackPanel homeList=new(){Spacing=8};
    readonly TextBlock homeRoom=Hint("Загружаем…",14),homeCommunity=Hint("Загружаем…",14),counts=Hint("Загружаем…",14);
    Control BuildHome(){
        var games=Games.Select(id=>{
            var title=GuestLanGames.Label(id);
            var tile=Local("Создать комнату · "+title,()=>{game.SelectedItem=id;Navigate(Create);});
            tile.HorizontalAlignment=HorizontalAlignment.Stretch;tile.HorizontalContentAlignment=HorizontalAlignment.Stretch;
            tile.Padding=new Thickness(0);tile.Background=Surface;tile.CornerRadius=new CornerRadius(12);
            var art=new GuestGameArt(id){Height=142};
            var text=Heading(title,17);
            var caption=Row("*,Auto",Stack(4,text,Hint(Kind(id))),Symbol("plus",Accent,15));
            caption.Margin=new Thickness(16,13);
            tile.Content=new Border{CornerRadius=new CornerRadius(12),ClipToBounds=true,Child=Stack(0,art,caption)};
            tile.SizeChanged+=(_,_)=>{
                var narrow=tile.Bounds.Width<220;
                caption.Margin=narrow?new Thickness(9,10):new Thickness(16,13);caption.Children[1].IsVisible=!narrow;
                text.FontSize=narrow?14:17;
                art.Height=Math.Clamp(tile.Bounds.Width*.53,84,190);
            };
            ToolTip.SetTip(tile,"Настроить комнату");
            return tile;
        }).ToArray();
        var tiles=NeonUi.AdaptiveGrid(190,games);
        Button Shortcut(string icon,string title,TextBlock subtitle,Action go){
            var b=Local(title,go);b.HorizontalAlignment=HorizontalAlignment.Stretch;b.HorizontalContentAlignment=HorizontalAlignment.Stretch;
            b.Padding=new Thickness(16,15);b.Background=Surface;
            b.Content=Row("Auto,*,Auto",Symbol(icon,Accent,21),Stack(5,Heading(title,16),subtitle),Symbol("next",Muted,14));
            return b;
        }
        var actions=NeonUi.AdaptiveGrid(235,
            Shortcut("browse","Комнаты клуба",counts,()=>Navigate(Rooms)),
            Shortcut("host","Моя комната",homeRoom,()=>Navigate(allRooms.Any(r=>r.HostId==selfId)?Hosting:Create)),
            Shortcut("mail","Приглашения",homeCommunity,()=>{Navigate(Rooms);if(inviteRows.Length>0)Dispatcher.UIThread.Post(()=>invitations.BringIntoView());}));
        var row=Row("*,Auto",Heading("Игры по сети",19),Local("Мои друзья",()=>Navigate(Friends)));
        return Stack(18,row,tiles,actions,homeList);
    }
    (string Id,string Name,string Host,string Game)[] homeRows=[];
    void UpdateHome(GuestLanRoomView? own){
        counts.Text=allRooms.Length==0?"Пока нет комнат":"В каталоге · "+allRooms.Length;
        homeRoom.Text=own?.Name??"Создать комнату";
        homeCommunity.Text=inviteRows.Length==0?"Нет новых":"Получено · "+inviteRows.Length;
        var visible=allRooms.Where(x=>x.HostId!=selfId&&GuestLanGames.OpenAdmission(x)).Take(3).ToArray();
        var rows=visible.Select(r=>(r.HostId,r.Name,r.HostName,r.Game)).ToArray();
        if(homeRows.SequenceEqual(rows))return;
        homeRows=rows;homeList.Children.Clear();
        if(visible.Length==0)return;
        homeList.Children.Add(Row("*,Auto",Heading("Открытые комнаты"),Local("Все открытые",()=>{ResetFilters();access.SelectedIndex=1;Navigate(Rooms);})));
        foreach(var room in visible){
            var b=Local("Открыть · "+room.Name,()=>{
                ResetFilters();Navigate(Rooms);
                rooms.SelectedIndex=Array.FindIndex(roomRows,x=>x.HostId==room.HostId);
                rooms.Focus();
            });
            b.Background=Surface;b.HorizontalAlignment=HorizontalAlignment.Stretch;b.HorizontalContentAlignment=HorizontalAlignment.Stretch;
            b.Content=Row("*,*,Auto,Auto",Heading(room.Name,15),Hint(GuestLanGames.Label(room.Game),14),Hint(room.HostName),Symbol("next",Accent,13));
            homeList.Children.Add(b);
        }
    }
}
