using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Animation;

namespace F5.AgentInternal;

/// <summary>Visual feedback from the focused test only; no hooks, logging or transport.</summary>
internal sealed class PeripheralInputVisual {
    readonly Dictionary<string,(Border Box,TextBlock Text)> keys=new(StringComparer.Ordinal);
    readonly IBrush idle=NeonUi.Raised,held=NeonUi.Violet,tested=Brush.Parse("#28534C"),attention=Brush.Parse("#81502D"),ink=NeonUi.Ink,dark=NeonUi.Canvas;
    readonly Border wheel;
    readonly TextBlock wheelText,last=Label("Ожидаем нажатие");
    long wheelUntil;
    internal Control View {get;}
    static TextBlock Label(string text,double size=11)=>new(){Text=text,FontSize=size,Foreground=Brush.Parse("#F4F1FF"),HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
    Border Key(string key,string label,double width=34,double height=31){
        var text=Label(label);var b=new Border{Width=width,Height=height,CornerRadius=new CornerRadius(6),Background=idle,BorderBrush=Brush.Parse("#524A64"),BorderThickness=new Thickness(1),Child=text,
            Transitions=new Transitions{new BrushTransition{Property=Border.BackgroundProperty,Duration=TimeSpan.FromMilliseconds(90)}}};
        keys.Add(key,(b,text));return b;
    }
    StackPanel Row(string spec){
        var panel=new StackPanel{Orientation=Orientation.Horizontal,Spacing=3};
        foreach(var item in spec.Split(' ',StringSplitOptions.RemoveEmptyEntries)){
            var parts=item.Split(':');panel.Children.Add(Key("Клавиша "+parts[0],parts.Length>1?parts[1]:parts[0],parts.Length>2?double.Parse(parts[2],System.Globalization.CultureInfo.InvariantCulture):34));
        }
        return panel;
    }
    internal PeripheralInputVisual(){
        var keyboard=new StackPanel{Spacing=3};
        keyboard.Children.Add(Row("Escape:Esc F1 F2 F3 F4 F5 F6 F7 F8 F9 F10 F11 F12"));
        keyboard.Children.Add(Row("OemTilde:~ D1:1 D2:2 D3:3 D4:4 D5:5 D6:6 D7:7 D8:8 D9:9 D0:0 OemMinus:− OemPlus:+ Back:⌫:62"));
        keyboard.Children.Add(Row("Tab:Tab:48 Q W E R T Y U I O P OemOpenBrackets:[ OemCloseBrackets:] OemPipe:|:45"));
        keyboard.Children.Add(Row("CapsLock:Caps:61 A S D F G H J K L OemSemicolon:; OemQuotes:' Enter:Enter:77"));
        keyboard.Children.Add(Row("LeftShift:Shift:80 Z X C V B N M OemComma:, OemPeriod:. OemQuestion:/ RightShift:Shift:95"));
        keyboard.Children.Add(Row("LeftCtrl:Ctrl:48 LWin:Win:40 LeftAlt:Alt:40 Space:Пробел:180 RightAlt:Alt:40 RWin:Win:40 Apps:≡ RightCtrl:Ctrl:48"));
        keyboard.Children.Add(Row("Insert:Ins Home:Home:42 PageUp:Pg↑ Delete:Del End PageDown:Pg↓ Left:← Up:↑ Down:↓ Right:→"));
        keyboard.Children.Add(Row("NumLock:Num Divide:/ Multiply:* Subtract:− Add:+ Decimal:. NumPad0:0 NumPad1:1 NumPad2:2 NumPad3:3 NumPad4:4 NumPad5:5 NumPad6:6 NumPad7:7 NumPad8:8 NumPad9:9"));
        var mouse=new StackPanel{Spacing=5,HorizontalAlignment=HorizontalAlignment.Center};
        var top=new StackPanel{Orientation=Orientation.Horizontal,Spacing=4};
        top.Children.Add(Key("Мышь: левая","ЛКМ",62,55));top.Children.Add(Key("Мышь: средняя","СКМ",42,55));top.Children.Add(Key("Мышь: правая","ПКМ",62,55));mouse.Children.Add(top);
        wheelText=Label("Колесо ↑ ↓");wheel=new Border{Background=idle,CornerRadius=new CornerRadius(10),Height=28,Child=wheelText};mouse.Children.Add(wheel);
        var side=new StackPanel{Orientation=Orientation.Horizontal,Spacing=4};side.Children.Add(Key("Мышь: боковая 1","X1",83,33));side.Children.Add(Key("Мышь: боковая 2","X2",83,33));mouse.Children.Add(side);
        var content=new StackPanel{Spacing=8,IsHitTestVisible=false};
        content.Children.Add(Label("Клавиатура · расположение условное",13));
        content.Children.Add(new Viewbox{Stretch=Stretch.Uniform,StretchDirection=StretchDirection.DownOnly,Child=keyboard});
        content.Children.Add(new Border{Background=Brush.Parse("#1D1A2B"),CornerRadius=new CornerRadius(24),Padding=new Thickness(12),HorizontalAlignment=HorizontalAlignment.Center,Child=mouse});
        content.Children.Add(last);content.Children.Add(Label("Фиолетовый — удерживается · зелёный — отпускание зарегистрировано · янтарный — быстрый повтор (не диагноз)",11));
        View=content;
    }
    internal void Update(PeripheralTestCounters counters,long now){
        foreach(var (key,cell) in keys){
            var isHeld=counters.IsHeld(key);var seen=counters.Counts.TryGetValue(key,out var count)&&count.Releases>0;
            var brush=isHeld?held:count?.RapidRepeats>0?attention:seen?tested:idle;if(!ReferenceEquals(cell.Box.Background,brush))cell.Box.Background=brush;
            cell.Text.Foreground=isHeld?dark:ink;
        }
        if(now>=wheelUntil){wheel.Background=idle;wheelText.Text="Колесо ↑ ↓";wheelText.Foreground=ink;}
    }
    internal void Reset(PeripheralTestCounters counters,long now){wheelUntil=0;last.Text="Ожидаем нажатие";Update(counters,now);}
    internal void Event(string name,PeripheralTestCounters counters,long now){last.Text=name+(counters.IsHeld(name)?" · удерживается":" · отпущено");Update(counters,now);}
    internal void Scroll(double x,double y,long now){wheelUntil=now+180;wheel.Background=held;wheelText.Foreground=dark;wheelText.Text=y>0?"↑":y<0?"↓":x>0?"→":"←";}
}
