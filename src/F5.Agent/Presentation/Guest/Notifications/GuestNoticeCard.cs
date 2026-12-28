using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;

namespace F5.AgentInternal;

internal sealed class GuestNoticeCard : Border {
    static readonly IBrush Ink=Brush.Parse("#F4F4F7"), Lavender=Brush.Parse("#BDAAFF");
    readonly TextBlock time;
    readonly ScrollViewer text;
    readonly TextBlock? inputStatus;
    string? lastInputStatus;
    internal bool HasLayout=>text.Viewport.Height>0&&text.Extent.Height>0;
    internal bool CanBlockInput=>HasLayout&&text.Extent.Height<=text.Viewport.Height+1;
    readonly ScaleTransform remaining=new(1,1);
    internal Control Grip {get;}
    int displayedSeconds=-1;

    static TextBlock Label(string text,double size,IBrush brush)=>new(){
        Text=text,Foreground=brush,FontSize=size,FontWeight=FontWeight.SemiBold,
        VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center
    };

    internal GuestNoticeCard(string body,bool center,double viewportWidth,double viewportHeight,Action dismiss){
        var compact=viewportWidth<380||viewportHeight<340;
        int pad=compact?12:center?26:18,icon=compact?28:center?42:34;
        Width=Math.Max(1,Math.Min(center?620:400,viewportWidth-(compact?16:36)));
        MaxHeight=Math.Max(1,Math.Min(center?620:400,viewportHeight-(compact?16:44)));
        Background=Brush.Parse("#191B22");BorderBrush=Brush.Parse("#34363F");BorderThickness=new Thickness(1);
        CornerRadius=new CornerRadius(16);Padding=new Thickness(pad,pad,pad,compact?12:center?22:16);
        VerticalAlignment=VerticalAlignment.Center;HorizontalAlignment=HorizontalAlignment.Center;
        var grid=new Grid{RowDefinitions=new RowDefinitions("Auto,*,Auto"),RowSpacing=compact?10:center?22:15};
        var header=new Grid{ColumnDefinitions=new ColumnDefinitions("*,Auto,Auto"),ColumnSpacing=compact?4:9};
        var mark=new Border{Width=icon,Height=icon,CornerRadius=new CornerRadius(center?12:10),Background=Lavender,
            Child=Label("F5",compact?13:center?18:15,Brush.Parse("#16151D"))};
        var title=Label("Администратор",compact?13:center?19:15,Ink);
        title.HorizontalAlignment=HorizontalAlignment.Left;title.TextTrimming=TextTrimming.CharacterEllipsis;
        var sender=new Grid{ColumnDefinitions=new ColumnDefinitions("Auto,*"),ColumnSpacing=compact?8:12,Background=Brushes.Transparent};
        Grid.SetColumn(title,1);sender.Children.Add(mark);sender.Children.Add(title);
        header.Children.Add(sender);Grip=sender;
        time=Label("",center?15:13,Lavender);
        var badge=new Border{Background=Brush.Parse("#2C283D"),CornerRadius=new CornerRadius(8),
            Padding=new Thickness(8,4),MinWidth=compact?40:center?60:52,VerticalAlignment=VerticalAlignment.Center,Child=time};
        Grid.SetColumn(badge,1);header.Children.Add(badge);
        if(!center){
            var close=new Button{Theme=AgentButtonTheme.Shared,Content="×",FontSize=21,Padding=new Thickness(0),Width=28,Height=28,CornerRadius=new CornerRadius(8),
                Foreground=Brush.Parse("#BDC0CC"),Background=Brushes.Transparent,BorderThickness=new Thickness(0),Focusable=false,
                VerticalAlignment=VerticalAlignment.Center,HorizontalContentAlignment=HorizontalAlignment.Center,
                VerticalContentAlignment=VerticalAlignment.Center};
            AutomationProperties.SetName(close,"Закрыть уведомление");
            close.Click+=(_,_)=>dismiss();
            Grid.SetColumn(close,2);header.Children.Add(close);
        }
        var message=new TextBlock{Text=body,TextWrapping=TextWrapping.Wrap,FontSize=compact?15:center?22:17,
            LineHeight=compact?21:center?31:24,Foreground=Ink};
        text=new ScrollViewer{HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Content=message,AllowAutoHide=false};
        text.ScrollChanged+=(_,_)=>{
            // Fluent scrollbars can overlay the content instead of taking up a column.
            var inset=text.Extent.Height>text.Viewport.Height&&text.Viewport.Height>0?18:0;
            if(message.Margin.Right!=inset)message.Margin=new Thickness(0,0,inset,0);
        };
        var fill=new Border{Background=Lavender,CornerRadius=new CornerRadius(3),
            RenderTransform=remaining,RenderTransformOrigin=new RelativePoint(0,.5,RelativeUnit.Relative)};
        var bar=new Border{Background=Brush.Parse("#353647"),Height=center?5:4,CornerRadius=new CornerRadius(3),Child=fill};
        Grid.SetRow(text,1);
        var footer=new StackPanel{Spacing=8};
        if(center){
            inputStatus=new TextBlock{Text="Проверка блокировки ввода…",TextWrapping=TextWrapping.Wrap,
                Foreground=Lavender,FontSize=compact?11:13,MinHeight=compact?30:36};
            footer.Children.Add(inputStatus);
        }
        footer.Children.Add(bar);Grid.SetRow(footer,2);
        grid.Children.Add(header);grid.Children.Add(text);grid.Children.Add(footer);Child=grid;
    }
    internal void InputStatus(GuestNoticeInputGuard.State state){
        if(inputStatus==null)return;
        string label=state switch{
            GuestNoticeInputGuard.State.Blocked=>"Windows приняла ограничение · Ctrl+Alt+Del — безопасный выход",
            GuestNoticeInputGuard.State.Pending=>"Нажмите на сообщение, если игра сохранила фокус",
            _=>"Блокировка ввода не подтверждена · обычное окно"
        };
        if(label==lastInputStatus)return;
        lastInputStatus=label;inputStatus.Text=label;
    }
    internal void Update(GuestNoticeClock clock,long now){
        var seconds=clock.Seconds(now);
        if(displayedSeconds!=seconds){time.Text=seconds+" с";displayedSeconds=seconds;}
        remaining.ScaleX=clock.Fraction(now);
    }
}
