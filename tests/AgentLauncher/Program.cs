using System.Net.Http.Json;
using System.Linq.Expressions;
using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using F5.Shared;
using FluentAvalonia.Styling;

AppBuilder.Configure<Application>().With(new Avalonia.Media.FontManagerOptions{DefaultFamilyName=OperatingSystem.IsWindows()?"Segoe UI":"DejaVu Sans"}).UseSkia().UseHeadless(new(){UseHeadlessDrawing=false}).SetupWithoutStarting();
Application.Current!.RequestedThemeVariant=Avalonia.Styling.ThemeVariant.Dark;
Application.Current.Styles.Add(new FluentAvaloniaTheme{CustomAccentColor=Avalonia.Media.Color.Parse("#BCAEFF")});

// Instantiate just the real guest coordinator, never the agent or a transport.
const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
var type=Assembly.Load("F5.Agent").GetType("F5.AgentInternal.GuestExperience",true)!;
type.Assembly.GetType("F5.AgentInternal.GuestRoomPort",true)!.GetMethod("SelfTest",BindingFlags.Static|BindingFlags.NonPublic)!.Invoke(null,null);
GuestGamePresets.SelfTest();
GuestLanGames.SelfTest();
var describe=type.GetMethod("DescribeStep",BindingFlags.NonPublic|BindingFlags.Static)!;
string Detail(string phase,long? bytes,long? total){
    var step=describe.Invoke(null,[phase,TimeSpan.FromSeconds(10),bytes,total])!;
    return (string)step.GetType().GetProperty("Detail")!.GetValue(step)!;
}
Require(Detail("runtime-download",25,100)=="25%  ·  до конца скачивания около 00:30","Download estimate");
foreach(var phase in new[]{"checking","verifying","extracting","bootstrap","starting","model-download","model-check","loading","inference","extra-model-download","cache-transfer"})
    Require(Detail(phase,25,100)=="прошло 00:10","Unmeasured estimate for "+phase);
Require(!Detail("runtime-download",null,null).Contains('%')&&!Detail("runtime-download",120,100).Contains('%'),"Invalid download measurement");
// A player can choose either category without learning network addresses.
var roomSteps=typeof(GuestLanGames).GetMethod("PlayerSteps",BindingFlags.Public|BindingFlags.Static);
Require(roomSteps!=null,"Room instructions need address-free player steps");
foreach(var game in new[]{"cs2","minecraft","dota2","gta6"}){
    var steps=roomSteps!.Invoke(null,[game]) as string;
    Require(!string.IsNullOrWhiteSpace(steps)&&!steps.Contains("192.168.")&&!steps.Contains("127.0.0.1"),"Room steps absent or address shown: "+game);
}
Require((roomSteps!.Invoke(null,["gta6"]) as string)!.Contains("F11"),"Vice Link steps missing");
Require((roomSteps.Invoke(null,["dota2"]) as string)!.Contains("лобби"),"Dota lobby fallback missing");
var grant=new GuestAccountGrant(new("fixture","NightFox"),new string('a',64),DateTimeOffset.UtcNow.AddHours(1));
var unexpected=new List<string>();
var playModes=new List<(bool Personal,bool Multi)>();
bool? viceLinkPolicy=true;
var now=DateTimeOffset.UtcNow;
ClubMessage[] clubMessages=[];
ClubPlayer[] players=[new("fixture","NightFox","ПК 01",null,null),new("other","Pixel","ПК 02",null,"friend")];
const string openHost="aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",openInstance="bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",fixtureTransport="FixtureRoom-6924";
int openJoinCalls=0;bool replaceOnReply=false;
GuestLanRoomView[] roomDirectory=[new("host-cs","Pixel","cs2",now.AddHours(1),"Вечерний матч"),
    new("host-mc","Steve","minecraft",now.AddHours(1),"Мир друзей",true,new(Minecraft:new("Мир","survival","normal","normal",false,"1.21.1"))),
    new("host-dota","Echo","dota2",now.AddHours(1),"Лобби"),
    new("host-gta","Night","gta6",now.AddHours(1),"Vice Link",true),
    new(openHost,"Fox","gta6",now.AddHours(1),"Открытая GTA",true,OpenToClub:true,RoomInstance:openInstance),
    new("expired","Old","cs2",now.AddSeconds(-1),"Закрыта")];
GuestLanInvitation[] roomInvites=[];
GuestLanChatMessage[] roomMessages=[new("1","Pixel","Встречаемся у входа?",now),new("2","NightFox","Иду!",now){FromThisStation=true}];
int statusChecks=0;
var networkRequests=new List<(string Path,string? Target,string? Token)>();
Task<HttpResponseMessage> Send(HttpMethod method,string path,object? body,string? token){
    if(method==HttpMethod.Post&&path is LocalTransport.GuestInternetPath or "guest-network"&&body is GuestConnectionRequest connection){
        networkRequests.Add((path,connection.Target,token));
        var result=new GuestConnectionStatus(Guid.NewGuid().ToString("N"),"completed","Проверка завершена.");
        return Task.FromResult(new HttpResponseMessage{Content=JsonContent.Create(result)});
    }
    if(path=="gaming-profile/gta6/status"&&method==HttpMethod.Get){
        statusChecks++;
        return Task.FromResult(new HttpResponseMessage{Content=JsonContent.Create(new{saved=false,viceLink=viceLinkPolicy})});
    }
    if(path=="guest-club"&&method==HttpMethod.Get)
        return Task.FromResult(new HttpResponseMessage{Content=JsonContent.Create(new GuestClubView("Арена","fixture",players,clubMessages,new(false,null,false)))});
    if(path=="game-rooms/lobby"&&method==HttpMethod.Get)
        return Task.FromResult(new HttpResponseMessage{Content=JsonContent.Create(new GuestLanLobby("fixture",roomDirectory,roomInvites,[],[new("fixture","Игра с друзьями")],ViceLinkEnabled:viceLinkPolicy))});
    if(path=="game-rooms/join"&&method==HttpMethod.Post&&body is GuestLanJoinRequest request){
        var room=roomDirectory.SingleOrDefault(x=>x.HostId==openHost);
        Require(room!=null&&request.HostId==openHost&&request.Confirmed&&request.OpenToClub&&request.Password==null&&request.RoomInstance==room.RoomInstance,"Unexpected open GTA request shape");
        openJoinCalls++;
        var reply=new GuestLanJoin("gta6","192.168.10.11",27460,Guid.NewGuid().ToString("N"),OpenTransportPassword:fixtureTransport,RoomInstance:request.RoomInstance);
        if(replaceOnReply)roomDirectory=roomDirectory.Select(x=>x.HostId==openHost?x with{RoomInstance=Guid.NewGuid().ToString("N")}:x).ToArray();
        return Task.FromResult(new HttpResponseMessage{Content=JsonContent.Create(reply)});
    }
    if(path=="game-rooms/chat/fixture"&&method==HttpMethod.Get)
        return Task.FromResult(new HttpResponseMessage{Content=JsonContent.Create(roomMessages)});
    unexpected.Add(path);
    throw new InvalidOperationException(path);
}
bool queueAvailable=true;
var guest=Activator.CreateInstance(type,(Func<HttpMethod,string,object?,string?,Task<HttpResponseMessage>>)Send,
    Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString()),(Func<bool>)(()=>queueAvailable),
    (Func<string,int,string,CancellationToken,Task>)((_,_,_,_)=>throw new InvalidOperationException()))!;
void Set(string name,object value)=>type.GetField(name,flags)!.SetValue(guest,value);
void Call(string name,params object[] values)=>type.GetMethod(name,flags)!.Invoke(guest,values);
// The headless coordinator has no authenticated heartbeat loop. Supply a fresh synthetic
// policy at frame boundaries so slow rendering does not consume the 30-second guest lease.
// Explicit expiry cases below run without rendering a new frame until the refusal is checked.
void PolicyHeartbeat()=>Set("policyAt",DateTimeOffset.UtcNow);
PolicyHeartbeat();
Set("accountsEnabled",true);
Set("networkTools",true);
Set("enabled",true);
const string blockedGame="Завершите выбор сохранения и повторите запуск.";
bool launchAccepted=false;
var phaseType=type.Assembly.GetType("F5.AgentInternal.GtaSessionPhase",true)!;
var phaseBox=Array.CreateInstance(phaseType,1);
void Phase(string name)=>phaseBox.SetValue(Enum.Parse(phaseType,name),0);
var phaseReader=Expression.Lambda(Expression.ArrayIndex(Expression.Constant(phaseBox),Expression.Constant(0))).Compile();
type.GetProperty("ReadGtaPhase",flags)!.SetValue(guest,phaseReader);
type.GetProperty("PlayGtaMode",flags)!.SetValue(guest,(Func<bool,bool,Task<(bool Started,string Message)>>)((personal,multi)=>{
    playModes.Add((personal,multi));
    if(multi&&launchAccepted)Phase("WindowConfirmed");
    return Task.FromResult((launchAccepted,launchAccepted?"Окно игры подтверждено.":blockedGame));
}));
var host=(Grid)type.GetProperty("GuestHost",flags)!.GetValue(guest)!;
if(args.Length>0)Directory.CreateDirectory(args[0]);
var window=new Window{Content=host,Width=768,Height=364};
void Frame(string name){
    PolicyHeartbeat();
    Dispatcher.UIThread.RunJobs();
    using var layout=window.CaptureRenderedFrame();
    Dispatcher.UIThread.RunJobs();
    using var bitmap=window.CaptureRenderedFrame()!;
    if(args.Length>0)bitmap.Save(Path.Combine(args[0],name+".png"));
    Console.WriteLine($"{name} {host.Bounds}");
}
void Require(bool ok,string reason){
    if(!ok)throw new InvalidOperationException(reason);
}
IEnumerable<T> Visible<T>() where T:Control=>host.GetVisualDescendants().OfType<T>().Where(v=>v.IsEffectivelyVisible);
Button Find(string label)=>Visible<Button>().Single(b=>(AutomationProperties.GetName(b)??b.Content as string)==label);
void CheckHit(string label){
    var button=Find(label);
    var center=button.TranslatePoint(new Point(button.Bounds.Width/2,button.Bounds.Height/2),host)!.Value;
    var hit=host.InputHitTest(center) as Visual;
    Require(button.Bounds.Height>=26&&button.Bounds.Width>=28&&
        (hit==button||hit!=null&&hit.GetVisualAncestors().Contains(button)),$"Unreachable {label} at {center} in {host.Bounds} hit={hit} bounds={button.Bounds}");
}
void Matrix(string state){
    // Exercise actual fit calculations, then reserve the station title, badges and notices.
    var fit=type.Assembly.GetType("F5.AgentInternal.Ui")!.GetMethod("FitBounds",BindingFlags.Static|BindingFlags.NonPublic)!;
    foreach(var (w,h) in new[]{(640,480),(849,547),(1280,720),(1366,768),(1920,1080),(2560,1440)})
    foreach(double scale in new[]{1,1.25,1.5}){
        var rect=new PixelRect(0,0,w,h);
        var result=fit.Invoke(null,[rect,scale,1210d,796d,640d,400d,new PixelPoint(0,0)])!;
        double Size(string field)=>(double)result.GetType().GetProperty(field)!.GetValue(result)!;
        var width=Size("Width");var height=Size("Height");
        Require(width*scale<=w&&height*scale<=h,"Window larger than work area");
        Resize((int)width,(int)height-145,$"{state}-{w}-{(int)(scale*100)}");
        if(w is 1366 or 2560)
            Resize((int)(w/scale),(int)(h/scale)-145,$"{state}-max-{w}-{(int)(scale*100)}");
    }
    Resize(768,364,state+"-768");
    void Resize(int width,int height,string name){
        window.Width=width;window.Height=height;
        // The headless backend can coalesce consecutive application size requests.
        // Force measurement and verify the actual viewport before counting scrolls.
        window.InvalidateMeasure();
        window.UpdateLayout();
        if(state=="home")((Action<bool>)type.GetField("pollGta",flags)!.GetValue(guest)!)(true);
        Frame(name);
        Require(host.Bounds.Size==new Size(width,height),$"Stale viewport at {name}: {host.Bounds}");
        var scrolls=Visible<ScrollViewer>().Count(v=>v.Extent.Height>v.Viewport.Height+1);
        Require(scrolls<=1&&Visible<ScrollViewer>().All(v=>v.Extent.Width<=v.Viewport.Width+1),"Nested or horizontal scroll");
        if(state=="home"){CheckHit("Выйти");CheckHit("ИИ-помощник");}
        if(width>=620&&height>=319){
            Require(scrolls==0,$"Unexpected scroll at {name}");
            CheckHit("Играть");
            Require(Find("Мультиплеер").IsEnabled==(state=="home"),"Multiplayer must depend on fresh current guest access");
            if(state=="home")CheckHit("Мультиплеер");
            if(state=="home"){
                foreach(var label in new[]{"ИИ-помощник","Комнаты","Чат клуба","Мой FACEIT","Game Hub","Подключения","Настройки","Выйти"})CheckHit(label);
                var left=Find("Game Hub").TranslatePoint(default,host)!.Value.X;
                var right=Find("Мультиплеер").TranslatePoint(new Point(Find("Мультиплеер").Bounds.Width,0),host)!.Value.X;
                Require(right-left>width*.8,"Launcher confined to a central column");
            }else{CheckHit("Войти");CheckHit("Создать профиль");}
        }
    }
}
void KeyStroke(PhysicalKey key){
    window.KeyPressQwerty(key,RawInputModifiers.None);
    window.KeyReleaseQwerty(key,RawInputModifiers.None);
    Dispatcher.UIThread.RunJobs();
}
void Open(string label){
    Require(Find(label).Focus(NavigationMethod.Tab),"Cannot focus "+label);
    KeyStroke(PhysicalKey.Space);
}
void InternetPolicy(bool? available,bool allowed=true)=>
    Call("UpdateRegion",new PollResponse(null,ZapretAllowed:allowed,GuestInternet:available));
bool HasButton(string label)=>Visible<Button>().Any(b=>(AutomationProperties.GetName(b)??b.Content as string)==label);
void NetworkChoices(params string[] labels){
    var options=(Grid)Find("Zapret").Parent!;
    var actual=options.Children.OfType<Button>().Where(b=>b.IsEffectivelyVisible)
        .Select(b=>AutomationProperties.GetName(b)??b.Content as string);
    Require(actual.SequenceEqual(labels),"Unexpected network actions: "+string.Join(", ",actual));
}
// Only the two console actions may run without credentials. A grant is never a guest session.
void CheckInternetBeforeLogin(){
    const string entry="Интернет без входа";
    Require(!HasButton(entry),"Anonymous access was offered without a policy");
    InternetPolicy(false);
    Require(!HasButton(entry),"Disabled anonymous access was offered");
    InternetPolicy(true);
    Frame("internet-login");
    CheckHit(entry);
    Visible<TextBox>().Last().Text="clear-on-switch";
    Open(entry);
    Frame("internet-before-sign-in");
    NetworkChoices("Zapret","Zapret + WARP");
    CheckHit("Включить Zapret");
    Open("Включить Zapret");
    Open("Zapret + WARP");
    Open("Включить Zapret + WARP");
    Require(networkRequests.Count==2&&networkRequests[0]==(LocalTransport.GuestInternetPath,"zapret",null)&&
        networkRequests[1]==(LocalTransport.GuestInternetPath,"zapret-warp",null),"Anonymous request used the wrong IPC or credentials");
    InternetPolicy(true,allowed:false);
    Require(!Find("Включить Zapret + WARP").IsEnabled,"A missing regional approval still allows a request");
    InternetPolicy(false);
    Frame("internet-disabled");
    Require(!HasButton(entry)&&!HasButton("Zapret")&&Visible<TextBox>().Last().Text=="","Revocation did not restore a clean login");
    InternetPolicy(true);
    Open(entry);
    Set("consoleInternetUntil",Environment.TickCount64);
    ((Action)type.GetField("refreshAccount",flags)!.GetValue(guest)!)();
    Require(!HasButton(entry)&&!HasButton("Zapret")&&networkRequests.Count==2,"Stale console access survived expiry");
    InternetPolicy(null,allowed:false);
}
// Render the actual pre-launch form inside the GTA shell, without signing in or starting a game.
void CheckGamePrompt(int width, int height)
{
    var form = (Control)type.GetMethod("BuildSignIn", flags)!.Invoke(guest, [(Func<bool>)(() => true), (Action)(() => {})])!;
    var cancel = new Button { Content = "Отменить запуск", MinHeight = 40 };
    var dialog = (Window)type.GetMethod("GtaDialog", BindingFlags.Static | BindingFlags.NonPublic)!
        .Invoke(null, ["ПРОФИЛЬ", new Control[] { form, cancel }])!;
    Require(!dialog.ShowActivated, "GTA prompt must not take focus on launch");
    dialog.Width = width;
    dialog.MaxHeight = height;
    dialog.Show();
    Dispatcher.UIThread.RunJobs();
    using var first = dialog.CaptureRenderedFrame();
    Dispatcher.UIThread.RunJobs();
    using var frame = dialog.CaptureRenderedFrame()!;
    if (args.Length > 0) frame.Save(Path.Combine(args[0], $"gta-dialog-{width}.png"));
    var view = (ScrollViewer)((Border)dialog.Content!).Child!;
    Require(dialog.Bounds.Height <= height + 1 && view.Viewport.Height > 0, "GTA prompt exceeds work area");
    Require(view.Extent.Width <= view.Viewport.Width + 1, "GTA sign-in scrolls horizontally");
    Require(dialog.GetVisualDescendants().OfType<TextBox>().Count(b => b.IsEffectivelyVisible) == 2, "Missing credentials");
    Require(dialog.GetVisualDescendants().OfType<ScrollViewer>().Count(v => v.Extent.Height > v.Viewport.Height + 1) <= 1,
        "Nested scroll in GTA sign-in");
    view.ScrollToEnd();
    Dispatcher.UIThread.RunJobs();
    using var last = dialog.CaptureRenderedFrame();
    var center = cancel.TranslatePoint(new Point(cancel.Bounds.Width / 2, cancel.Bounds.Height / 2), dialog)!.Value;
    Console.WriteLine($"GTA dialog {dialog.Bounds} viewport={view.Viewport} extent={view.Extent} offset={view.Offset} center={center}");
    if (args.Length > 0) last!.Save(Path.Combine(args[0], $"gta-last-{width}.png"));
    Require(center.Y > 0 && center.Y < dialog.Bounds.Height, "Cannot reach cancel on a short screen");
    dialog.Close();
}
CheckGamePrompt(392, 290);
CheckGamePrompt(508, 680);
PolicyHeartbeat();
Call("OpenProfile",false);
window.Show();
Frame("initial-gta-actions");
Require(Visible<Button>().Any(b=>AutomationProperties.GetName(b)=="Играть"||b.Content as string=="Играть"),"Single solo GTA action missing");
Require(Visible<Button>().Any(b=>(AutomationProperties.GetName(b)=="Мультиплеер"||b.Content as string=="Мультиплеер")&&!b.IsEnabled),"Multiplayer must be visible but disabled without current access");
Matrix("login");
CheckInternetBeforeLogin();
Set("accountBusy",true);
Open("Играть");
Require(playModes.Count==0&&Visible<TextBlock>().Any(x=>x.Text?.Contains("Профиль обновляется")==true),"Busy profile silently ignored play");
Set("accountBusy",false);
Open("Играть");Require(playModes.SequenceEqual(new[]{(false,false)}),"Anonymous solo must use club save and no multiplayer");
Frame("solo-rejected");
Require(Visible<TextBlock>().Any(x=>x.Text==blockedGame)&&AutomationProperties.GetHelpText(Find("Играть"))==blockedGame,"Solo rejection missing beside Play");
launchAccepted=true;
var nick=Visible<TextBox>().First();
nick.Focus();KeyStroke(PhysicalKey.Tab);
Require(Visible<TextBox>().Last().IsFocused,"Tab must reach password");
nick.Focus();KeyStroke(PhysicalKey.Enter);
Require(Visible<TextBox>().Last().IsFocused,"Enter must move to password");
// These buttons choose a destination. They must not sign in or start a tool.
bool Chosen(string label)=>AutomationProperties.GetHelpText(Find(label))?.StartsWith("Выбрано.")==true;
nick.Text="NightFox";
Open("Комнаты");Frame("login-rooms");
Require(Chosen("Комнаты")&&!Chosen("Профиль")&&nick.Text=="NightFox","Destination change lost selection or nick");
CheckHit("Войти в комнаты");
Open("Создать профиль");Open("Game Hub");Frame("register-game-hub");
Require(Chosen("Game Hub")&&Visible<TextBlock>().Any(x=>x.Text=="→ Game Hub"),"Registration hides the destination");
Open("У меня есть профиль");Open("ИИ-чат");
Require(Chosen("ИИ-чат"),"Chat destination was not selected");
Set("enabled",false);
((Action)type.GetField("refreshAccount",flags)!.GetValue(guest)!)();
Require(Chosen("Профиль")&&!Find("ИИ-чат").IsEnabled&&AutomationProperties.GetHelpText(Find("ИИ-чат"))?.Contains("отключён")==true,
    "Disabled assistant leaves an unreachable destination");
Set("enabled",true);
Call("CloseAccount");
Set("guestAccount",grant);
char GuestCheck()=>(char)type.GetProperty("GuestCheck",flags)!.GetValue(guest)!;
queueAvailable=false;
Set("enabled",false);
Require(GuestCheck()=='1',"A running diagnostic or disabled AI masked the active profile");
Set("accountsEnabled",false);
Require(GuestCheck()=='2',"Disabled accounts reported active");
Set("enabled",true);
Set("accountsEnabled",true);
queueAvailable=true;
Call("OpenProfile",false);
Matrix("home");
Open("Играть");Require(playModes.SequenceEqual(new[]{(false,false),(true,false)}),"Signed-in solo must use personal save without multiplayer");
Require(Visible<TextBlock>().Any(x=>x.Text=="Окно игры подтверждено.")&&!Visible<TextBlock>().Any(x=>x.Text==blockedGame),"Previous guest feedback was retained");
void RefreshPolicy(bool? policy){
    viceLinkPolicy=policy;Call("RefreshGtaStatus");Dispatcher.UIThread.RunJobs();Frame("gta-policy-"+(policy?.ToString()??"unknown"));
}
RefreshPolicy(false);Require(!Find("Мультиплеер").IsEnabled&&Visible<TextBlock>().Any(x=>x.Text?.Contains("Сеть отключена в клубе.")==true),"Disabled setting exposed multiplayer or reason absent");
RefreshPolicy(null);Require(!Find("Мультиплеер").IsEnabled&&Visible<TextBlock>().Any(x=>x.Text?.Contains("Сеть не подтверждена.")==true),"Old/unknown setting exposed multiplayer or reason absent");
RefreshPolicy(true);Require(Find("Мультиплеер").IsEnabled,"Enabled setting hidden");
Set("gtaNetworkAt",DateTimeOffset.UtcNow.AddSeconds(-16));((Action)type.GetField("refreshGtaAvailability",flags)!.GetValue(guest)!)();
Require(!Find("Мультиплеер").IsEnabled,"Stale setting exposed multiplayer");
var pollGame=(Action<bool>)type.GetField("pollGta",flags)!.GetValue(guest)!;
int beforeCheck=statusChecks;
Set("nextGtaCheck",DateTimeOffset.UtcNow.AddSeconds(-31));pollGame(true);Frame("gta-background-status");
Require(statusChecks==beforeCheck+1&&Find("Мультиплеер").IsEnabled&&
    Visible<TextBlock>().Any(x=>x.Text?.Contains("Последний ответ в ")==true),"Visible card failed to renew a stale policy");
pollGame(true);pollGame(false);Require(statusChecks==beforeCheck+1,"Duplicate refresh or hidden poll");
viceLinkPolicy=false;pollGame(true);Frame("gta-focus-refresh");
Require(statusChecks==beforeCheck+2&&!Find("Мультиплеер").IsEnabled,"Policy remained enabled on focus return");
RefreshPolicy(true);
Open("Мультиплеер");Frame("gta-multiplayer-catalog");
var gtaLan=type.GetField("lanWindow",flags)!.GetValue(guest)!;
Require((int)gtaLan.GetType().GetField("current",flags)!.GetValue(gtaLan)! == 1,"Multiplayer did not open room catalog");
Require(((ComboBox)gtaLan.GetType().GetField("filter",flags)!.GetValue(gtaLan)!).SelectedItem as string==GuestLanGames.Label("gta6"),"Multiplayer catalog not filtered to GTA");
Require(playModes.Count==2,"Opening multiplayer catalog launched a game");
Require(!Visible<Button>().Any(b=>AutomationProperties.GetName(b)=="Найти мир Minecraft Java"||b.Content as string=="Найти мир Minecraft Java"),"Minecraft action leaked into GTA catalog");
Set("policyAt",DateTimeOffset.UtcNow-DeviceOpsDefaults.Agent.Timing.GuestPolicyLifetime);
Call("OpenProfile",false);
Require(type.GetField("accountPage",flags)!.GetValue(guest)==null&&
    ReferenceEquals(type.GetField("lanWindow",flags)!.GetValue(guest),gtaLan),"Expired policy allowed leaving the lobby for the guest profile");
PolicyHeartbeat();
Open("Мой профиль");
Frame("profile-after-lobby");
InternetPolicy(true);
Open("Подключения");
Frame("network");
NetworkChoices("Zapret","Zapret + WARP","Discord","YouTube");
Open("Включить Zapret");
Require(networkRequests.Count==3&&networkRequests[2]==("guest-network","zapret",grant.Token),
    "Signed-in action did not use authenticated networking");
InternetPolicy(false);
Require(GuestCheck()=='1'&&HasButton("Discord")&&ReferenceEquals(type.GetField("guestAccount",flags)!.GetValue(guest),grant),
    "Console revocation affected the signed-in guest");
Open("‹   Назад");
Open("Чат клуба");
Frame("club");
Require(!Find("Отправить").IsEnabled,"Blank club message");
Visible<TextBox>().Single(t=>t.MaxLength==300).Text="Привет!";Dispatcher.UIThread.RunJobs();
CheckHit("Отправить");
Open("‹   Назад");
Open("Мой FACEIT");
Frame("faceit");
Open("‹   Назад");
Set("preparing",true);
Call("Set","Загружаем базовую модель…");
Call("UpdateButtons");
((Action)type.GetField("refreshAccount",flags)!.GetValue(guest)!)();
Frame("home-loading");
Open("ИИ-помощник");
// Use the actual runtime snapshot and lease/pause/maintenance checks with synthetic byte counts.
var model=type.GetField("model",flags)!.GetValue(guest)!;
void Sample(AiModelProgress? sample){
    model.GetType().GetField("progress",flags)!.SetValue(model,sample);
    Call("UpdateButtons");
}
var download=new AiModelProgress("runtime-download",DateTimeOffset.UtcNow.AddSeconds(-30),42,100);
Sample(download);Frame("measured");
bool Measured()=>Visible<TextBlock>().Any(t=>t.Text?.Contains("42%")==true&&t.Text.Contains("до конца скачивания"));
Require(Measured()&&Visible<ProgressBar>().Any(b=>!b.IsIndeterminate&&b.Value==42),"Missing measured progress");
foreach(var guard in new[]{"manualPaused","poolEnabled","maintenanceActive","unloading"}){
    Set(guard,true);Call("UpdateButtons");
    Require(!Measured(),"Progress survived "+guard);
    Set(guard,false);
}
Set("policyAt",DateTimeOffset.MinValue);Call("UpdateButtons");
Require(!Measured(),"Expired lease displayed progress");
Set("policyAt",DateTimeOffset.UtcNow);
Sample(download with{StartedAt=DateTimeOffset.UtcNow.AddHours(-3)});
Require(!Measured(),"Stale bytes");
Sample(download with{BytesReceived=110});
Require(!Measured(),"Invalid bytes");
Sample(new("model-download",DateTimeOffset.UtcNow.AddSeconds(-9)));
Frame("download");
Require(Visible<TextBlock>().Any(t=>t.Text?.Contains("Скачиваем файлы")==true&&t.Text.Contains("прошло")&&!t.Text.Contains('%')),"Unknown download size must show elapsed time");
Set("preparing",false);Set("working",true);Sample(new("loading",DateTimeOffset.UtcNow.AddSeconds(-4)));
Call("Set","Загрузка модели · test…");
Frame("loading");
Require(Visible<TextBlock>().Any(t=>t.Text?.Contains("в память")==true),"Loading phase");
Sample(new("inference",DateTimeOffset.UtcNow.AddSeconds(-1)));
Call("Set","Готов к вопросам · test");
Frame("replying");
Require(Visible<TextBlock>().Any(t=>t.Text?.Contains("Готовим ответ")==true),"Answer phase");
Set("working",false);Sample(null);
Frame("assistant");
CheckHit("Быстрые действия");CheckHit("Выключить помощника");
Open("Быстрые действия");
Frame("quick");
CheckHit("Поставить таймер");
Open("Игры");
CheckHit("Играть вместе");
Open("На ПК");
CheckHit("Найти в интернете");
Open("Ещё");
CheckHit("Предложить идею");
KeyStroke(PhysicalKey.Escape);
CheckHit("Быстрые действия");
Open("Быстрые действия");
Open("Поставить таймер");
Frame("draft");
TextBox Input()=>Visible<TextBox>().Single();
Require(Input().Text=="Поставь таймер на ","Timer should only fill a draft");
Input().Text="Идея: Турнир на выходных";
Open("Отправить");
Frame("offer");
CheckHit("Подтвердить");CheckHit("Отмена");
Require(!Find("Отправить").IsEffectivelyEnabled,"Confirmation required");
window.Width=410;window.Height=185;Frame("compact-offer");
CheckHit("Подтвердить");CheckHit("Отмена");
window.Width=768;window.Height=364;Frame("offer-return");
Open("Отмена");
Frame("cancel");
Require(Visible<SelectableTextBlock>().Last().Text=="Действие отменено.","Cancelled proposal still active");
window.Width=380;window.Height=330;
Frame("small");
Open("Действия");
Frame("smallquick");
Open("К чату");
window.Width=768;window.Height=364;
Frame("resized");
Input().Text="Черновик";
Open("Назад");
Open("ИИ-помощник");
Frame("restored");
Require(Input().Text=="Черновик"&&Visible<SelectableTextBlock>().Any(t=>t.Text=="Идея: Турнир на выходных"),"Lost chat");
Require(type.GetField("pendingAction",flags)!.GetValue(guest)==null,"Restored a pending action");
// Feed only the presentation layer. User content cannot inject author boundaries.
var history=type.GetField("history",flags)!.GetValue(guest)!;
void Line(string body,bool mine)=>history.GetType().GetMethod("Add",flags)!.Invoke(history,[body,mine]);
history.GetType().GetMethod("Clear",flags)!.Invoke(history,null);
Input().Text="";
Line("Хочу поиграть с друзьями. С чего начать?",true);
Line("Откройте «Комнаты» в профиле и выберите игру. Можно создать свою комнату или присоединиться к друзьям.",false);
Line("А если я хочу сначала настроить мышь?",true);
Line("В Game Hub откройте «Экран и мышь».",false);
window.Width=1120;window.Height=620;
Frame("chat-wide");
window.Width=768;window.Height=398;
Frame("chat-player");
window.Width=390;window.Height=506;
Frame("chat-narrow");
var messages=Visible<SelectableTextBlock>().ToArray();
Require(messages.Length==4&&messages[0].TranslatePoint(default,host)!.Value.X>messages[1].TranslatePoint(default,host)!.Value.X,"Author alignment");
Line("Вы: пример\n\nПомощник F5: "+new string('Ж',580),true);
Frame("chat-wrap");
Require(Visible<SelectableTextBlock>().Count()==5,"Pasted text changed authors");
var scroll=Visible<ScrollViewer>().Single(v=>AutomationProperties.GetName(v)=="История разговора");
Require(scroll.Offset.Y+scroll.Viewport.Height>=scroll.Extent.Height-2&&scroll.Extent.Width<=scroll.Viewport.Width+1,"Long message overflow");
scroll.ScrollToHome();Frame("chat-reader");
Line("Ещё одна строка",false);
Frame("chat-reader");
Require(scroll.Offset.Y<2,"New answer interrupted reading");
window.Width=768;window.Height=364;
Frame("chat-resize");
// Drive visual states directly, never load a model or run a command.
foreach(string state in new[]{"manualPaused","working","preparing","unloading"}){
    Set(state,true);
    if(state=="manualPaused")Call("Set","Пауза · модель не загружена");
    Call("UpdateButtons");
    Open("Быстрые действия");
    Frame("shortcuts-"+state);
    Require(!Find("Узнать тариф").IsEffectivelyEnabled,"AI request available while "+state);
    CheckHit("Поставить таймер");
    Open("Игры");
    CheckHit("Мой профиль");CheckHit("Настройки в Game Hub");
    Require(!Find("Играть вместе").IsEffectivelyEnabled,"AI proposal available while "+state);
    Open("Ещё");
    CheckHit("Правила F5");CheckHit("Сайт LANGAME");
    Open("В клубе");Open("Поставить таймер");
    Require(Input().Text=="Поставь таймер на ","Timer draft lost while "+state);
    Input().Text="";Set(state,false);
    if(state=="manualPaused")Call("Set","Готов к вопросам");
    Call("UpdateButtons");
}
Set("manualPaused",true);Set("unloading",true);Call("UpdateButtons");
Frame("waiting");
Require(!Find("Выключаем…").IsEnabled,"Duplicate pause allowed");
Set("unloading",false);Call("Set","Выгрузка не подтверждена");Call("UpdateButtons");
Frame("error");
CheckHit("Включить помощника");
Require(Visible<TextBlock>().Any(t=>t.Text?.Contains("Не удалось проверить")==true),"Missing unload failure");
Set("manualPaused",false);Call("UpdateButtons");
Open("Быстрые действия");Open("Игры");Open("Настройки в Game Hub");Frame("assistant-to-settings");
var hubTabs=Visible<TabControl>().Single();
Require(hubTabs.SelectedItem is TabItem selectedTab&&AutomationProperties.GetName(selectedTab)=="Экран и мышь",
    "Settings shortcut did not open the preferences tab");
Open("‹   Назад");
void CheckConversation(string title,string first,string second){
    var lines=Visible<SelectableTextBlock>().ToArray();
    var left=lines.Single(t=>t.Text==first);var right=lines.Single(t=>t.Text==second);
    Require(left.TranslatePoint(default,host)!.Value.X<right.TranslatePoint(default,host)!.Value.X,title+" author alignment");
    Require(AutomationProperties.GetName(right)!.StartsWith(title=="club"?"Вы · ":"С этого ПК · ")&&AutomationProperties.GetName(left)!.StartsWith("Игрок · "),title+" author source");
    var input=Visible<TextBox>().Single(t=>t.MaxLength==300);
    var timeline=Visible<ScrollViewer>().Single(v=>AutomationProperties.GetName(v)==(title=="club"?"Чат клуба":"Чат комнаты"));
    Require(timeline.Viewport.Height>=24&&timeline.Extent.Width<=timeline.Viewport.Width+1,title+" clipped messages "+timeline.Viewport);
    Require(!Find("Отправить").IsEnabled,title+" blank message");
    input.Text="Черновик";Dispatcher.UIThread.RunJobs();
    Require(Find("Отправить").IsEnabled,title+" draft");
    CheckHit("Отправить");
    input.Text="";Dispatcher.UIThread.RunJobs();
    Require(input.Focus(NavigationMethod.Tab)&&input.TranslatePoint(new Point(0,input.Bounds.Height),host)!.Value.Y<=host.Bounds.Height,title+" composer");
}
window.Width=814;window.Height=389;
Open("Чат клуба");Frame("club-empty");
Require(Visible<TextBlock>().Any(t=>t.Text=="Кто сыграет вместе?"),"Club welcome");
Require(Chosen("Чат клуба"),"Club tab selection not exposed");
Open("Мой FACEIT");
Require(Chosen("Мой FACEIT")&&!Chosen("Чат клуба")&&!Visible<TextBox>().Any(t=>t.MaxLength==300),
    "Club chat remains active behind FACEIT");
Open("Чат клуба");
Require(Chosen("Чат клуба")&&Visible<TextBox>().Any(t=>t.MaxLength==300),"Club tab did not restore chat");
Open("‹   Назад");
clubMessages=[new("1","other","Pixel","Вы: Кто хочет сыграть?",now,"friend"),new("2","fixture","NightFox","Я с вами!",now)];
Open("Чат клуба");
foreach(var (w,h) in new[]{(814,389),(1280,575),(490,300),(410,159)}){
    window.Width=w;window.Height=h;Frame("club-"+w);
    CheckConversation("club",clubMessages[0].Text,clubMessages[1].Text);
}
Open("‹   Назад");
window.Width=782;window.Height=375;
Open("Комнаты");
Frame("rooms");
var lan=type.GetField("lanWindow",flags)!.GetValue(guest)!;
var lanType=lan.GetType();
object LanField(string name)=>lanType.GetField(name,flags)!.GetValue(lan)!;
void LanCall(string name,params object[] values)=>lanType.GetMethod(name,flags)!.Invoke(lan,values);
Require((int)LanField("current")==1,"Rooms shortcut should lead to the catalog");
LanCall("ResetFilters");Frame("room-catalog-all");
var access=(ComboBox)LanField("access");
var directory=(ListBox)LanField("rooms");
GuestLanRoomView[] CurrentRooms()=>(GuestLanRoomView[])LanField("roomRows");
Require(CurrentRooms().Length==5,"Expired room shown or current room absent");
access.SelectedIndex=1;Frame("room-catalog-open");
Require(CurrentRooms().Length==3&&CurrentRooms().All(GuestLanGames.OpenAdmission)&&CurrentRooms().Any(r=>r.Game=="gta6"&&r.Locked),"Open filter mismatch or transport lock removed");
access.SelectedIndex=2;Frame("room-catalog-private");
Require(CurrentRooms().Length==2&&CurrentRooms().All(r=>!GuestLanGames.OpenAdmission(r)),"Private filter mismatch");
// A synthetic accepted reply supplies a private endpoint only to the client;
// the normal guide does not show it and no clipboard mutation occurs.
access.SelectedIndex=0;directory.SelectedIndex=0;
var clipboard=window.Clipboard??throw new InvalidOperationException("Headless clipboard missing");
clipboard.SetTextAsync("fixture-sentinel").GetAwaiter().GetResult();
using(var reply=new HttpResponseMessage{Content=JsonContent.Create(new GuestLanJoin("cs2","192.168.10.11",27015,"fixture-receipt"))}){
    var show=(Task)lanType.GetMethod("ShowJoin",flags)!.Invoke(lan,[reply,"host-cs",false,null])!;
    for(int tries=0;!show.IsCompleted&&tries<100;tries++){Dispatcher.UIThread.RunJobs();Thread.Sleep(1);}
    Require(show.IsCompleted,"Join presentation did not complete");show.GetAwaiter().GetResult();
    var guide=(TextBlock)LanField("guide");
    Require(guide.Text?.Contains("192.168.")==false&&guide.Text.Contains("Steam"),"Endpoint exposed in guide or Steam instructions missing");
    Require((bool)lanType.GetMethod("CanCopyJoin",flags)!.Invoke(lan,null)!,"Fresh admitted connection not copyable");
    LanCall("RefreshPeerSelection");
    Frame("room-catalog-join");
    Require(clipboard.TryGetTextAsync().GetAwaiter().GetResult()=="fixture-sentinel","Join unexpectedly changed clipboard");
    Require(Find("Играть").IsEnabled,"CS2 launch action absent for fresh admitted join");
    Require(!Visible<Button>().Any(b=>AutomationProperties.GetName(b)=="Я в матче"),"Attendance offered before launch or manual connection");
    CheckHit("Играть");
    Find("Копировать команду").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
    Dispatcher.UIThread.RunJobs();
    Require(clipboard.TryGetTextAsync().GetAwaiter().GetResult()=="connect 192.168.10.11:27015","Explicit copy did not produce validated command");
    Require(Find("Я в матче").IsEnabled,"Manual attendance missing after explicit copy");
    Frame("room-catalog-manual");
    LanCall("MarkLobbyStale");
    Require(string.IsNullOrEmpty(guide.Text)&&!(bool)lanType.GetMethod("CanCopyJoin",flags)!.Invoke(lan,null)!,"Stale join remained copyable");
}
// A modern open GTA room remains transport-locked and admits only the selected instance.
void Complete(Task task){for(int tries=0;!task.IsCompleted&&tries<100;tries++){Dispatcher.UIThread.RunJobs();Thread.Sleep(1);}Require(task.IsCompleted,"Synthetic refresh timeout");task.GetAwaiter().GetResult();}
Complete((Task)lanType.GetMethod("Refresh",flags)!.Invoke(lan,null)!);
var gameFilter=(ComboBox)LanField("filter");gameFilter.SelectedItem=GuestLanGames.Label("gta6");access.SelectedIndex=1;directory.SelectedIndex=0;
Require(CurrentRooms() is [{Game:"gta6",Locked:true,OpenToClub:true}]&&!((TextBox)LanField("joinPassword")).IsVisible,"Open GTA showed password input or wrong room");
void InvokeButton(string label){Dispatcher.UIThread.RunJobs();Find(label).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));for(int tries=0;(bool)LanField("busy")&&tries<100;tries++){Dispatcher.UIThread.RunJobs();Thread.Sleep(1);}Require(!(bool)LanField("busy"),"Synthetic room action timeout");Dispatcher.UIThread.RunJobs();}
launchAccepted=false;
clipboard.SetTextAsync("fixture-sentinel").GetAwaiter().GetResult();InvokeButton("Играть");Frame("open-gta-admitted");
var transportField=(TextBox)LanField("friendCode");var openGuide=(TextBlock)LanField("guide");
Require(openJoinCalls==1&&transportField.Text==fixtureTransport&&transportField.PasswordChar!='\0'&&
    openGuide.Text?.Contains(fixtureTransport)==false&&openGuide.Text.Contains("192.168.")==false&&
    ((GuestLanJoin)LanField("receivedJoin")).OpenTransportPassword==null&&clipboard.TryGetTextAsync().GetAwaiter().GetResult()=="fixture-sentinel","Open GTA secret visibility, retention or automatic clipboard");
var launchHint=(TextBlock)LanField("guestLaunchHint");
var admissionStatus=(TextBlock)LanField("joinProgress");
var originalAdmission=admissionStatus.Text;
Require(admissionStatus.IsEffectivelyVisible&&originalAdmission?.Contains("Адрес получен")==true,"Missing admitted GTA status");
Frame("multiplayer-rejected");
Require(playModes.Last()==(true,true)&&launchHint.IsEffectivelyVisible&&launchHint.Text==blockedGame&&
    !Visible<TextBlock>().Any(x=>x.Text?.Contains("F11")==true),"Failed guest launch offered a connection or hid the refusal");
launchAccepted=true;
InvokeButton("Играть");Frame("multiplayer-confirmed");
Require(launchHint.IsEffectivelyVisible&&launchHint.Text?.Contains("F11")==true,"Verified launch missing current room instructions");
Require(!admissionStatus.IsEffectivelyVisible,"Window and admission states shown twice");
var starts=playModes.Count;
Complete((Task)lanType.GetMethod("RefreshLive",flags)!.Invoke(lan,null)!);
LanCall("Navigate",0);LanCall("Navigate",1);Frame("multiplayer-refreshed");
Require(launchHint.IsEffectivelyVisible&&launchHint.Text!.Contains("Server Browser")&&!Find("Играть").IsEnabled,
    "Refresh or page switch lost F11 guidance or enabled duplicate launch");
InvokeButton("Играть");
Require(playModes.Count==starts,"A running game accepted a second launch");
foreach(var phaseName in new[]{"GameProcess","Restoring","SaveDecision"}){
    Phase(phaseName);LanCall("RefreshPeerSelection");
    Require(launchHint.Text?.Contains("F11")==false&&!Find("Играть").IsEnabled,"Background game or restoration misreported");
    Require(admissionStatus.IsEffectivelyVisible&&admissionStatus.Text==originalAdmission,
        "An old GTA window confirmation survived "+phaseName);
}
Phase("Free");LanCall("RefreshPeerSelection");
Require(Find("Играть").IsEnabled&&!launchHint.IsVisible,"A recovered game cannot restart");
Require(admissionStatus.IsEffectivelyVisible&&admissionStatus.Text==originalAdmission,
    "A closed GTA window still appears confirmed in the room");
InvokeButton("Копировать пароль");Require(clipboard.TryGetTextAsync().GetAwaiter().GetResult()==fixtureTransport,"Explicit admitted GTA copy missing");
// Replace the exact host room before copying: fresh lobby check revokes the old display, without touching clipboard.
roomDirectory=roomDirectory.Select(x=>x.HostId==openHost?x with{RoomInstance=Guid.NewGuid().ToString("N")}:x).ToArray();
clipboard.SetTextAsync("fixture-sentinel").GetAwaiter().GetResult();InvokeButton("Копировать пароль");
Require(string.IsNullOrEmpty(transportField.Text)&&clipboard.TryGetTextAsync().GetAwaiter().GetResult()=="fixture-sentinel","Replaced room secret remained copyable");
directory.SelectedIndex=0;replaceOnReply=true;InvokeButton("Играть");
Require(openJoinCalls==2&&string.IsNullOrEmpty(transportField.Text)&&clipboard.TryGetTextAsync().GetAwaiter().GetResult()=="fixture-sentinel","Stale response disclosed an old room secret");
replaceOnReply=false;
// Friend invitations must bind their admitted transport credential to the
// exact GTA room instance, including an open room replaced on the same host.
var friendInstance=roomDirectory.Single(x=>x.HostId==openHost).RoomInstance!;
clipboard.SetTextAsync("fixture-sentinel").GetAwaiter().GetResult();
using(var friendReply=new HttpResponseMessage{Content=JsonContent.Create(new GuestLanJoin("gta6","192.168.10.11",27460,Guid.NewGuid().ToString("N"),ViceLinkPassword:fixtureTransport,RoomInstance:friendInstance))})
    Complete((Task)lanType.GetMethod("ShowJoin",flags)!.Invoke(lan,[friendReply,openHost,true,null])!);
Require(transportField.Text==fixtureTransport&&clipboard.TryGetTextAsync().GetAwaiter().GetResult()=="fixture-sentinel","Friend admission unavailable or copied automatically");
Frame("friend-gta-admitted");
Require(((Control)LanField("friendAccess")).IsEffectivelyVisible,"Friend password control not rendered");
roomDirectory=roomDirectory.Select(x=>x.HostId==openHost?x with{RoomInstance=Guid.NewGuid().ToString("N")}:x).ToArray();
// No intervening polling: the explicit copy itself must revalidate the instance.
InvokeButton("Копировать пароль");
Require(string.IsNullOrEmpty(transportField.Text)&&clipboard.TryGetTextAsync().GetAwaiter().GetResult()=="fixture-sentinel","Friend credential from replaced open room remained copyable");
var privateInstance=Guid.NewGuid().ToString("N");
roomDirectory=roomDirectory.Select(x=>x.HostId=="host-gta"?x with{RoomInstance=privateInstance}:x).ToArray();
Complete((Task)lanType.GetMethod("Refresh",flags)!.Invoke(lan,null)!);
using(var privateFriendReply=new HttpResponseMessage{Content=JsonContent.Create(new GuestLanJoin("gta6","192.168.10.11",27460,Guid.NewGuid().ToString("N"),ViceLinkPassword:fixtureTransport,RoomInstance:privateInstance))})
    Complete((Task)lanType.GetMethod("ShowJoin",flags)!.Invoke(lan,[privateFriendReply,"host-gta",true,null])!);
Require(transportField.Text==fixtureTransport&&clipboard.TryGetTextAsync().GetAwaiter().GetResult()=="fixture-sentinel","Modern private friend password unavailable or copied automatically");
Frame("friend-gta-private-admitted");
Require(((Control)LanField("friendAccess")).IsEffectivelyVisible,"Private friend password control not rendered");
InvokeButton("Копировать пароль");
Require(clipboard.TryGetTextAsync().GetAwaiter().GetResult()==fixtureTransport,"Valid private friend explicit copy unavailable");
clipboard.SetTextAsync("fixture-sentinel").GetAwaiter().GetResult();
roomDirectory=roomDirectory.Select(x=>x.HostId=="host-gta"?x with{RoomInstance=Guid.NewGuid().ToString("N")}:x).ToArray();
Complete((Task)lanType.GetMethod("Refresh",flags)!.Invoke(lan,null)!);
Require(string.IsNullOrEmpty(transportField.Text)&&!((Control)LanField("friendAccess")).IsEffectivelyVisible,"Friend credential from replaced private room remained visible after refresh");
using(var legacyFriendReply=new HttpResponseMessage{Content=JsonContent.Create(new GuestLanJoin("gta6","192.168.10.11",27460,Guid.NewGuid().ToString("N"),ViceLinkPassword:fixtureTransport))})
    Complete((Task)lanType.GetMethod("ShowJoin",flags)!.Invoke(lan,[legacyFriendReply,"host-gta",true,null])!);
Require(string.IsNullOrEmpty(transportField.Text)&&clipboard.TryGetTextAsync().GetAwaiter().GetResult()=="fixture-sentinel","Legacy friend reply without instance exposed unverified credential");
LanCall("ResetFilters");
var obsolete=new GuestLanInvitation(Guid.NewGuid().ToString("N"),"Steve","minecraft",DateTimeOffset.UtcNow.AddMinutes(1),"host-mc","Мир друзей");
roomInvites=[obsolete];
Complete((Task)lanType.GetMethod("Refresh",flags)!.Invoke(lan,null)!);
roomInvites=[];
InvokeButton("Принять и играть");
Require(((TextBlock)LanField("status")).Text?.Contains("Приглашение или комната")==true,"Obsolete invitation not rejected before launch");
using(var mcReply=new HttpResponseMessage{Content=JsonContent.Create(new GuestLanJoin("minecraft","192.168.10.11",34567,"fixture"))})
    Complete((Task)lanType.GetMethod("ShowJoin",flags)!.Invoke(lan,[mcReply,"host-mc",false,null])!);
Require(openGuide.Text?.Contains("1.21.1")==true&&openGuide.Text.Contains("NightFox")&&!openGuide.Text.Contains("192.168."),
    "Mismatched or missing world version, guest nickname or address disclosure");
LanCall("ClearJoin");
LanCall("Navigate",2);
var editorGame=(ComboBox)LanField("game");
var roomName=(TextBox)LanField("name");
var locked=(CheckBox)LanField("locked");
var ready=(CheckBox)LanField("confirmHost");
var password=(TextBox)LanField("password");
roomName.Text="Тест · лобби";Frame("room-invalid");
Require(((TextBlock)LanField("nameError")).IsEffectivelyVisible&&AutomationProperties.GetName(roomName)=="Название"&&
    AutomationProperties.GetAutomationId(roomName)=="RoomName","Inline validation or field accessibility missing");
roomName.Text="Тест - лобби";
Require(!((TextBlock)LanField("nameError")).IsVisible,"Valid title rejected");
locked.IsChecked=ready.IsChecked=true;password.Text="fixture";
editorGame.SelectedItem="minecraft";Frame("room-minecraft");
Require(roomName.Text=="Моя комната"&&string.IsNullOrEmpty(password.Text)&&locked.IsChecked!=true&&ready.IsChecked!=true,
    "Game switch leaked the title, password or readiness");
var versionChoice=(ComboBox)LanField("mcVersion");
versionChoice.SelectedItem="Другая версия…";
((TextBox)LanField("versionInput")).Text="1.21.1";
InvokeButton("Строительство");
var chosen=(GuestGamePreset)lanType.GetMethod("Preset",flags)!.Invoke(lan,null)!;
Require(chosen.Minecraft is {Version:"1.21.1",Mode:"creative"}&&Visible<TextBlock>().Count(t=>t.Text=="✓")==1,
    "Minecraft version lost after quick preset or selection not marked");
Require((string?)lanType.GetMethod("ActiveMinecraftNick",flags)!.Invoke(lan,null)=="NightFox","Guest nickname missing");
Set("guestAccount",grant with{Token=new string('b',64),Profile=new("other","Alex")});
Require(lanType.GetMethod("ActiveMinecraftNick",flags)!.Invoke(lan,null)==null,"Previous session retained a guest identity");
Set("guestAccount",grant);
foreach(var gameId in new[]{"minecraft","dota2","cs2","gta6"}){
    editorGame.SelectedItem=gameId;
    foreach(var width in new[]{490,782,1210}){
        window.Width=width;window.Height=width==1210?680:375;Frame($"room-editor-{gameId}-{width}");
        Require(!Visible<TextBox>().Any(t=>AutomationProperties.GetName(t)=="Порт"),"Manual port input exposed");
        Require(Visible<TextBlock>().Count(t=>t.Text=="✓")==1,"Default preset not uniquely marked for "+gameId);
    }
}
Frame("open-gta-host-opt-in");
var optIn=(CheckBox)LanField("openGta");var privatePassword=(TextBox)LanField("gtaPrivatePassword");
Require(optIn.IsChecked!=true&&privatePassword.IsEnabled&&privatePassword.PasswordChar!='\0',"Private GTA not default or password unmasked");
privatePassword.Text=fixtureTransport;optIn.IsChecked=true;
Require(!privatePassword.IsEnabled&&string.IsNullOrEmpty(privatePassword.Text),"Open GTA retained custom private password");
Frame("open-gta-host-selected");
LanCall("Navigate",4);

foreach(var (w,h) in new[]{(782,375),(1280,575),(490,300),(410,159)}){
    window.Width=w;window.Height=h;Frame("room-"+w);
    CheckConversation("room",roomMessages[0].Text,roomMessages[1].Text);
}
window.Width=768;window.Height=364;Frame("room-resize");
Open("Мой профиль");
Frame("returned");
CheckHit("ИИ-помощник");
// A synthetic admin grant can only see admin shortcuts, never the guest's conversation.
Call("SetAdministratorMode",true);
var admin=(Border)type.GetProperty("AdminChatHost",flags)!.GetValue(guest)!;
var shell=new Grid{Children={admin}};
window.Content=shell;
Call("OpenAdminChat",(Func<bool>)(()=>true),(Action<bool>)(_=>{}));
host=shell;
Frame("admin");
Require(!Visible<SelectableTextBlock>().Any(t=>t.Text?.Contains("Турнир")==true),"Guest text in admin conversation");
Open("Быстрые действия");
Frame("admin-quick");
Require(!Visible<Button>().Any(b=>AutomationProperties.GetName(b)=="Позвать администратора"),"Guest action in admin menu");
CheckHit("Найти в интернете");
Call("CloseAdminChat");
Require(unexpected.Count==0,"Unexpected request: "+string.Join(",",unexpected));
window.Close();
Console.WriteLine("PASS: real Avalonia GuestHost, fit/scroll, hit targets, keyboard, shortcuts, cancellation and chat restoration");
