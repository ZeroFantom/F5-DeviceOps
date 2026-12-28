using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using F5.Shared;
using System.Net.Http.Json;
using Portal=F5.AgentInternal.GuestPortalUi;

namespace F5.AgentInternal;

// This surface uses the same guest lease as the lobby and the existing mutual friendship service.
internal sealed class GuestClubPage:UserControl,IDisposable {
    readonly Func<HttpMethod,string,object?,Task<HttpResponseMessage>> send;
    readonly Func<bool> allowed;
    readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromSeconds(3)};
    readonly StackPanel roster=new(){Spacing=8},feed=new(){Spacing=8},profile=new(){Spacing=12,MaxWidth=530};
    readonly ScrollViewer timeline;
    readonly Control welcome=GuestConversation.Empty("Кто сыграет вместе?","Поздоровайтесь и напишите, во что хотите сыграть.");
    readonly Grid body=new(){ColumnSpacing=12};
    readonly Control conversation,people,settings;
    readonly TextBox compose=new(){Watermark="Написать в чат клуба…",MaxLength=300,MinHeight=42,Padding=new(12,9)};
    readonly Button submit=Portal.Button("Отправить",primary:true);
    readonly TextBlock notice=Portal.Text("",13,NeonUi.Cyan);
    readonly Button[] tabs=[Portal.Button("Чат клуба"),Portal.Button("Игроки"),Portal.Button("Мой FACEIT")];
    readonly TextBlock here=Portal.Text("В клубе",14,NeonUi.Green,true);
    GuestClubView? last;
    FaceitView? shown;
    Bitmap? qr;
    int tab;
    bool closed,reading,working,wide;
    long revision;

    internal GuestClubPage(Func<HttpMethod,string,object?,Task<HttpResponseMessage>> send,Func<bool> allowed,Action back,bool account=false){
        this.send=send;this.allowed=allowed;
        var top=Portal.AppHeader("Клуб",back);
        var nav=new Grid{ColumnDefinitions=new("*,*,*"),ColumnSpacing=5};
        for(int i=0;i<tabs.Length;i++){
            int index=i;
            var button=tabs[i];
            button.Click+=(_,_)=>{tab=index;ArrangePanes();};
            button.FontSize=13;button.Padding=new(4,5);button.MinHeight=36;
            Grid.SetColumn(button,i);nav.Children.Add(button);
        }
        var editor=new Grid{ColumnDefinitions=new("*,Auto"),ColumnSpacing=8,Children={compose,submit}};
        Grid.SetColumn(submit,1);
        submit.IsEnabled=false;
        compose.TextChanged+=(_,_)=>submit.IsEnabled=!working&&!string.IsNullOrWhiteSpace(compose.Text);
        submit.Click+=async(_,_)=>await Post();
        compose.KeyDown+=async(_,e)=>{if(e.Key==Key.Enter){e.Handled=true;await Post();}};
        timeline=Scroll(feed);
        GuestConversation.Configure(timeline,feed,compose,"Чат клуба");
        welcome.IsVisible=false;
        var messages=new Grid{Children={timeline,welcome}};
        var expiry=Portal.Text("Сообщения за последние 30 минут",12,Portal.Muted);
        var chat=Rows("Auto,*,Auto",expiry,messages,editor);
        var frame=NeonUi.Panel(chat);
        conversation=frame;
        people=NeonUi.Panel(Rows("Auto,*",here,Scroll(roster)));
        settings=Scroll(profile);
        body.Children.Add(conversation);body.Children.Add(people);body.Children.Add(settings);
        notice.IsVisible=false;
        var bar=new Grid{ColumnDefinitions=new("*,Auto"),RowDefinitions=new("Auto,Auto"),Children={top,nav}};
        nav.VerticalAlignment=VerticalAlignment.Center;
        var layout=Rows("Auto,*,Auto",bar,body,notice);
        layout.Margin=new(15,4,15,12);layout.MaxWidth=1240;
        Content=layout;
        tab=account?2:0;
        SizeChanged+=(_,_)=>{wide=Bounds.Width>=740;
            bool compact=Bounds.Height<320;
            bool stacked=Bounds.Width<652&&!compact;
            top.Children[1].IsVisible=!compact;
            top.Margin=compact?new(0):new(10,8,18,6);
            layout.Margin=compact?new(5,2):new(15,4,15,12);
            layout.RowSpacing=chat.RowSpacing=compact?3:10;
            frame.Padding=compact?new(6,3):new(13);
            expiry.Text=compact?"История за 30 минут":"Сообщения за последние 30 минут";
            foreach(var button in tabs)button.FontSize=compact?12:13;
            Grid.SetColumn(nav,stacked?0:1);Grid.SetRow(nav,stacked?1:0);
            nav.Width=stacked?double.NaN:Math.Clamp(Bounds.Width-(compact?117:274),0,480);
            ArrangePanes();};
        ArrangePanes();
        timer.Tick+=async(_,_)=>await Refresh();
        timer.Start();
        _=Refresh();
    }
    static Grid Rows(string sizes,params Control[] content){
        var result=new Grid{RowDefinitions=new(sizes),RowSpacing=10};
        for(int i=0;i<content.Length;i++){Grid.SetRow(content[i],i);result.Children.Add(content[i]);}
        return result;
    }
    static ScrollViewer Scroll(Control child)=>new(){Content=child,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,
        VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalContentAlignment=HorizontalAlignment.Stretch};
    void ArrangePanes(){
        bool split=wide&&tab==0;
        body.ColumnDefinitions=new(split?Bounds.Width<950?"*,238":"*,284":"*");
        Grid.SetColumn(people,split?1:0);
        people.IsVisible=split||tab==1;conversation.IsVisible=tab==0;settings.IsVisible=tab==2;
        for(int i=0;i<tabs.Length;i++){
            GuestPageChoice.Mark(tabs[i],i==tab,i==tab?"Текущий раздел клуба.":"Открыть раздел клуба.");
            tabs[i].Background=i==tab?NeonUi.Selected():Brushes.Transparent;
            tabs[i].Foreground=i==tab?Portal.Accent:Portal.Muted;
        }
    }
    void Notify(string text){notice.Text=text;notice.IsVisible=text.Length>0;}
    async Task Refresh(){
        if(closed||reading||working||!allowed())return;
        reading=true;long generation=revision;
        try{
            using var response=await send(HttpMethod.Get,"guest-club",null);
            response.EnsureSuccessStatusCode();
            var view=await response.Content.ReadFromJsonAsync<GuestClubView>()??throw new InvalidDataException();
            if(closed||generation!=revision||!allowed())return;
            if(last==null)Notify("");
            Draw(view);
        }catch{
            if(!closed&&generation==revision){
                last=null;welcome.IsVisible=false;feed.Children.Clear();roster.Children.Clear();
                Notify("Нет связи с чатом. Подключаемся заново…");
            }
        }finally{reading=false;}
    }
    async Task Change(Func<Task> action){
        if(closed||working||!allowed())return;
        working=true;revision++;submit.IsEnabled=false;Notify("");
        try{await action();}
        catch{if(!closed)Notify("Сервер не подтвердил действие. Проверьте соединение.");}
        finally{working=false;submit.IsEnabled=!string.IsNullOrWhiteSpace(compose.Text);}
        if(!closed)await Refresh();
    }
    async Task Post(){
        var text=compose.Text?.Trim();
        if(string.IsNullOrEmpty(text))return;
        await Change(async()=>{
            using var result=await send(HttpMethod.Post,"guest-club",new GuestLanChatSend(text));
            if(result.IsSuccessStatusCode){if(compose.Text?.Trim()==text)compose.Text="";compose.Focus();}
            else Notify((int)result.StatusCode==429?"Слишком много сообщений подряд.":"Сообщение не отправлено.");
        });
    }
    async Task Friend(string id,string nick,string? state)=>await Change(async()=>{
        bool accept=state=="incoming";
        using var result=await send(HttpMethod.Post,accept?"guest-friends/decision":"guest-friends/request",
            accept?new GuestFriendDecision(id,"accept"):new GuestFriendRequest(nick));
        Notify(result.IsSuccessStatusCode?accept?"Вы и "+nick+" теперь друзья.":"Заявка отправлена игроку "+nick+".":"Не удалось изменить заявку.");
    });
    Control Relation(string id,string nick,string? state,string self){
        if(id==self||state is "friend" or "outgoing")
            return Portal.Text(id==self?"Вы":state=="friend"?"Друзья":"Отправлено",12,state=="friend"?NeonUi.Green:Portal.Muted,true);
        var button=Portal.Button(state=="incoming"?"Принять":"+ В друзья",quiet:true);
        button.FontSize=12;button.Padding=new(6,3);button.MinHeight=29;
        button.Click+=async(_,_)=>await Friend(id,nick,state);
        return button;
    }
    static Grid Pair(Control text,Control action){
        var row=new Grid{ColumnDefinitions=new("*,Auto"),ColumnSpacing=6,Children={text,action}};
        Grid.SetColumn(action,1);action.VerticalAlignment=text.VerticalAlignment=VerticalAlignment.Center;
        return row;
    }
    static string Percent(decimal? value)=>value is {} p?p.ToString("0.#")+"%":"—";
    static string Summary(FaceitStats? stats)=>stats==null?"FACEIT  ·  Скрыто":
        $"Ур. {stats.Level?.ToString()??"—"}   ·   {stats.Elo?.ToString()??"—"} Elo   ·   {Percent(stats.WinRate)} побед";
    void Draw(GuestClubView view){
        if(last==null||last.SelfId!=view.SelfId||!last.Players.SequenceEqual(view.Players)){
            roster.Children.Clear();here.Text=view.Club+"  ·  "+view.Players.Length+" в сети";
            tabs[1].Content="Игроки · "+view.Players.Length;
            foreach(var p in view.Players){
                var title=Portal.Text(p.Nick,15,strong:true);title.MaxLines=1;title.TextTrimming=TextTrimming.CharacterEllipsis;ToolTip.SetTip(title,p.Nick);
                var identity=new StackPanel{Spacing=3,Children={title,Portal.Text(p.Station,12,NeonUi.Cyan)}};
                var card=new StackPanel{Spacing=7,Children={Pair(identity,Relation(p.ProfileId,p.Nick,p.Friendship,view.SelfId))}};
                if(p.Faceit!=null)card.Children.Add(Portal.Text("FACEIT  /  "+p.Faceit.Nick,12,Portal.Accent,true));
                card.Children.Add(Portal.Text(Summary(p.Faceit),12,p.Faceit==null?Portal.Muted:Portal.Ink));
                roster.Children.Add(NeonUi.Panel(card,p.ProfileId==view.SelfId?NeonUi.Selected():Portal.Field,11));
            }
        }
        if(last==null||last.SelfId!=view.SelfId||!last.Messages.SequenceEqual(view.Messages)){
            bool follow=last==null||timeline.Extent.Height-timeline.Viewport.Height-timeline.Offset.Y<64;
            feed.Children.Clear();
            welcome.IsVisible=view.Messages.Length==0;
            foreach(var m in view.Messages){
                bool mine=!string.IsNullOrEmpty(view.SelfId)&&m.ProfileId==view.SelfId;
                feed.Children.Add(GuestConversation.Bubble(timeline,mine,m.Nick,m.At,m.Text,
                    mine?null:Relation(m.ProfileId,m.Nick,m.Friendship,view.SelfId)));
            }
            if(follow)Dispatcher.UIThread.Post(()=>{if(!closed)timeline.ScrollToEnd();},DispatcherPriority.Background);
        }
        if(shown!=view.Account)DrawProfile(view.Account);
        last=view;
    }
    Button ActionButton(string label,string action,bool primary=false,string? confirmation=null){
        var button=Portal.Button(label,primary);
        button.Click+=async(_,_)=>await Change(async()=>{
            using var reply=await send(HttpMethod.Post,"guest-faceit",new FaceitControl(action,confirmation));
            if(!reply.IsSuccessStatusCode){Notify("Не удалось изменить привязку. Проверьте профиль и срок действия запроса.");return;}
            var view=await reply.Content.ReadFromJsonAsync<FaceitView>()??throw new InvalidDataException();
            if(!closed&&allowed())DrawProfile(view);
        });
        return button;
    }
    void DrawProfile(FaceitView info){
        profile.Children.Clear();qr?.Dispose();qr=null;shown=info with{Qr=null};
        void Add(Control control)=>profile.Children.Add(control);
        var title=Portal.Text(info.Stats?.Nick??"Подключить FACEIT",23,strong:true);
        var head=new StackPanel{Spacing=9,Children={Portal.Text("FACEIT    /    COUNTER-STRIKE 2",12,Brush.Parse("#FFAE78"),true),title}};
        Add(NeonUi.Panel(head,NeonUi.Gradient("#443040","#252037"),17));
        if(info.Stats is {} s){
            var grid=new Grid{ColumnDefinitions=new("*,*,*"),ColumnSpacing=7};
            void Stat(string label,string number){
                var metric=NeonUi.Panel(new StackPanel{Spacing=5,Children={Portal.Text(label,12,Portal.Muted),Portal.Text(number,21,strong:true)}});
                Grid.SetColumn(metric,grid.Children.Count);grid.Children.Add(metric);
            }
            Stat("Уровень",s.Level?.ToString()??"—");Stat("Elo",s.Elo?.ToString()??"—");Stat("Победы",Percent(s.WinRate));Add(grid);
            Add(Portal.Text("За всё время  ·  "+s.Updated.ToLocalTime().ToString("dd.MM.yyyy HH:mm")+
                (info.Issue==null?"":"  ·  Не удалось обновить"),12,Portal.Muted));
            Add(Portal.Text(info.Visible?"Видно игрокам клуба":"Скрыто",16,info.Visible?NeonUi.Green:Portal.Accent,true));
            Add(Portal.Text("Видимость относится к нику FACEIT, уровню, Elo и проценту побед. Ник F5 и номер ПК видны в списке игроков.",13,Portal.Muted));
            Add(ActionButton(info.Visible?"Скрыть статистику":"Показать игрокам клуба",info.Visible?"hide":"publish",true));
            var unlink=Portal.Button("Отвязать FACEIT",quiet:true);
            unlink.Click+=(_,_)=>{
                var cancel=Portal.Button("Оставить");cancel.Click+=(_,_)=>DrawProfile(info);
                profile.Children.Remove(unlink);
                Add(Portal.Text("Убрать привязку и статистику из F5? Аккаунт FACEIT сохранится."));
                Add(Pair(cancel,ActionButton("Отвязать","unlink")));
            };
            Add(unlink);
        }else if(!info.Configured)Add(Portal.Text("Клуб ещё не настроил FACEIT Connect. Чат и друзья доступны без привязки.",14,Portal.Muted));
        else if(info.Stage=="confirm"){
            Add(Portal.Text("Подтвердите свой ник FACEIT. Статистика будет видна только вам.",14));
            Add(ActionButton("Привязать "+info.Candidate,"confirm",true,info.Confirmation));
            Add(ActionButton("Это не мой аккаунт","cancel"));
        }else if(info.Stage is "waiting" or "checking"){
            if(info.Qr is {Length:>0} bytes){
                using var stream=new MemoryStream(bytes);qr=new Bitmap(stream);
                var image=new Image{Source=qr,Width=220,Height=220,HorizontalAlignment=HorizontalAlignment.Center};
                RenderOptions.SetBitmapInterpolationMode(image,BitmapInterpolationMode.None);
                Add(image);
            }else if(info.Stage=="waiting")Add(ActionButton("Показать QR-код","start"));
            Add(Portal.Text(info.Stage=="checking"?"Получаем данные FACEIT…":"Отсканируйте код на телефоне. Войдите на accounts.faceit.com и вернитесь сюда в течение 5 минут.",14));
            Add(ActionButton("Отменить","cancel"));
        }else{
            Add(Portal.Text(info.Stage=="failed"?"Не удалось подтвердить профиль. Попробуйте ещё раз.":"Подтвердите аккаунт на телефоне. По умолчанию ваши показатели CS2 будут скрыты от других гостей.",14,Portal.Muted));
            Add(ActionButton("Получить QR-код","start",true));
        }
    }
    internal static void SelfTest(){
        using var page=new GuestClubPage((_,_,_)=>throw new Exception("Unexpected outgoing request"),()=>false,()=>{});
        var now=DateTimeOffset.UtcNow;
        var stats=new FaceitStats("nightfall",8,1650,56.2m,now);
        var account=new FaceitView(true,new("polaris",7,1450,53.8m,now),false);
        var view=new GuestClubView("Клуб","me",[
            new("me","Полина","PC48",null,null),new("a","Ваня","PC24",stats,"incoming"),
            new("b","Илья","PC50",null,null)],[
            new("1","a","Ваня","Кто сыграет в CS2?",now,"incoming"),
            new("2","me","Полина","Я с вами. Нужен ещё один игрок.",now),
            new("3","b","Илья","На какую карту идём?",now)],account);
        page.Draw(view);
        if(page.feed.Children.Count!=3||page.roster.Children.Count!=3||Summary(null)!="FACEIT  ·  Скрыто"||
            page.Relation("a","Ваня","incoming","me") is not Button{Content:"Принять"}||
            page.Relation("b","Илья",null,"me") is not Button{Content:"+ В друзья"})throw new Exception("Club player and chat actions");
        foreach(var (w,h,index) in new[]{(1000,600,0),(480,570,1),(760,590,2)}){
            page.tab=index;page.wide=w>=820;page.ArrangePanes();
            page.Measure(new(w,h));page.Arrange(new Rect(0,0,w,h));
            if(page.DesiredSize.Width>w+1||page.DesiredSize.Height>h+1)throw new Exception("Guest club layout overflow");
        }
        Console.WriteLine("PASS: native club chat, friendship actions and private FACEIT card");
    }
    public void Dispose(){
        closed=true;timer.Stop();qr?.Dispose();qr=null;
        compose.Text="";feed.Children.Clear();roster.Children.Clear();profile.Children.Clear();last=null;shown=null;
    }
}
