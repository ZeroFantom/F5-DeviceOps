using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;

namespace F5.AgentInternal;
internal class F5Dialog : Window {
    readonly Border shell;
    readonly ContentControl body=new();
    public object? Body {get=>body.Content;set=>body.Content=value;}
    public F5Dialog(string title,double width=700,double height=440){
        Title="F5 / "+title;Width=width;Height=height;MinWidth=Math.Min(440,width);MinHeight=Math.Min(260,height);WindowStartupLocation=WindowStartupLocation.CenterOwner;
        SystemDecorations=SystemDecorations.None;Background=Brushes.Transparent;TransparencyLevelHint=[WindowTransparencyLevel.Transparent];
        var root=new Grid{RowDefinitions=new RowDefinitions("52,*")};var bar=new Grid{ColumnDefinitions=new ColumnDefinitions("*,Auto"),Margin=new Thickness(18,0,9,0)};
        var brand=Ui.Text("F5  /  "+title,17);brand.Foreground=Brush.Parse("#B3A0FF");brand.VerticalAlignment=VerticalAlignment.Center;brand.PointerPressed+=(_,e)=>{if(e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)BeginMoveDrag(e);};bar.Children.Add(brand);
        var buttons=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center,Spacing=4};var min=Ui.CaptionButton("−","Свернуть");min.Click+=(_,_)=>WindowState=WindowState.Minimized;var max=Ui.CaptionButton("□","Развернуть или восстановить");max.Click+=(_,_)=>WindowState=WindowState==WindowState.Maximized?WindowState.Normal:WindowState.Maximized;var close=Ui.CaptionButton("×","Закрыть");close.Click+=(_,_)=>Close();buttons.Children.Add(min);buttons.Children.Add(max);buttons.Children.Add(close);Grid.SetColumn(buttons,1);bar.Children.Add(buttons);root.Children.Add(bar);Grid.SetRow(body,1);root.Children.Add(body);shell=new Border{Background=Brush.Parse("#10101A"),BorderBrush=Brush.Parse("#38334B"),BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(18),ClipToBounds=true,Child=root};Content=shell;
        PropertyChanged+=(_,e)=>{if(e.Property==WindowStateProperty){shell.CornerRadius=WindowState==WindowState.Normal?new CornerRadius(18):new CornerRadius(0);max.Content=WindowState==WindowState.Maximized?"❐":"□";}};
        Opened+=(_,_)=>Ui.FitWindow(this);
    }
}
internal static class Ui {
    internal static TextBlock Text(string text,double size=14)=>new(){Text=text,FontSize=size,Foreground=Brush.Parse("#F4F1FF"),TextWrapping=TextWrapping.Wrap};
    // Shared visual primitives; no authentication or execution logic belongs here.
    internal static Button ActionButton(string label,bool primary=false,bool wrap=false){
        var b=new Button{Content=wrap?new TextBlock{Text=label,TextWrapping=TextWrapping.Wrap}:label,
            CornerRadius=new CornerRadius(12),Padding=new Thickness(14,9),Margin=new Thickness(0,0,6,6),MinHeight=38,
            HorizontalContentAlignment=HorizontalAlignment.Center,VerticalContentAlignment=VerticalAlignment.Center,
            Background=Brush.Parse(primary?"#BCAEFF":"#242133"),Foreground=Brush.Parse(primary?"#101019":"#F0EFF7"),
            BorderThickness=new Thickness(1),BorderBrush=Brush.Parse(primary?"#BCAEFF":"#393348")};
        Avalonia.Automation.AutomationProperties.SetName(b,label);
        return b;
    }
    internal static Button Button(string label)=>ActionButton(label);
    internal static Button CaptionButton(string glyph,string label){
        var b=ActionButton(glyph);b.Width=34;b.Height=32;b.MinWidth=0;b.MinHeight=0;b.Margin=new Thickness(0);b.Padding=new Thickness(0);
        ToolTip.SetTip(b,label);Avalonia.Automation.AutomationProperties.SetName(b,label);return b;
    }
    internal static void FitWindow(Window window){
        if(window.WindowState!=WindowState.Normal)return;
        var screen=window.Screens.ScreenFromWindow(window)??window.Screens.Primary;if(screen==null||screen.Scaling<=0)return;
        var area=screen.WorkingArea;var width=Math.Max(1,area.Width/screen.Scaling-16);var height=Math.Max(1,area.Height/screen.Scaling-16);
        window.MinWidth=Math.Min(window.MinWidth,width);window.MinHeight=Math.Min(window.MinHeight,height);
        window.Width=Math.Max(window.MinWidth,Math.Min(window.Width,width));
        window.Height=Math.Max(window.MinHeight,Math.Min(window.Height,height));
        var x=Math.Clamp(window.Position.X,area.X,Math.Max(area.X,area.Right-(int)Math.Ceiling(window.Width*screen.Scaling)));
        var y=Math.Clamp(window.Position.Y,area.Y,Math.Max(area.Y,area.Bottom-(int)Math.Ceiling(window.Height*screen.Scaling)));
        window.Position=new PixelPoint(x,y);
    }
    internal static async Task<bool> Confirm(Window owner,string message){var w=new F5Dialog("Подтверждение",540,310);var p=new StackPanel{Margin=new Thickness(22),Spacing=16};p.Children.Add(Text(message));var buttons=new WrapPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};var yes=ActionButton("Подтвердить",true);yes.Click+=(_,_)=>w.Close(true);var no=Button("Отмена");no.Click+=(_,_)=>w.Close(false);buttons.Children.Add(no);buttons.Children.Add(yes);p.Children.Add(buttons);w.Body=new ScrollViewer{Content=p};return await w.ShowDialog<bool?>(owner)==true;}
    internal static async Task Notice(Window owner,string message){var w=new F5Dialog("Сообщение",540,300);var p=new StackPanel{Margin=new Thickness(22),Spacing=12};p.Children.Add(Text(message));var b=Button("Закрыть");b.Click+=(_,_)=>w.Close();p.Children.Add(b);w.Body=new ScrollViewer{Content=p};await w.ShowDialog(owner);}
    static FilePickerFileType Type(string filter){var parts=filter.Split('|');return new FilePickerFileType(parts[0]){Patterns=parts.Length>1?parts[1].Split(';'):new[]{"*"}};}
    internal static async Task<string?> Pick(Window owner,string filter){var files=await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions{Title="Выберите файл",AllowMultiple=false,FileTypeFilter=new[]{Type(filter)}});return files.Count==1?files[0].TryGetLocalPath():null;}
    internal static async Task<string?> Save(Window owner,string filter,string name){var file=await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions{Title="Сохранить файл",SuggestedFileName=name,FileTypeChoices=new[]{Type(filter)},ShowOverwritePrompt=true});return file?.TryGetLocalPath();}
    internal static Window ErrorWindow(string message){var w=new F5Dialog("Обслуживание",540,310);var p=new StackPanel{Margin=new Thickness(22),Spacing=12};p.Children.Add(Text(message));var close=Button("Закрыть");close.Click+=(_,_)=>w.Close();p.Children.Add(close);w.Body=new ScrollViewer{Content=p};return w;}
}
