using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace F5.AgentInternal;

/// <summary>Visual feedback from the focused test only. The parent owns focus and input events.</summary>
internal sealed class PeripheralInputVisual {
    const double Unit=47,Gap=4;
    static readonly IBrush Frame=Brush.Parse("#111217"),Idle=Brush.Parse("#30333E"),Modifier=Brush.Parse("#403A56"),
        Held=Brush.Parse("#BDAAFF"),Tested=Brush.Parse("#215A4B"),Attention=Brush.Parse("#84512C"),
        Ink=Brush.Parse("#F4F4F7"),Muted=Brush.Parse("#B3B7C7");
    sealed record Cell(Border Box,TextBlock Text,TextBlock? Alternate,IBrush Background);
    readonly Dictionary<string,Cell> keys=new(StringComparer.Ordinal);
    readonly Viewbox keyboard=new(){Stretch=Stretch.Uniform,StretchDirection=StretchDirection.DownOnly};
    readonly Border wheel;
    readonly TextBlock wheelText,last=Label("Ожидаем нажатие",15);
    long wheelUntil;
    KeyboardSize? layout;
    internal Control View {get;}

    static TextBlock Label(string text,double size=14)=>new(){Text=text,FontSize=size,Foreground=Ink,LineHeight=Math.Ceiling(size*1.35),FontFamily=FontFamily.Default,
        HorizontalAlignment=HorizontalAlignment.Stretch,TextAlignment=TextAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
    Border Key(string key,string label,double width,double height,string? alternate=null,bool modifier=false){
        var text=Label(label,label.Length switch{1=>16,2=>15,3=>14,_=>12});
        var idle=modifier?Modifier:Idle;
        var box=new Border{Width=width,Height=height,CornerRadius=new CornerRadius(7),Background=idle,Child=text,
            BorderBrush=Brush.Parse("#44000000"),BorderThickness=new Thickness(0,0,0,2),
            Transitions=new Transitions{new BrushTransition{Property=Border.BackgroundProperty,Duration=TimeSpan.FromMilliseconds(75)}}};
        TextBlock? second=null;
        if(alternate!=null){
            text.HorizontalAlignment=HorizontalAlignment.Left;text.VerticalAlignment=VerticalAlignment.Top;
            second=Label(alternate,13);second.Foreground=Muted;
            second.HorizontalAlignment=HorizontalAlignment.Right;second.VerticalAlignment=VerticalAlignment.Bottom;
            box.Child=null;
            box.Child=new Grid{Margin=new Thickness(7,3),Children={text,second}};
        }
        keys.Add(key,new(box,text,second,idle));
        return box;
    }
    // Positions are physical switch pitches. A long key spans the gap inside its footprint.
    internal void SetLayout(KeyboardSize size){
        if(size==KeyboardSize.Unknown)size=KeyboardSize.Full;
        if(size==layout)return;
        layout=size;
        foreach(var name in keys.Keys.Where(k=>k.StartsWith("Клавиша ",StringComparison.Ordinal)).ToArray())keys.Remove(name);
        bool classic=size is KeyboardSize.Full or KeyboardSize.Tkl;
        bool arrows=!classic&&size!=KeyboardSize.Compact60;
        bool fnRow=size is not (KeyboardSize.Compact60 or KeyboardSize.Compact65);
        double start=fnRow?1.26:0;
        var width=size switch{KeyboardSize.Full=>22.7,KeyboardSize.Tkl=>18.35,KeyboardSize.Compact96=>19,
            KeyboardSize.Compact60=>15,_=>16};
        var board=new Canvas{Width=width*Unit-Gap,Height=(start+5)*Unit-Gap};
        void Place(string name,string label,double x,double y,double w=1,double h=1,string? alt=null,bool mod=false){
            var cell=Key("Клавиша "+name,label,w*Unit-Gap,h*Unit-Gap,alt,mod);
            Canvas.SetLeft(cell,x*Unit);Canvas.SetTop(cell,y*Unit);board.Children.Add(cell);
        }
        void Letters(string english,string russian,double x,int row){
            for(var i=0;i<english.Length;i++)Place(english[i].ToString(),english[i].ToString(),x+i,start+row,alt:russian[i].ToString());
        }
        if(fnRow){
            Place("Escape","Esc",0,0,mod:true);
            for(int i=0;i<12;i++){
                var title="F"+(i+1);
                Place(title,title,2+i+.5*(i/4),0,mod:i is >=4 and <8);
            }
            Place("OemTilde","~",0,start,alt:"Ё");
        }else Place("Escape","Esc",0,0,alt:"~",mod:true);
        for(int i=1;i<=10;i++)Place("D"+(i%10),(i%10).ToString(),i,start);
        Place("OemMinus","−",11,start);Place("OemPlus","+",12,start);Place("Back","⌫",13,start,2,mod:true);

        Place("Tab","Tab",0,start+1,1.5,mod:true);Letters("QWERTYUIOP","ЙЦУКЕНГШЩЗ",1.5,1);
        Place("OemOpenBrackets","[",11.5,start+1,alt:"Х");Place("OemCloseBrackets","]",12.5,start+1,alt:"Ъ");
        Place("OemPipe","\\",13.5,start+1,1.5);
        Place("CapsLock","Caps",0,start+2,1.75,mod:true);Letters("ASDFGHJKL","ФЫВАПРОЛД",1.75,2);
        Place("OemSemicolon",";",10.75,start+2,alt:"Ж");Place("OemQuotes","'",11.75,start+2,alt:"Э");
        Place("Enter","Enter",12.75,start+2,2.25,mod:true);
        Place("LeftShift","Shift",0,start+3,1.25,mod:true);Place("OemBackslash","<",1.25,start+3,alt:">");
        Letters("ZXCVBNM","ЯЧСМИТЬ",2.25,3);
        Place("OemComma",",",9.25,start+3,alt:"Б");Place("OemPeriod",".",10.25,start+3,alt:"Ю");
        Place("OemQuestion","/",11.25,start+3,alt:"?");Place("RightShift","Shift",12.25,start+3,arrows?1.75:2.75,mod:true);
        var bottom=start+4;
        Place("LeftCtrl","Ctrl",0,bottom,1.25,mod:true);Place("LWin","Win",1.25,bottom,1.25,mod:true);
        Place("LeftAlt","Alt",2.5,bottom,1.25,mod:true);Place("Space","Пробел",3.75,bottom,6.25);
        Place("RightAlt","Alt",10,bottom,mod:true);Place("Fn","Fn",11,bottom,mod:true);
        if(!arrows){Place("RWin","Win",12,bottom,mod:true);Place("Apps","≡",13,bottom,mod:true);}
        Place("RightCtrl","Ctrl",arrows?12:14,bottom,mod:true);

        if(classic){
            Place("PrintScreen","PrtSc",15.35,0);Place("Scroll","ScrLk",16.35,0);Place("Pause","Pause",17.35,0);
            Place("Insert","Ins",15.35,start);Place("Home","Home",16.35,start);Place("PageUp","PgUp",17.35,start);
            Place("Delete","Del",15.35,start+1);Place("End","End",16.35,start+1);Place("PageDown","PgDn",17.35,start+1);
        }else if(size==KeyboardSize.Compact96){
            Place("Delete","Del",15,0);Place("Home","Home",16,0);Place("PageUp","PgUp",17,0);Place("PageDown","PgDn",18,0);
        }else if(arrows){
            if(fnRow)Place("Home","Home",15,0);
            Place("Delete","Del",15,start);Place("PageUp","PgUp",15,start+1);Place("PageDown","PgDn",15,start+2);
            Place("End","End",15,start+3);
        }
        if(classic||arrows){
            var x=classic?15.35:13;
            Place("Up","↑",x+1,bottom-1,mod:true);
            Place("Left","←",x,bottom,mod:true);Place("Down","↓",x+1,bottom,mod:true);Place("Right","→",x+2,bottom,mod:true);
        }
        if(size is KeyboardSize.Full or KeyboardSize.Compact96){
            var x=classic?18.7:15;
            Place("NumLock","Num",x,start,mod:true);Place("Divide","/",x+1,start);Place("Multiply","×",x+2,start);
            Place("Subtract","−",x+3,start);Place("Add","+",x+3,start+1,1,2);
            for(int i=0;i<9;i++)Place("NumPad"+(i+1),(i+1).ToString(),x+i%3,start+3-i/3);
            Place("NumPad0","0",x+(classic?0:1),bottom,classic?2:1);Place("Decimal",".",x+2,bottom);
            Place("NumPadEnter","Enter",x+3,start+3,1,2,mod:true);
        }
        keyboard.Child=new Border{Child=board,Padding=new Thickness(11),CornerRadius=new CornerRadius(16),Background=Frame};
    }
    static Control Legend(string title,IBrush color){
        var text=Label(title,13);text.Foreground=Muted;
        return new StackPanel{Spacing=7,Orientation=Orientation.Horizontal,Margin=new Thickness(8,3),Children={
            new Border{Background=color,Width=11,Height=11,CornerRadius=new CornerRadius(5.5)},text}};
    }
    internal PeripheralInputVisual(){
        SetLayout(KeyboardSize.Full);
        var left=Key("Мышь: левая","ЛКМ",51,79);left.CornerRadius=new CornerRadius(43,5,6,6);
        var right=Key("Мышь: правая","ПКМ",51,79);right.CornerRadius=new CornerRadius(5,43,6,6);
        var middle=Key("Мышь: средняя","СКМ",38,55);middle.CornerRadius=new CornerRadius(16);
        wheelText=Label("↑ ↓",16);
        wheel=new Border{Height=30,Background=Idle,CornerRadius=new CornerRadius(10),Child=wheelText};
        var center=new StackPanel{Spacing=5,Children={middle,wheel}};
        left.VerticalAlignment=right.VerticalAlignment=VerticalAlignment.Top;
        var buttons=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Top,Spacing=4,Children={left,center,right}};
        var mouse=new Border{Background=Frame,CornerRadius=new CornerRadius(58,58,68,68),Height=205,Padding=new Thickness(7,9),Child=buttons};
        var side=new StackPanel{Spacing=4,VerticalAlignment=VerticalAlignment.Center,Children={
            Key("Мышь: боковая 2","X2",32,34),Key("Мышь: боковая 1","X1",32,34)}};
        var pair=new StackPanel{Orientation=Orientation.Horizontal,Spacing=4,VerticalAlignment=VerticalAlignment.Center,Children={side,mouse}};
        var pointer=new Viewbox{Stretch=Stretch.Uniform,StretchDirection=StretchDirection.DownOnly,Child=pair,Width=154};
        var legend=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Center,Children={
            Legend("Удержание",Held),Legend("Проверено",Tested),Legend("Быстрый повтор",Attention)}};
        var footer=new StackPanel{Spacing=8,VerticalAlignment=VerticalAlignment.Center,Children={last,legend}};
        var devices=new Grid{ColumnDefinitions=new ColumnDefinitions("*,Auto"),RowDefinitions=new RowDefinitions("Auto,Auto"),
            ColumnSpacing=15,RowSpacing=10,VerticalAlignment=VerticalAlignment.Center,MaxWidth=1260,
            IsHitTestVisible=false,Children={keyboard,pointer,footer}};
        Grid.SetColumn(pointer,1);Grid.SetRow(footer,1);Grid.SetColumnSpan(footer,2);
        bool stacked=false;
        devices.SizeChanged+=(_,_)=>{
            bool compact=devices.Bounds.Width<885;
            if(compact==stacked)return;
            stacked=compact;
            devices.ColumnDefinitions=new ColumnDefinitions(compact?"Auto,*":"*,Auto");
            Grid.SetColumnSpan(keyboard,compact?2:1);
            Grid.SetRow(pointer,compact?1:0);Grid.SetColumn(pointer,compact?0:1);
            Grid.SetColumn(footer,compact?1:0);Grid.SetColumnSpan(footer,compact?1:2);
            pointer.Width=compact?113:154;
        };
        View=devices;
    }
    internal void Update(PeripheralTestCounters counters,long now){
        foreach(var (key,cell) in keys){
            var isHeld=counters.IsHeld(key);
            counters.Counts.TryGetValue(key,out var count);
            bool repeated=count?.RapidRepeats>0,seen=count?.Releases>0;
            if(key=="Клавиша Escape"&&layout is KeyboardSize.Compact60 or KeyboardSize.Compact65){
                // Compact boards share the Esc position with the backquote layer.
                isHeld|=counters.IsHeld("Клавиша OemTilde");
                if(counters.Counts.TryGetValue("Клавиша OemTilde",out var alternate)){
                    repeated|=alternate.RapidRepeats>0;seen|=alternate.Releases>0;
                }
            }
            var brush=isHeld?Held:repeated?Attention:seen?Tested:cell.Background;
            if(!ReferenceEquals(cell.Box.Background,brush))cell.Box.Background=brush;
            cell.Text.Foreground=isHeld?Frame:Ink;
            if(cell.Alternate!=null)cell.Alternate.Foreground=isHeld?Frame:Muted;
        }
        if(now>=wheelUntil){wheel.Background=Idle;wheelText.Text="↑ ↓";wheelText.Foreground=Ink;}
    }
    internal void Reset(PeripheralTestCounters counters,long now){wheelUntil=0;last.Text="Ожидаем нажатие";Update(counters,now);}
    internal void Event(string name,PeripheralTestCounters counters,long now){
        last.Text=KeyboardLegend.Caption(name)+(counters.IsHeld(name)?" · удерживается":" · отпущено");
        Update(counters,now);
    }
    internal void Scroll(double x,double y,long now){wheelUntil=now+180;wheel.Background=Held;wheelText.Foreground=Frame;wheelText.Text=y>0?"↑":y<0?"↓":x>0?"→":"←";}
}
