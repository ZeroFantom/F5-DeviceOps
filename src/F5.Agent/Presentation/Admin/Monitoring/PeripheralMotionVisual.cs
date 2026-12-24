using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using System.Numerics;
using ShapePath=Avalonia.Controls.Shapes.Path;

namespace F5.AgentInternal;

/// <summary>Presentation only. The focused test surface supplies counts and a four-bit mask.</summary>
internal sealed class PeripheralMotionVisual {
    readonly ProgressBar[] meters=new ProgressBar[3];
    readonly Border[] zones=new Border[4],rings=new Border[4];
    readonly TextBlock count=Caption("",24,NeonUi.Violet);
    static readonly IBrush ready=Brush.Parse("#183C3D"),waiting=Brush.Parse("#292847"),warning=Brush.Parse("#FFC678");
    int previous=-1;
    internal Control View {get;}
    internal Control Board {get;}
    internal TextBlock Wheel {get;}=Caption("",12,NeonUi.Muted);
    internal TextBlock Motion {get;}=Caption("",12,NeonUi.Muted);

    static TextBlock Caption(string text,double size,IBrush color){
        var label=NeonUi.Text(text,size,color);
        label.TextAlignment=TextAlignment.Center;
        label.VerticalAlignment=VerticalAlignment.Center;
        return label;
    }
    static ShapePath Symbol(string path,IBrush ink,double size=16)=>new(){
        Data=Geometry.Parse(path),Stroke=ink,StrokeThickness=2,Stretch=Stretch.Uniform,
        Width=size,Height=size,VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center
    };
    internal PeripheralMotionVisual(Action<int> startWheel,Action startMotion){
        var actions=new Grid{ColumnDefinitions=new ColumnDefinitions("*,*,*"),RowDefinitions=new RowDefinitions("Auto,Auto"),ColumnSpacing=7,RowSpacing=6};
        void ActionTile(int index,string title,string shape,Action click){
            var button=Ui.ActionButton(title);
            button.HorizontalAlignment=HorizontalAlignment.Stretch;
            button.HorizontalContentAlignment=HorizontalAlignment.Stretch;
            button.Margin=new Thickness(0);
            button.MinWidth=0;
            button.Padding=new Thickness(8,7);
            Avalonia.Automation.AutomationProperties.SetName(button,title);
            var heading=new Grid{ColumnDefinitions=new ColumnDefinitions("Auto,*"),ColumnSpacing=6};
            var icon=Symbol(shape,NeonUi.Violet);
            heading.Children.Add(icon);
            var label=Caption(title,13,NeonUi.Ink);
            label.FontWeight=FontWeight.SemiBold;
            Grid.SetColumn(label,1);
            heading.Children.Add(label);
            button.SizeChanged+=(_,_)=>{
                var narrow=button.Bounds.Width<148;
                icon.IsVisible=!narrow;
                heading.ColumnSpacing=narrow?0:6;
                label.Text=narrow?index switch{0=>"Вверх",1=>"Вниз",_=>"4 угла"}:title;
            };
            var meter=meters[index]=new ProgressBar{Minimum=0,Maximum=index==2?4:10,Height=4,MinHeight=0,MinWidth=0,
                Background=NeonUi.Canvas,Foreground=NeonUi.Violet,CornerRadius=new CornerRadius(2)};
            button.Content=new StackPanel{Spacing=7,Children={heading,meter}};
            button.Click+=(_,_)=>click();
            Grid.SetColumn(button,index);
            actions.Children.Add(button);
        }
        ActionTile(0,"Колесо вверх","M12 21 V3 M5 10 L12 3 19 10",()=>startWheel(1));
        ActionTile(1,"Колесо вниз","M12 3 V21 M5 14 L12 21 19 14",()=>startWheel(-1));
        ActionTile(2,"Четыре угла","M3 9 V3 H9 M15 3 H21 V9 M3 15 V21 H9 M15 21 H21 V15",startMotion);
        Grid.SetRow(Wheel,1);Grid.SetColumnSpan(Wheel,2);actions.Children.Add(Wheel);
        Grid.SetRow(Motion,1);Grid.SetColumn(Motion,2);actions.Children.Add(Motion);
        View=actions;

        // Same full-width thirds as PeripheralGuidedChecks.Corner, without padding or gaps.
        // Bit order is top left, top right, bottom left, bottom right.
        var board=new Grid{ColumnDefinitions=new ColumnDefinitions("*,*,*"),RowDefinitions=new RowDefinitions("*,*,*"),
            Background=NeonUi.Canvas,IsHitTestVisible=false,MinHeight=260,ClipToBounds=true};
        for(int i=0;i<4;i++){
            var ring=rings[i]=new Border{CornerRadius=new CornerRadius(20),Width=40,Height=40,
                BorderThickness=new Thickness(2),HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
            var zone=zones[i]=new Border{Child=ring,BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(12),
                Transitions=new Transitions{new BrushTransition{Property=Border.BackgroundProperty,Duration=TimeSpan.FromMilliseconds(125)}}};
            Grid.SetRow(zone,i/2*2);
            Grid.SetColumn(zone,i%2*2);
            board.Children.Add(zone);
        }
        count.FontWeight=FontWeight.Bold;
        Grid.SetColumn(count,1);
        board.Children.Add(count);
        var instruction=Caption("Наведите курсор на каждую мишень",16,NeonUi.Ink);
        instruction.FontWeight=FontWeight.SemiBold;
        var center=new StackPanel{Spacing=3,VerticalAlignment=VerticalAlignment.Center,Children={
            instruction,Caption("В любом порядке, без кликов",13,NeonUi.Muted)}};
        Grid.SetRow(center,1);Grid.SetColumnSpan(center,3);
        board.Children.Add(center);
        var cancel=Caption("Shift + Esc\nЗавершить",12,NeonUi.Muted);
        Grid.SetRow(cancel,2);Grid.SetColumn(cancel,1);board.Children.Add(cancel);
        Board=board;
        Update(0);
        UpdateWheel(0,0,0,0);
    }
    internal void Update(int corners){
        corners&=15;
        if(corners==previous)return;
        for(int i=0;i<4;i++){
            var bit=1<<i;
            if(previous>=0&&((corners^previous)&bit)==0)continue;
            var done=(corners&bit)!=0;
            zones[i].Background=done?ready:waiting;
            zones[i].BorderBrush=done?NeonUi.Green:NeonUi.Violet;
            rings[i].BorderBrush=done?NeonUi.Green:NeonUi.Violet;
            rings[i].Child=done?Symbol("M2 10 L8 16 19 4",NeonUi.Green,20):
                new Border{Width=14,Height=14,CornerRadius=new CornerRadius(7),Background=NeonUi.Violet,
                    HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
        }
        previous=corners;
        var n=BitOperations.PopCount((uint)corners);
        meters[2].Value=n;
        meters[2].Foreground=count.Foreground=n==4?NeonUi.Green:NeonUi.Violet;
        count.Text=$"{n} / 4";
        Motion.Foreground=n==4?NeonUi.Green:NeonUi.Muted;
        Motion.Text=n==4?"Все 4 угла пройдены":$"Углы · {n} из 4";
    }

    internal void UpdateWheel(int direction,int expected,int opposite,int horizontal,bool finished=false){
        if(direction==0){
            for(int i=0;i<2;i++){meters[i].Value=0;meters[i].Foreground=NeonUi.Violet;}
            Wheel.Foreground=NeonUi.Muted;
            Wheel.Text="Прокрутите 10 раз в одном направлении";
            return;
        }
        var meter=meters[direction>0?0:1];
        meter.Value=Math.Clamp(expected,0,10);
        var passed=expected>=10&&opposite==0;
        meter.Foreground=Wheel.Foreground=passed?NeonUi.Green:opposite>0||finished?warning:NeonUi.Violet;
        var message=finished?(passed?"пройдено":"повторите тест"):$"{expected} / 10";
        Wheel.Text=(direction>0?"Вверх":"Вниз")+" · "+message+
            (opposite>0?$" · обратных {opposite}":"")+(horizontal>0?$" · боковых {horizontal}":"");
    }
}
