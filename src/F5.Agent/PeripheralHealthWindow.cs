using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace F5.AgentInternal;

/// <summary>Только активный тестовый экран. Никаких глобальных hooks, текста, истории или фонового сбора.</summary>
internal sealed class PeripheralTestCounters {
    internal record Count(int Presses,int Releases,int RapidRepeats);
    readonly Dictionary<string,Count> counts=new(StringComparer.Ordinal);
    readonly HashSet<string> down=new(StringComparer.Ordinal);
    readonly Dictionary<string,long> released=new(StringComparer.Ordinal);
    internal IReadOnlyDictionary<string,Count> Counts=>counts;
    internal void Press(string control,long now){
        if(!counts.ContainsKey(control)&&counts.Count>=256)return;
        if(!down.Add(control))return; // suppress keyboard autorepeat
        var c=counts.GetValueOrDefault(control,new Count(0,0,0));
        bool rapid=released.TryGetValue(control,out var last)&&now>=last&&now-last<=30;
        counts[control]=c with{Presses=c.Presses+1,RapidRepeats=c.RapidRepeats+(rapid?1:0)};
    }
    internal void Release(string control,long now){
        if(!down.Remove(control))return;
        if(counts.TryGetValue(control,out var c)){counts[control]=c with{Releases=c.Releases+1};released[control]=now;}
    }
    internal void ResetHeld(){down.Clear();released.Clear();}
    internal static void SelfTest(){
        var x=new PeripheralTestCounters();x.Press("A",0);x.Press("A",1);x.Release("A",20);x.Press("A",25);x.Release("A",26);
        if(x.Counts["A"]!=new Count(2,2,1))throw new Exception("Peripheral counters autorepeat");
        x.ResetHeld();x.Release("A",30);x.Press("A",31);
        if(x.Counts["A"]!=new Count(3,2,1))throw new Exception("Peripheral counters reset");
    }
}
internal sealed class PeripheralHealthWindow:Window {
    readonly Func<bool> allowed;
    readonly PeripheralTestCounters counters=new();
    readonly Stopwatch clock=Stopwatch.StartNew();
    readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromMilliseconds(250)};
    readonly TextBlock stats=Label(""),audio=Label(""),hint=Label("Нажмите «Начать», затем проверяйте клавиши и кнопки в тестовой области.");
    readonly Border surface;
    bool testing,reading,closed;
    int up,down,left,right,moves;
    static TextBlock Label(string s)=>new(){Text=s,TextWrapping=TextWrapping.Wrap,Foreground=Brush.Parse("#F4F1FF")};
    static Button Btn(string s,Action click){var b=new Button{Content=s,CornerRadius=new CornerRadius(10),Padding=new Thickness(10)};b.Click+=(_,_)=>click();return b;}
    public PeripheralHealthWindow(Func<bool> allowed){
        this.allowed=allowed;Title="F5 · Peripheral Health";Width=820;Height=690;MinWidth=480;MinHeight=400;WindowStartupLocation=WindowStartupLocation.CenterOwner;Background=Brush.Parse("#171622");
        var root=new StackPanel{Spacing=12,Margin=new Thickness(20)};
        root.Children.Add(new TextBlock{Text="Локальный тест периферии",FontSize=25,Foreground=Brush.Parse("#F4F1FF")});
        root.Children.Add(Label("Тест только для администратора. Данные не сохраняются и не отправляются. Проверяйте одну клавиатуру и одну мышь за раз."));
        root.Children.Add(hint);
        surface=new Border{Focusable=true,Background=Brush.Parse("#34304A"),CornerRadius=new CornerRadius(14),MinHeight=150,Padding=new Thickness(20),Child=Label("Тестовая область: нажимайте клавиши, кнопки мыши, вращайте колесо, двигайте мышью. Для проверки удержания удерживайте кнопку и наблюдайте счётчик отпусканий.")};
        bool Active()=>testing&&!closed&&IsActive&&allowed()&&surface.IsFocused;
        surface.KeyDown+=(_,e)=>{if(!Active())return;if(e.Key==Key.Escape){Stop();e.Handled=true;return;}counters.Press("Клавиша "+e.Key,clock.ElapsedMilliseconds);e.Handled=true;};
        surface.KeyUp+=(_,e)=>{if(!Active())return;counters.Release("Клавиша "+e.Key,clock.ElapsedMilliseconds);e.Handled=true;};
        string? ButtonName(PointerEventArgs e)=>e.GetCurrentPoint(surface).Properties.PointerUpdateKind.ToString() switch{
            "LeftButtonPressed" or "LeftButtonReleased"=>"Мышь: левая","RightButtonPressed" or "RightButtonReleased"=>"Мышь: правая","MiddleButtonPressed" or "MiddleButtonReleased"=>"Мышь: средняя","XButton1Pressed" or "XButton1Released"=>"Мышь: боковая 1","XButton2Pressed" or "XButton2Released"=>"Мышь: боковая 2",_=>null};
        surface.PointerPressed+=(_,e)=>{if(!testing||!allowed()||!IsActive)return;surface.Focus();if(Active()&&ButtonName(e) is {} n)counters.Press(n,clock.ElapsedMilliseconds);};
        surface.PointerReleased+=(_,e)=>{if(Active()&&ButtonName(e) is {} n)counters.Release(n,clock.ElapsedMilliseconds);};
        surface.PointerMoved+=(_,_)=>{if(Active()&&moves<int.MaxValue)moves++;};
        surface.PointerWheelChanged+=(_,e)=>{if(!Active())return;if(e.Delta.Y>0)up++;if(e.Delta.Y<0)down++;if(e.Delta.X>0)right++;if(e.Delta.X<0)left++;e.Handled=true;};
        surface.LostFocus+=(_,_)=>counters.ResetHeld();
        var buttons=new WrapPanel();buttons.Children.Add(Btn("Начать",()=>{if(!allowed())return;testing=true;counters.ResetHeld();surface.Focus();hint.Text="Тест активен. Esc — остановить. Сверхбыстрые повторы ≤30 мс — только подозрение, не диагноз.";}));buttons.Children.Add(Btn("Остановить",Stop));root.Children.Add(buttons);root.Children.Add(surface);
        root.Children.Add(new ScrollViewer{Content=stats,MaxHeight=220});root.Children.Add(Label("Аудио · состояние Windows и текущий пик сигнала"));
        root.Children.Add(Btn("Проверить Mute и сигнал",()=>_ = ReadAudio()));root.Children.Add(audio);
        root.Children.Add(Label("Пик не является измерением дБ SPL в помещении. Нулевой сигнал может означать тишину, Mute или неактивный поток. Физические переключатели, которые драйвер не сообщает Windows, не определяются. Прослушайте левый/правый каналы вручную."));
        Content=new ScrollViewer{Content=root,VerticalScrollBarVisibility=Avalonia.Controls.Primitives.ScrollBarVisibility.Auto};
        timer.Tick+=(_,_)=>{if(!allowed()){Close();return;}stats.Text="Движение: "+moves+" событий · колесо ↑ "+up+" ↓ "+down+" ← "+left+" → "+right+"\n"+string.Join("\n",counters.Counts.OrderBy(x=>x.Key).Select(x=>x.Key+": "+x.Value.Presses+" нажатий / "+x.Value.Releases+" отпусканий · быстрых повторов "+x.Value.RapidRepeats));};
        Deactivated+=(_,_)=>{Stop();Dispatcher.UIThread.Post(()=>{if(!IsActive&&!allowed())Close();});};
        Closed+=(_,_)=>{closed=true;timer.Stop();Stop();};timer.Start();
    }
    void Stop(){testing=false;counters.ResetHeld();hint.Text="Тест остановлен. Нажмите «Начать» для продолжения.";}
    async Task ReadAudio(){
        if(reading||closed||!allowed())return;reading=true;
        try{
            var data=await Task.Run(()=>(Output:GuestAudio.Meter(false),Mic:GuestAudio.Meter(true)));
            if(closed||!allowed())return;
            string Describe(GuestAudio.MeterReading? r)=>r==null?"недоступно":(r.Muted?"MUTE включён":"MUTE выключен")+" · громкость "+r.Volume+"% · пик "+(r.Peak is {} p?(p*100).ToString("0.#")+"%":"неизвестен");
            audio.Text="Выход по умолчанию: "+Describe(data.Output)+"\nМикрофон связи по умолчанию: "+Describe(data.Mic);
        }finally{reading=false;}
    }
}
