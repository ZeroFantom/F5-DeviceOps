using System.Linq.Expressions;
using System.Net.Http.Json;
using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using F5.Shared;
using FluentAvalonia.Styling;
using Defaults = F5.Shared.DeviceOpsDefaults.Agent.GameHub;

AppBuilder.Configure<Application>().With(new Avalonia.Media.FontManagerOptions{DefaultFamilyName=OperatingSystem.IsWindows()?"Segoe UI":"DejaVu Sans"}).UseSkia().UseHeadless(new(){UseHeadlessDrawing=false}).SetupWithoutStarting();
Application.Current!.RequestedThemeVariant=Avalonia.Styling.ThemeVariant.Dark;
Application.Current.Styles.Add(new FluentAvaloniaTheme{CustomAccentColor=Avalonia.Media.Color.Parse("#BCAEFF")});
const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
var type=Assembly.Load("F5.Agent").GetType("F5.AgentInternal.GuestGameHubWindow",true)!;
type.Assembly.GetType("F5.AgentInternal.GuestMouseTuning",true)!.GetMethod("SelfTest",BindingFlags.Static|BindingFlags.NonPublic)!.Invoke(null,null);
var ctor=type.GetConstructors(flags).Single();
var runType=ctor.GetParameters()[2].ParameterType;
var invoke=runType.GetMethod("Invoke")!;
var parameters=invoke.GetParameters().Select(p=>Expression.Parameter(p.ParameterType)).ToArray();
int runCalls=0;
const string denied="Синтетический отказ проверки";
Action recordAction=()=>runCalls++;
var resultType=invoke.ReturnType.GetGenericArguments().Single();
var fakeResult=Activator.CreateInstance(resultType,false,denied)!;
var reply=typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(resultType).Invoke(null,[fakeResult])!;
var run=Expression.Lambda(runType,Expression.Block(Expression.Invoke(Expression.Constant(recordAction)),Expression.Constant(reply,invoke.ReturnType)),parameters).Compile();
var incoming=GuestGameHubCatalog.Default("cs2") with {Width=1280,Height=960,Hz=144,Dpi=1600,PollingRate=500,PointerSpeed=8,Sensitivity=0.75};
const string code="ABCD-ABCD-ABCD-ABCD-ABCD-ABCD";
int issue=0,redeem=0;bool allowed=true;
Task<HttpResponseMessage> Send(HttpMethod method,string path,object? body){
    Require(method==HttpMethod.Post,"Fixture permits no unrelated HTTP calls");
    if(path==Defaults.IssueCode){
        Require(body is GuestGamingIssue {Confirmed:true} request&&GuestGameHubCatalog.Valid(request.Profile),"Issue must keep validated confirmed profile contract");
        issue++;return Task.FromResult(new HttpResponseMessage{Content=JsonContent.Create(new GuestGamingCode(code,DateTimeOffset.UtcNow.AddMinutes(5)))});
    }
    if(path==Defaults.RedeemCode){
        Require(body is GuestGamingRedeem {Confirmed:true,Code:code},"Redeem must keep exact confirmed code contract");
        redeem++;return Task.FromResult(new HttpResponseMessage{Content=JsonContent.Create(incoming)});
    }
    throw new InvalidOperationException("Unexpected synthetic HTTP path");
}
var hub=(UserControl)ctor.Invoke([(Func<bool>)(()=>allowed),(Func<HttpMethod,string,object?,Task<HttpResponseMessage>>)Send,run,(Action)(()=>{})]);
var tabs=(TabControl)type.GetField("tabs",flags)!.GetValue(hub)!;
var window=new Window{Content=hub,Width=784,Height=529};
if(args.Length>0)Directory.CreateDirectory(args[0]);
window.Show();
void Frame(string? name=null){
    Dispatcher.UIThread.RunJobs();
    using var layout=window.CaptureRenderedFrame();
    Dispatcher.UIThread.RunJobs();
    using var bitmap=window.CaptureRenderedFrame()!;
    if(name!=null&&args.Length>0)bitmap.Save(Path.Combine(args[0],name+".png"));
}
void Require(bool ok,string reason){if(!ok)throw new InvalidOperationException(reason);}
IEnumerable<T> Visible<T>() where T:Control=>hub.GetVisualDescendants().OfType<T>().Where(v=>v.IsEffectivelyVisible);
string? Name(Control control)=>AutomationProperties.GetName(control)??(control is ContentControl c?c.Content as string??(c.Content as TextBlock)?.Text:null);
Button FindButton(string name)=>Visible<Button>().Single(b=>Name(b)==name);
Expander Extra(string name)=>Visible<Expander>().Single(e=>AutomationProperties.GetName(e)==name||e.Header as string==name||(e.Header as TextBlock)?.Text==name);
TextBox Box(string name)=>Visible<TextBox>().Single(b=>Name(b)==name);
void Click(string name){var b=FindButton(name);Require(b.IsEffectivelyEnabled,"Disabled action "+name);b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Frame();}
void CheckNoHorizontalScroll(){Require(Visible<ScrollViewer>().All(v=>v.Extent.Width<=v.Viewport.Width+2),"Horizontal scroll in player settings");}
GuestGamingProfile Profile()=>(GuestGamingProfile)type.GetMethod("Profile",flags)!.Invoke(hub,null)!;
void Select(int index){tabs.SelectedIndex=index;Frame();}
void PumpUntil(Func<bool> done){for(int i=0;i<60&&!done();i++){Thread.Sleep(10);Frame();}Require(done(),"Synthetic operation did not complete");}
Require(tabs.SelectedItem is TabItem first&&Name(first)=="Справочник","Normal Game Hub entry must keep the game library");
Require(tabs.Items.Cast<TabItem>().Select(Name).SequenceEqual(new[]{"Справочник","Экран и мышь","Диагностика","Перенос"}),
    "Game Hub tabs must have unambiguous accessible names");
type.GetMethod("ShowPreferences",flags)!.Invoke(hub,null);Frame();
Require(tabs.SelectedIndex==1,"Preferences action must select the editor");
Require(Visible<Expander>().Any(e=>Name(e)=="Подробности экрана"),"Screen details must be collapsed initially");
Require(Visible<Expander>().Any(e=>Name(e)=="Настройки Windows"),"Local mouse setting must be distinct from preferences");
Require(Visible<Expander>().All(e=>!e.IsExpanded),"Technical details must not dominate the player view");
Require(Visible<TextBlock>().Any(x=>x.Text?.Contains("Предпочтения",StringComparison.OrdinalIgnoreCase)==true),"Draft must be labelled as preferences");
Require(!Visible<TextBlock>().Any(x=>x.Text?.Contains("Тренировка:")==true),"Long game guide must be collapsed");
Require(Visible<Button>().Any(b=>Name(b)=="Пробно изменить экран"),"Primary screen action missing");
Require(Visible<TextBlock>().Any(x=>x.Text=="Сейчас на ПК")&&Visible<TextBlock>().Any(x=>x.Text=="Мой профиль"),
    "Current and preferred device values must be kept separate");
Require(Visible<Button>().Count(b=>Name(b)?.StartsWith("Указатель ·")==true)==3,"Three pointer presets missing");
var choiceType=type.GetNestedType("ModeChoice",BindingFlags.NonPublic)!;
object Screen(int w,int h,int hz)=>Activator.CreateInstance(choiceType,w,h,hz)!;
var fixture=Array.CreateInstance(choiceType,4);
fixture.SetValue(Screen(2560,1440,240),0);
fixture.SetValue(Screen(1920,1080,180),1);
fixture.SetValue(Screen(1280,720,360),2);
fixture.SetValue(Screen(800,600,600),3);
type.GetMethod("RenderReadings",flags)!.Invoke(hub,[fixture.GetValue(0),fixture,10]);
Frame("screen-measured");
Require(Visible<Button>().Count(b=>Name(b)?.StartsWith("Экран ·")==true)==3&&
    Visible<TextBlock>().Any(x=>x.Text?.Contains("2560 × 1440 · 240 Гц")==true)&&Profile().Width==1920,
    "Measured display or supported mode limits not respected");
Click("Указатель · Точно · 6");
Click("Экран · 1280 × 720 · 360 Гц");
Require(Profile() is { PointerSpeed:6,Width:1280,Hz:360 }&&runCalls==0,"Quick choices must edit only draft fields");
Click("Экран · 1920 × 1080 · 180 Гц");
Require(!FindButton("Пробно изменить скорость").IsEffectivelyEnabled&&
    !string.IsNullOrEmpty(AutomationProperties.GetHelpText(FindButton("Пробно изменить скорость"))),"Permission refusal missing for pointer");
foreach(var (w,h) in new[]{(784,529),(1160,680),(480,450)}){
    window.Width=w;window.Height=h;Frame("screen-"+w);CheckNoHorizontalScroll();
}
window.Width=784;window.Height=529;Frame();
Extra("Подробности экрана").IsExpanded=true;Frame();
Require(Box("Желаемая ширина").Text=="1920","Advanced width preserved");
Extra("Подробности экрана").IsExpanded=false;
Extra("Настройки Windows").IsExpanded=true;Frame();
Require(Visible<Button>().Any(b=>Name(b)=="Проверить скорость указателя"),"Windows pointer read lost");
Require(Visible<Button>().Any(b=>Name(b)=="Вернуть исходные параметры мыши F5"),"Windows mouse restore lost");
Extra("Настройки Windows").IsExpanded=false;
Select(3);
Require(Visible<Expander>().All(e=>!e.IsExpanded),"JSON must remain optional");
Require(!Visible<TextBox>().Any(b=>b.AcceptsReturn),"Raw JSON is visible by default");
Require(Visible<Button>().Any(b=>Name(b)=="Создать код переноса")&&Visible<Button>().Any(b=>Name(b)=="Получить настройки"),"Source/destination paths missing");
foreach(var (w,h) in new[]{(784,529),(1160,680),(480,450)}){
    window.Width=w;window.Height=h;Frame("transfer-"+w);CheckNoHorizontalScroll();
}
window.Width=784;window.Height=529;Frame();
allowed=false;Click("Создать код переноса");Require(issue==0,"Denied issuance reached transport");allowed=true;
Click("Создать код переноса");PumpUntil(()=>issue==1&&Box("Созданный код переноса").Text==code);
Require(Box("Созданный код переноса").IsReadOnly&&string.IsNullOrEmpty(Box("Код с другого ПК").Text),"Source code leaked into destination input");
foreach(var invalid in new[]{"","short",new string('X',24),"1234-ABCD-EFGH-1234-ABCD-EFGH"}){
    Box("Код с другого ПК").Text=invalid;
    Require(!FindButton("Получить настройки").IsEnabled&&redeem==0,"Invalid code enabled redemption");
}
Box("Код с другого ПК").Text=code;Click("Получить настройки");PumpUntil(()=>redeem==1&&tabs.SelectedIndex==1);
Require(Profile()==incoming&&runCalls==0,"Transfer must only fill reviewed preferences");
Frame("received");Select(3);
Extra("Дополнительно · обмен текстом JSON").IsExpanded=true;Frame();
var json=Visible<TextBox>().Single(x=>x.AcceptsReturn);
Click("Экспорт JSON");Require(GuestGameHubCatalog.Import(json.Text)==incoming,"JSON export lost preferences");
var second=incoming with{Dpi=800,Width=1920,Height=1080};json.Text=GuestGameHubCatalog.Export(second);
Click("Импорт JSON");PumpUntil(()=>tabs.SelectedIndex==1);
Require(Profile()==second&&runCalls==0,"JSON import must only fill preferences");
Require(issue==1&&redeem==1,"Unexpected transfer replay");
void Permissions(bool automation,bool display,bool peripheral){
    type.GetMethod("RefreshPermissions",flags)!.Invoke(hub,[automation,display,peripheral]);Frame();
}
Select(0);
Require(FindButton("Проверить наличие игры").IsEffectivelyEnabled,"Game inventory action missing");
Select(2);
Permissions(false,false,false);
Require(!FindButton("Проверить компьютер").IsEffectivelyEnabled&&FindButton("Начать тест сигнала").IsEffectivelyEnabled&&
    Visible<TextBlock>().Any(t=>t.Text?.Contains("отключена правилами клуба")==true),"Known denial must not disable independent microphone");
Permissions(true,false,false);
Click("Проверить компьютер");
var report=Box("Результат проверки компьютера");
Require(report.Text==denied&&runCalls==1&&!Visible<TextBlock>().Any(t=>t.Text==denied),"Doctor refusal duplicated or missing");
var diagnosticGame=Visible<ComboBox>().Single(b=>Name(b)=="Игра");
diagnosticGame.SelectedIndex=diagnosticGame.SelectedIndex==0?1:0;Frame();
Require(string.IsNullOrEmpty(report.Text),"Doctor result leaked to another game");
allowed=false;Click("Проверить компьютер");allowed=true;
Select(3);
Require(!Visible<TextBlock>().Any(t=>t.Text?.Contains("Нет свежего разрешения")==true||t.Text==denied),"Status leaked across tabs");
Select(1);
Require(!FindButton("Пробно изменить экран").IsEffectivelyEnabled,"Display permission ignored");
Permissions(true,true,false);
Require(FindButton("Пробно изменить экран").IsEffectivelyEnabled,"Live permission change ignored");
var ids=Visible<Expander>().Select(AutomationProperties.GetAutomationId).ToArray();
Require(ids.Length==4&&ids.Distinct().Count()==4&&ids.All(id=>id?.StartsWith("GameHub.")==true),"Duplicate expandable section ids");
((IDisposable)hub).Dispose();window.Close();
Console.WriteLine("PASS: Game Hub responsive preferences, optional technical fields and JSON, synthetic transfer review without device actions");
