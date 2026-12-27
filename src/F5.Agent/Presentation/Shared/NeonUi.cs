using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
namespace F5.AgentInternal;

/// <summary>Общие визуальные компоненты утверждённого оформления F5. Не содержат команд или разрешений.</summary>
internal static class NeonUi {
    internal const string CanvasHex="#101115",SurfaceHex="#191B22",RaisedHex="#252730",LineHex="#31333F",InkHex="#F4F4F7",MutedHex="#A5A9B6",VioletHex="#BDAAFF",CyanHex="#74D4FF",GreenHex="#67E5B1";
    internal static readonly IBrush Canvas=Brush.Parse(CanvasHex),Surface=Brush.Parse(SurfaceHex),Raised=Brush.Parse(RaisedHex),Line=Brush.Parse(LineHex),Ink=Brush.Parse(InkHex),Muted=Brush.Parse(MutedHex),Violet=Brush.Parse(VioletHex),Cyan=Brush.Parse(CyanHex),Green=Brush.Parse(GreenHex);
    internal static IBrush Gradient(string from,string to)=>new LinearGradientBrush{StartPoint=new RelativePoint(0,0,RelativeUnit.Relative),EndPoint=new RelativePoint(1,1,RelativeUnit.Relative),GradientStops=new GradientStops{new GradientStop(Color.Parse(from),0),new GradientStop(Color.Parse(to),1)}};
    internal static IBrush Selected()=>Gradient("#413655","#323042");
    internal static TextBlock Text(string text,double size=13,IBrush? color=null)=>new(){Text=text,FontSize=size,Foreground=color??Ink,TextWrapping=TextWrapping.Wrap};
    internal static Border Panel(Control child,IBrush? background=null,double padding=13)=>new(){Child=child,Background=background??Surface,BorderBrush=Line,BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(14),Padding=new Thickness(padding)};
    internal static Border Section(string title,Control child,string? icon=null){
        var label=Text(title,15);label.FontWeight=FontWeight.SemiBold;
        var header=icon==null?(Control)label:IconLabel(icon,label,Violet);
        return Panel(new StackPanel{Spacing=10,Children={header,child}});
    }
    internal static Control IconLabel(string name,Control label,IBrush? color=null){
        var row=new Grid{ColumnDefinitions=new ColumnDefinitions("20,*"),ColumnSpacing=9};
        row.Children.Add(Icon(name,color??Violet));Grid.SetColumn(label,1);row.Children.Add(label);return row;
    }
    static string Shape(string name)=>name switch{
        "Обзор" or "Главная"=>"M3 10 L12 3 21 10 M5 9 V21 H10 V15 H14 V21 H19 V9",
        "Мышь"=>"M6 10 Q6 3 12 3 Q18 3 18 10 V15 Q18 21 12 21 Q6 21 6 15 Z M12 3 V9 M9 10 H15",
        "Клавиатура"=>"M2 6 H22 V18 H2 Z M5 10 H7 M9 10 H11 M13 10 H15 M17 10 H19 M6 14 H8 M10 14 H17",
        "Аудио"=>"M3 16 V12 A9 9 0 0 1 21 12 V16 M3 13 H7 V20 H3 Z M17 13 H21 V20 H17 Z",
        "Дисплей" or "Периферия" or "Устройства"=>"M3 4 H21 V16 H3 Z M12 16 V21 M7 21 H17",
        "Подсветка"=>"M9 18 H15 M10 22 H14 M8 15 C8 12 5 11 5 7 C5 0 19 0 19 7 C19 11 16 12 16 15",
        "Обслуживание"=>"M14 4 L10 8 12 12 16 14 20 10 M14 4 C21 2 24 11 19 15 L8 22 3 17 10 10",
        "Браузеры"=>"M12 2 A10 10 0 1 1 12 22 A10 10 0 1 1 12 2 M2 12 H22 M12 2 C6 8 6 16 12 22 M12 2 C18 8 18 16 12 22",
        "ПО и игры" or "Игры"=>"M4 7 H20 L22 18 L17 20 14 16 H10 L7 20 2 18 Z M6 12 H12 M9 9 V15 M17 11 H18 M20 14 H21",
        "Процессы"=>"M2 12 H6 L9 4 14 20 17 12 H22",
        "Журнал"=>"M5 3 H19 V21 H5 Z M8 8 H16 M8 12 H16 M8 16 H14",
        "Передача файлов"=>"M3 7 H21 M17 3 L21 7 17 11 M21 17 H3 M7 13 L3 17 7 21",
        "Настройки"=>"M12 3 L15 5 19 5 21 9 19 12 21 15 19 19 15 19 12 21 9 19 5 19 3 15 5 12 3 9 5 5 9 5 Z M12 9 A3 3 0 1 1 12 15 A3 3 0 1 1 12 9",
        "Сеть"=>"M2 8 Q12 -1 22 8 M5 12 Q12 5 19 12 M8 16 Q12 12 16 16 M12 20 H12.1",
        "PIN"=>"M5 10 H19 V21 H5 Z M8 10 V6 A4 4 0 0 1 16 6 V10 M12 14 V17",
        "Комнаты"=>"M3 4 H21 V16 H13 L8 21 V16 H3 Z",
        "Выход"=>"M10 3 H4 V21 H10 M9 12 H22 M17 7 L22 12 17 17",
        "FACEIT"=>"M3 4 H21 V20 H3 Z M6 15 L10 10 13 13 18 7 M14 7 H18 V11",
        "Помощник"=>"M10 3 Q11 12 20 13 Q11 14 10 23 Q9 14 1 13 Q9 12 10 3 Z M19 1 V8 M15.5 4.5 H22.5",
        "Друзья"=>"M9 3 A4 4 0 1 1 9 11 A4 4 0 1 1 9 3 M2 21 V18 Q9 12 16 18 V21 M17 5 Q23 8 17 12 M18 15 Q23 17 22 21",
        _=>"M4 4 H20 V20 H4 Z M8 8 H16 M8 12 H16"
    };
    internal static Control Icon(string name,IBrush color)=>new Avalonia.Controls.Shapes.Path{Data=Geometry.Parse(Shape(name)),Stroke=color,StrokeThickness=1.6,Stretch=Stretch.Uniform,Width=18,Height=18,VerticalAlignment=VerticalAlignment.Center,IsHitTestVisible=false};
    // Use the available content width, not the physical monitor or outer window.
    internal static int GridColumns(double width,int count,double minimum,double gap=10){
        if(count<1||minimum<=0||gap<0)throw new ArgumentOutOfRangeException();
        if(!double.IsFinite(width)||width<=0)return 1;
        return (int)Math.Clamp(Math.Floor((width+gap)/(minimum+gap)),1,count);
    }
    internal static Grid AdaptiveGrid(double minimum,params Control[] cards){
        var grid=new Grid{ColumnSpacing=10,RowSpacing=10};
        foreach(var card in cards)grid.Children.Add(card);
        int previous=0;
        void Apply(double width){
            var columns=GridColumns(width,cards.Length,minimum);
            if(previous==columns)return;
            previous=columns;
            grid.ColumnDefinitions=new ColumnDefinitions(string.Join(",",Enumerable.Repeat("*",columns)));
            grid.RowDefinitions=new RowDefinitions(string.Join(",",Enumerable.Repeat("Auto",(cards.Length+columns-1)/columns)));
            for(int i=0;i<cards.Length;i++){Grid.SetColumn(cards[i],i%columns);Grid.SetRow(cards[i],i/columns);}
        }
        Apply(0);
        grid.SizeChanged+=(_,_)=>Apply(grid.Bounds.Width);
        return grid;
    }
    internal static void SelfTest(){
        if(GridColumns(0,4,210)!=1||GridColumns(429,4,210)!=1||GridColumns(430,4,210)!=2||
           GridColumns(650,4,210)!=3||GridColumns(870,4,210)!=4||GridColumns(2000,3,210)!=3||
           GridColumns(double.NaN,3,210)!=1)throw new InvalidOperationException("Neon responsive grid breakpoints");
        foreach(var name in new[]{"Обзор","Периферия","Подсветка","Обслуживание","Браузеры","ПО и игры","Процессы","Журнал","Передача файлов","Настройки","Сеть","PIN","Комнаты","Друзья","Мышь","Клавиатура","Аудио","Дисплей"})try{if(Geometry.Parse(Shape(name))==null)throw new InvalidOperationException("Empty geometry");}catch(Exception e){throw new InvalidOperationException("Neon icon geometry: "+name,e);}}
    internal static void Animate(Control control){
        control.Transitions=null;control.Opacity=.88;
        control.Transitions=new Transitions{new DoubleTransition{Property=Visual.OpacityProperty,Duration=TimeSpan.FromMilliseconds(150)}};
        control.Opacity=1;
    }
    internal static Border GameTile(string title,string description,string key,Button action){
        var tone=key=="cs2"?"#69462B":key=="dota2"?"#66304E":"#245B64";
        var heading=Text(title,20);heading.FontWeight=FontWeight.SemiBold;
        action.HorizontalAlignment=HorizontalAlignment.Stretch;action.Margin=new Thickness(0);
        return Panel(new StackPanel{Spacing=9,Children={Icon("Игры",Cyan),heading,Text(description,12,Muted),action}},Gradient(tone,"#171E36"),12);
    }
}
