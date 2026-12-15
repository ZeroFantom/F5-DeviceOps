using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace F5.AgentInternal;

/// <summary>Shared visuals for the guest launcher and the separate PIN gate.</summary>
internal static class GuestPortalUi {
    internal static readonly IBrush Background=Brush.Parse("#101115"),Panel=Brush.Parse("#191B22"),
        Field=Brush.Parse("#252730"),Accent=Brush.Parse("#BDAAFF"),Ink=Brush.Parse("#F4F4F7"),Muted=Brush.Parse("#A5A9B6");
    internal static TextBlock Text(string text,double size=14,IBrush? color=null,bool strong=false)=>new(){
        Text=text,FontSize=size,Foreground=color??Ink,TextWrapping=TextWrapping.Wrap,FontWeight=strong?FontWeight.SemiBold:FontWeight.Normal
    };
    internal static Button Button(string label,bool primary=false,bool quiet=false)=>new(){
        Content=label,MinHeight=quiet?34:44,FontSize=14,FontWeight=FontWeight.SemiBold,
        HorizontalAlignment=HorizontalAlignment.Stretch,HorizontalContentAlignment=HorizontalAlignment.Center,
        VerticalContentAlignment=VerticalAlignment.Center,BorderThickness=new(0),CornerRadius=new(10),
        Background=primary?Accent:quiet?Brushes.Transparent:Field,Foreground=primary?Background:quiet?Accent:Ink,
        Padding=new(14,7)
    };
    internal static StackPanel Input(string label,TextBox input){
        AutomationProperties.SetName(input,label);
        input.Foreground=Ink;input.Background=Field;input.BorderThickness=new(0);
        input.CornerRadius=new(10);input.MinHeight=44;input.Padding=new(14,10);input.FontSize=15;
        input.IsUndoEnabled=input.PasswordChar=='\0';
        return new(){Spacing=7,Children={Text(label,13,Muted),input}};
    }
    internal static ScrollViewer Center(StackPanel panel,Action<bool>? resize=null){
        var card=new Border{Child=panel,Padding=new(30,26),Margin=new(12),Width=460,CornerRadius=new(18),Background=Panel,
            VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center};
        var view=new ScrollViewer{Content=card,HorizontalContentAlignment=HorizontalAlignment.Center,
            VerticalContentAlignment=VerticalAlignment.Center,HorizontalScrollBarVisibility=Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled};
        var spacing=panel.Spacing;
        bool? compact=null;
        view.SizeChanged+=(_,_)=>{
            bool low=view.Bounds.Height<500;
            if(compact==low)return;
            compact=low;card.Margin=new(low?4:12);
            card.Padding=low?new(22,12):new(30,26);
            panel.Spacing=low?10:spacing;
            resize?.Invoke(low);
        };
        return view;
    }
    internal static Grid AppHeader(string title,Action back){
        var heading=Text(title,23,strong:true);heading.VerticalAlignment=VerticalAlignment.Center;
        var button=Button("‹   Назад",quiet:true);button.Click+=(_,_)=>back();
        var header=new Grid{ColumnDefinitions=new("Auto,*"),ColumnSpacing=12,Margin=new(10,8,18,6)};
        Grid.SetColumn(heading,1);header.Children.Add(button);header.Children.Add(heading);
        return header;
    }
}
