using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Portal=F5.AgentInternal.GuestPortalUi;

namespace F5.AgentInternal;

/// <summary>Layout only. The guest coordinator owns every action, grant and visibility decision.</summary>
internal static class GuestLauncher {
    internal static Button Link(string name,string icon){
        var button=Portal.Button(name,quiet:true);
        AutomationProperties.SetName(button,name);
        ToolTip.SetTip(button,name);
        var label=Portal.Text(name,14,strong:true);
        label.VerticalAlignment=VerticalAlignment.Center;
        button.Content=NeonUi.IconLabel(icon,label);
        button.HorizontalContentAlignment=HorizontalAlignment.Stretch;
        return button;
    }

    internal static Control Home(string nick,Button[] links,Button logout,Control game){
        var name=Portal.Text(nick,17,strong:true);
        name.TextWrapping=TextWrapping.NoWrap;
        name.TextTrimming=TextTrimming.CharacterEllipsis;
        var identity=new StackPanel{Spacing=2,Children={Portal.Text("Мой профиль",12,Portal.Muted),name}};
        var letter=Portal.Text(System.Globalization.StringInfo.GetNextTextElement(nick).ToUpperInvariant(),17,Portal.Background,true);
        letter.VerticalAlignment=VerticalAlignment.Center;
        letter.HorizontalAlignment=HorizontalAlignment.Center;
        var avatar=new Border{CornerRadius=new(20),Background=Portal.Accent,Width=36,Height=36,Child=letter};
        var profile=new Grid{ColumnDefinitions=new("Auto,*"),ColumnSpacing=10,Children={avatar,identity}};
        ToolTip.SetTip(profile,nick);
        Grid.SetColumn(identity,1);
        var list=new Grid{VerticalAlignment=VerticalAlignment.Top};
        foreach(var link in links)list.Children.Add(link);
        var rail=new Grid{RowDefinitions=new("Auto,*,Auto"),Children={profile,list,logout}};
        Grid.SetRow(list,1);Grid.SetRow(logout,2);
        var side=NeonUi.Panel(rail);
        var content=Scroller(game);
        var root=new Grid{Children={side,content}};
        Grid.SetColumn(content,1);
        void Arrange(Size size){
            bool tiny=size.Height<195,paired=size.Height<310,icons=paired||size.Width<580,shortView=size.Height<390,compact=size.Height<535;
            double width=tiny?120:paired?92:icons?62:Math.Clamp(size.Width*.245,193,292);
            root.ColumnDefinitions=new(){new(new GridLength(width)),new(GridLength.Star)};
            root.Margin=new(tiny?2:shortView?5:compact?9:16);
            root.ColumnSpacing=compact?9:16;
            side.Padding=new(tiny?2:icons||shortView?5:compact?8:13);
            rail.ColumnDefinitions=new(tiny?"*,*":"*");
            Grid.SetColumnSpan(list,tiny?2:1);
            Grid.SetRow(logout,tiny?0:2);Grid.SetColumn(logout,tiny?1:0);
            identity.IsVisible=!icons;
            profile.HorizontalAlignment=icons?HorizontalAlignment.Center:HorizontalAlignment.Stretch;
            profile.Margin=icons?new(0):new(6,0);
            list.RowSpacing=shortView?1:compact?3:7;
            int columns=tiny?3:paired?2:1;
            list.ColumnDefinitions=new(tiny?"*,*,*":paired?"*,*":"*");
            list.RowDefinitions=new(string.Join(",",Enumerable.Repeat("Auto",(links.Length+columns-1)/columns)));
            for(int i=0;i<links.Length;i++){
                Grid.SetRow(links[i],i/columns);
                Grid.SetColumn(links[i],i%columns);
            }
            rail.RowSpacing=shortView?4:compact?8:18;
            foreach(var b in links.Append(logout)){
                var row=(Grid)b.Content!;
                row.Children[1].IsVisible=!icons;
                ((TextBlock)row.Children[1]).FontSize=compact?13:14;
                row.HorizontalAlignment=icons?HorizontalAlignment.Center:HorizontalAlignment.Stretch;
                row.ColumnSpacing=icons?0:8;
                b.MinHeight=shortView?29:compact?35:46;
                b.Padding=new(icons?0:7,shortView?3:6);
            }
        }
        Arrange(new(768,360));
        var page=new Border{Child=root};
        page.SizeChanged+=(_,e)=>Arrange(e.NewSize);
        return page;
    }

    internal static Control SignIn(StackPanel form,Grid choices,Control game,Action<bool,bool> compactForm){
        var side=NeonUi.Panel(form);
        form.VerticalAlignment=VerticalAlignment.Center;
        var root=new Grid{Children={side,game}};
        return View(root,size=>{
            bool stack=size.Width<574,compact=size.Height<480;
            bool shortView=size.Height<320;
            root.Margin=new(compact?7:16);
            root.ColumnSpacing=root.RowSpacing=compact?9:16;
            root.ColumnDefinitions=stack?new("*"):new(){new(new GridLength(Math.Clamp(size.Width*.405,244,650))),new(GridLength.Star)};
            root.RowDefinitions=new(stack?"Auto,*":"*");
            Grid.SetRow(game,stack?1:0);Grid.SetColumn(game,stack?0:1);
            side.Padding=new(shortView?6:compact?10:22);
            form.Spacing=shortView?3:compact?7:17;
            choices.ColumnDefinitions=new(stack?"*,*,*,*":"*,*");
            choices.RowDefinitions=new(stack?"Auto":"Auto,Auto");
            for(int i=0;i<choices.Children.Count;i++){
                Grid.SetRow(choices.Children[i],stack?0:i/2);Grid.SetColumn(choices.Children[i],stack?i:i%2);
            }
            compactForm(compact,stack);
        });
    }

    static ScrollViewer Scroller(Control content)=>new(){
        Content=content,HorizontalContentAlignment=HorizontalAlignment.Stretch,
        VerticalContentAlignment=VerticalAlignment.Stretch,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled
    };

    // Only the viewport knows the space left after window chrome and mandatory notices.
    static ScrollViewer View(Grid root,Action<Size> arrange){
        var view=Scroller(root);
        arrange(new(768,360));
        view.SizeChanged+=(_,e)=>arrange(e.NewSize);
        return view;
    }
}
