using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Portal=F5.AgentInternal.GuestPortalUi;

namespace F5.AgentInternal;

// Only the calling surface knows which authenticated participant sent a message.
internal static class GuestConversation {
    internal static void Configure(ScrollViewer view,StackPanel feed,TextBox input,string label){
        view.HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled;
        view.HorizontalContentAlignment=HorizontalAlignment.Stretch;
        view.VerticalContentAlignment=VerticalAlignment.Stretch;
        AutomationProperties.SetName(view,label);
        AutomationProperties.SetName(input,input.Watermark??label);
        input.Background=Portal.Field;input.Foreground=Portal.Ink;input.CornerRadius=new(12);
        input.Padding=new(12,8);input.FontSize=15;input.MinHeight=40;input.MinWidth=0;
        view.ScrollChanged+=(_,e)=>{
            if(e.ViewportDelta.Y==0)return;
            var remaining=view.Extent.Height-e.ExtentDelta.Y-(view.Viewport.Height-e.ViewportDelta.Y)
                -(view.Offset.Y-e.OffsetDelta.Y);
            if(remaining<24)view.ScrollToEnd();
        };
        view.SizeChanged+=(_,_)=>{
            foreach(var child in feed.Children)child.MaxWidth=Width(view);
        };
    }
    static double Width(ScrollViewer view)=>Math.Clamp(view.Bounds.Width*.82,160,640);
    internal static Control Empty(string title,string subtitle){
        var stamp=new Border{Background=NeonUi.Selected(),CornerRadius=new(16),Height=40,Width=40,
            HorizontalAlignment=HorizontalAlignment.Center,Child=NeonUi.Icon("Комнаты",Portal.Accent)};
        var heading=Portal.Text(title,17,strong:true);
        var detail=Portal.Text(subtitle,13,Portal.Muted);
        heading.TextAlignment=detail.TextAlignment=TextAlignment.Center;
        var panel=new StackPanel{Spacing=6,VerticalAlignment=VerticalAlignment.Center,
            HorizontalAlignment=HorizontalAlignment.Center,MaxWidth=365,Children={stamp,heading,detail}};
        var box=new Grid{Children={panel}};
        box.SizeChanged+=(_,_)=>{
            stamp.IsVisible=box.Bounds.Height>=118;
            detail.IsVisible=box.Bounds.Height>=65;
        };
        return box;
    }
    internal static Border Bubble(ScrollViewer view,bool mine,string nick,DateTimeOffset at,string text,Control? relation=null,bool station=false){
        var author=mine?(station?"С этого ПК · "+nick:"Вы"):"Игрок · "+nick;
        var caption=Portal.Text(author,13,mine?Portal.Accent:NeonUi.Cyan,true);
        caption.VerticalAlignment=VerticalAlignment.Center;
        var time=Portal.Text(at.ToLocalTime().ToString("HH:mm"),12,Portal.Muted);
        time.VerticalAlignment=VerticalAlignment.Center;
        var header=new Grid{ColumnDefinitions=new("*,Auto,Auto"),ColumnSpacing=8,Children={caption,time}};
        Grid.SetColumn(time,1);
        if(relation!=null){Grid.SetColumn(relation,2);header.Children.Add(relation);}
        var body=new SelectableTextBlock{Text=text,TextWrapping=TextWrapping.Wrap,Foreground=Portal.Ink,FontSize=15,LineHeight=21};
        AutomationProperties.SetName(body,author+" · "+text);
        return new Border{MaxWidth=Width(view),Padding=new(14,9),Margin=new(0,0,10,0),
            HorizontalAlignment=mine?HorizontalAlignment.Right:HorizontalAlignment.Left,
            Background=mine?NeonUi.Gradient("#4C3A78","#3B3060"):Portal.Field,
            CornerRadius=mine?new(16,16,5,16):new(16,16,16,5),
            Child=new StackPanel{Spacing=4,Children={header,body}}};
    }
}
