using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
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
    PixelPoint? anchor; bool obscured;
    Window? window; TextBlock? value,caption; Button? close; long end; bool complete;
    internal GuestTimer(){tick.Tick+=(_,_)=>Refresh();finished.Tick+=(_,_)=>Stop();}
    internal static int Remaining(long end,long now,long frequency)=>end<=now?0:(int)Math.Min(86400,Math.Ceiling((end-now)/(double)frequency));
    internal static string Format(int seconds)=>seconds>=3600
        ?string.Create(CultureInfo.InvariantCulture,$"{seconds/3600:00}:{seconds/60%60:00}:{seconds%60:00}")
        :string.Create(CultureInfo.InvariantCulture,$"{seconds/60:00}:{seconds%60:00}");
    int Seconds=>Remaining(end,Stopwatch.GetTimestamp(),Stopwatch.Frequency);
    internal string Handle(Command cmd){
        switch(cmd.Kind){
            case "start" when cmd.Seconds is >=1 and <=86400:
                Start(cmd.Seconds);return "Таймер установлен: "+Format(cmd.Seconds)+". Виджет можно перетащить за заголовок; × останавливает таймер.";
            case "cancel":
                if(window==null)return "Активного таймера нет.";
                Stop();return "Таймер остановлен.";
            case "status":
                return window==null?"Активного таймера нет.":complete?"Время вышло.":"Осталось: "+Format(Seconds)+".";
            default:
                return "Укажите время от 1 секунды до 24 часов, например «Поставь таймер на 15 минут» или «Таймер на 1 час 30 минут».";
        }
    }
    void Start(int seconds){
        var previous=window?.Position??anchor;
        Stop();
        end=Stopwatch.GetTimestamp()+(long)seconds*Stopwatch.Frequency;complete=false;
        var w=new Window{Width=244,Height=116,CanResize=false,ShowInTaskbar=false,ShowActivated=false,Topmost=true,SystemDecorations=SystemDecorations.None,Background=Brushes.Transparent,TransparencyLevelHint=[WindowTransparencyLevel.Transparent]};
        var title=new TextBlock{Text="F5 · Таймер",Foreground=Brush.Parse("#B3A0FF"),FontSize=14,FontWeight=FontWeight.SemiBold,VerticalAlignment=VerticalAlignment.Center};
        var drag=new Border{Child=title,Background=Brushes.Transparent,Padding=new Thickness(0,3)};
        GuestFloating.Drag(w,drag,p=>anchor=p,dismiss:()=>Stop());
        close=new Button{Content="×",FontSize=17,Padding=new Thickness(8,2),CornerRadius=new CornerRadius(8),HorizontalAlignment=HorizontalAlignment.Right};
        close.Click+=(_,_)=>Stop();
        var header=new Grid{ColumnDefinitions=new ColumnDefinitions("*,Auto")};header.Children.Add(drag);Grid.SetColumn(close,1);header.Children.Add(close);
        value=new TextBlock{Text=Format(seconds),Foreground=Brush.Parse("#F4F1FF"),FontSize=32,FontWeight=FontWeight.SemiBold,HorizontalAlignment=HorizontalAlignment.Center};
        caption=new TextBlock{Text="Осталось",Foreground=Brush.Parse("#B3A0FF"),FontSize=11,HorizontalAlignment=HorizontalAlignment.Center};
        w.Content=new Border{CornerRadius=new CornerRadius(16),BorderBrush=Brush.Parse("#514566"),BorderThickness=new Thickness(1),Background=Brush.Parse("#F2171622"),Padding=new Thickness(12,7),Child=new StackPanel{Spacing=1,Children={header,value,caption}}};
        window=w;
        w.Closed+=(_,_)=>{if(ReferenceEquals(window,w)){tick.Stop();finished.Stop();window=null;value=null;caption=null;close=null;end=0;complete=false;}};
        w.Show();GuestFloating.NoActivate(w);
        var screen=previous is {} saved?GuestFloating.ScreenAt(w,saved):w.Screens.Primary;
        if(screen!=null){var area=screen.WorkingArea;var scale=screen.Scaling;int width=(int)Math.Ceiling(w.Width*scale),height=(int)Math.Ceiling(w.Height*scale);
            // Restore the last position on the primary working area only when it remains reachable.
            if(previous is {} p)w.Position=GuestFloating.Fit(w,p);
            else w.Position=new PixelPoint(area.Right-width-16,area.Y+132);
        }
        if(obscured)w.Hide();tick.Start();Refresh();
    }
    void Refresh(){
        if(window==null||complete)return;
        int seconds=Seconds;if(value!=null)value.Text=Format(seconds);
        if(seconds>0)return;
        complete=true;tick.Stop();if(value!=null){value.Text="00:00";value.Foreground=Brush.Parse("#FF9A82");}if(caption!=null)caption.Text="Время вышло";
        // Expired timers never accumulate; the final card lasts five seconds.
        finished.Start();
    }
    internal void Obscure(bool hide){
        obscured=hide;if(window is not {} w)return;
        if(hide){anchor=w.Position;w.Hide();}
        else if(!w.IsVisible){w.Show();GuestFloating.NoActivate(w);if(anchor is {} p)w.Position=GuestFloating.Fit(w,p);}
    }
    internal void Stop(){
        tick.Stop();finished.Stop();if(window is {} w){anchor=GuestFloating.Fit(w,w.Position);window=null;w.Close();}value=null;caption=null;close=null;end=0;complete=false;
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
