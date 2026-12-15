using Avalonia;
using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;

namespace F5.AgentInternal;

// Local user-requested timer. No model, network, background polling or process automation.
internal sealed class GuestTimer {
    internal record Command(string Kind,int Seconds=0);
    static readonly Regex StartPattern=new(@"(?i)^\s*(?:пожалуйста,?\s*)?(?:(?:поставь(?:те)?|установи(?:те)?|запусти(?:те)?|создай(?:те)?|включи(?:те)?)\s+)?таймер\s+(?:на\s+)?(.{1,80})\s*[.!]?\s*$",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
    static readonly Regex CancelPattern=new(@"(?i)^\s*(?:пожалуйста,?\s*)?(?:отмени(?:те)?|останови(?:те)?|закрой(?:те)?|убери(?:те)?)\s+таймер\s*[.!]?\s*$",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
    static readonly Regex StatusPattern=new(@"(?i)^\s*(?:сколько\s+осталось\s+(?:на|до)\s+таймере?|покажи(?:те)?\s+таймер|таймер)\s*[.!?]?\s*$",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
    static readonly Regex DurationPattern=new(@"(?i)\G\s*(\d{1,5})\s*(час(?:а|ов)?|ч|минут(?:а|ы)?|мин|м|секунд(?:а|ы)?|сек|с)(?=\s|$)\s*",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
    internal static Command? Parse(string? question){
        if(string.IsNullOrWhiteSpace(question)||question.Length>200)return null;
        try{
            if(CancelPattern.IsMatch(question))return new("cancel");
            if(StatusPattern.IsMatch(question))return new("status");
            var match=StartPattern.Match(question);if(!match.Success)return null;
            var input=match.Groups[1].Value.Trim().TrimEnd('.','!').Trim();int position=0,total=0;var units=new HashSet<int>();
            while(position<input.Length){
                var part=DurationPattern.Match(input,position);
                if(!part.Success||part.Index!=position||!int.TryParse(part.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out int n))return new("invalid");
                string unit=part.Groups[2].Value.ToLowerInvariant();int factor=unit.StartsWith("ч")?3600:unit.StartsWith("м")?60:1;
                if(!units.Add(factor)||n>86400/factor)return new("invalid");
                total+=n*factor;if(total>86400)return new("invalid");position+=part.Length;
            }
            return total is >=1 and <=86400?new("start",total):new("invalid");
        }catch(RegexMatchTimeoutException){return null;}
    }
    readonly DispatcherTimer tick=new(){Interval=TimeSpan.FromMilliseconds(250)};
    readonly DispatcherTimer finished=new(){Interval=TimeSpan.FromSeconds(5)};
    Border? badge;
    TextBlock? value;
    Button? close;
    Action<bool>? notify;
    bool obscured,complete;
    long end;
    int displayed=-1;
    bool Running=>end!=0;
    internal GuestTimer(){tick.Tick+=(_,_)=>Refresh();finished.Tick+=(_,_)=>Stop();}
    internal static int Remaining(long end,long now,long frequency)=>end<=now?0:(int)Math.Min(86400,Math.Ceiling((end-now)/(double)frequency));
    internal static string Format(int seconds)=>seconds>=3600
        ?string.Create(CultureInfo.InvariantCulture,$"{seconds/3600:00}:{seconds/60%60:00}:{seconds%60:00}")
        :string.Create(CultureInfo.InvariantCulture,$"{seconds/60:00}:{seconds%60:00}");
    int Seconds=>Remaining(end,Stopwatch.GetTimestamp(),Stopwatch.Frequency);
    internal string Handle(Command cmd){
        switch(cmd.Kind){
            case "start" when cmd.Seconds is >=1 and <=86400:
                Start(cmd.Seconds);return "Таймер на "+Format(cmd.Seconds)+" запущен. Отсчёт виден вверху окна F5. Кнопка × останавливает таймер.";
            case "cancel":
                if(!Running)return "Активного таймера нет.";
                Stop();return "Таймер остановлен.";
            case "status":
                return !Running?"Активного таймера нет.":Seconds==0?"Время вышло.":"Осталось "+Format(Seconds)+".";
            default:
                return "Укажите время от 1 секунды до 24 часов, например «Поставь таймер на 15 минут» или «Таймер на 1 час 30 минут».";
        }
    }
    // One control for all pages. The countdown is independent of the window and chat lifetime.
    internal Control Header(Action<bool> alert){
        if(badge!=null)return badge;
        notify=alert;
        var clock=new Avalonia.Controls.Shapes.Path{
            Width=16,Height=16,Stretch=Stretch.Uniform,Stroke=GuestPortalUi.Accent,StrokeThickness=1.8,
            Data=Geometry.Parse("M12 5 A8 8 0 1 1 12 21 A8 8 0 1 1 12 5 M9 2 H15 M12 9 V13 L15 15"),
            VerticalAlignment=VerticalAlignment.Center,IsHitTestVisible=false
        };
        value=GuestPortalUi.Text("",13,strong:true);
        value.VerticalAlignment=VerticalAlignment.Center;
        value.TextWrapping=TextWrapping.NoWrap;
        close=Ui.CaptionButton("×","Остановить таймер");
        close.Background=Brushes.Transparent;close.BorderThickness=new(0);close.Width=27;close.Height=28;
        close.Click+=(_,_)=>Stop();
        badge=new Border{
            IsVisible=false,CornerRadius=new(10),Background=GuestPortalUi.Field,Padding=new(9,2,2,2),
            Child=new StackPanel{Orientation=Orientation.Horizontal,Spacing=6,Children={clock,value,close}}
        };
        if(Running)Render(Seconds);
        return badge;
    }
    void Start(int seconds){
        Stop();
        end=Stopwatch.GetTimestamp()+(long)seconds*Stopwatch.Frequency;
        Refresh();
        if(!complete)tick.Start();
    }
    void Render(int seconds){
        if(badge==null||value==null||close==null)return;
        displayed=seconds;
        value.Text=seconds>0?Format(seconds):"Время вышло";
        value.Foreground=seconds>0?GuestPortalUi.Ink:Brush.Parse("#FF9A82");
        AutomationProperties.SetName(value,"Таймер · "+value.Text);
        var label=seconds>0?"Остановить таймер":"Закрыть таймер";
        ToolTip.SetTip(close,label);AutomationProperties.SetName(close,label);
        badge.IsVisible=true;
    }
    void Refresh(){
        if(!Running||complete)return;
        var seconds=Seconds;
        if(seconds!=displayed)Render(seconds);
        if(seconds>0)return;
        complete=true;tick.Stop();ShowCompletion();
    }
    void ShowCompletion(){
        // Administrator notices take priority. Resume the five-second alert when they close.
        finished.Stop();
        if(!obscured)finished.Start();
        notify?.Invoke(!obscured);
    }
    internal void Obscure(bool hide){
        if(obscured==hide)return;
        obscured=hide;
        if(complete)ShowCompletion();
    }
    internal void Stop(){
        tick.Stop();finished.Stop();
        if(badge!=null)badge.IsVisible=false;
        var wasComplete=complete;
        end=0;displayed=-1;complete=false;
        if(wasComplete)notify?.Invoke(false);
    }
    internal static void SelfTest(){
        void Assert(bool ok){if(!ok)throw new InvalidOperationException("Guest timer contract failed");}
        Assert(Parse("Поставь таймер на 15 минут")==new Command("start",900));
        Assert(Parse("Таймер на 1 час 30 минут")==new Command("start",5400));
        Assert(Parse("Установи таймер на 30 сек.")==new Command("start",30));
        Assert(Parse("Отмени таймер")==new Command("cancel")&&Parse("Покажи таймер")==new Command("status"));
        Assert(Parse("таймер на 0 минут")?.Kind=="invalid"&&Parse("таймер на 25 часов")?.Kind=="invalid"&&Parse("таймер на 1 час 2 часа")?.Kind=="invalid");
        Assert(Parse("таймер на 24 часа")==new Command("start",86400)&&Parse("Не ставь таймер на 5 минут")==null);
        Assert(Remaining(1000,0,100)==10&&Remaining(1000,901,100)==1&&Remaining(1000,1001,100)==0);
        Assert(Format(5400)=="01:30:00"&&Format(65)=="01:05"&&Format(86400)=="24:00:00");
        Console.WriteLine("PASS: local timer parsing, bounds, monotonic countdown and cancellation");
    }
}
