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
        var buttons=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center,Spacing=4};var min=Ui.Button("—");min.Click+=(_,_)=>WindowState=WindowState.Minimized;var max=Ui.Button("□");max.Click+=(_,_)=>WindowState=WindowState==WindowState.Maximized?WindowState.Normal:WindowState.Maximized;var close=Ui.Button("×");close.Click+=(_,_)=>Close();buttons.Children.Add(min);buttons.Children.Add(max);buttons.Children.Add(close);Grid.SetColumn(buttons,1);bar.Children.Add(buttons);root.Children.Add(bar);Grid.SetRow(body,1);root.Children.Add(body);shell=new Border{Background=Brush.Parse("#10101A"),BorderBrush=Brush.Parse("#38334B"),BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(18),ClipToBounds=true,Child=root};Content=shell;
        PropertyChanged+=(_,e)=>{if(e.Property==WindowStateProperty)shell.CornerRadius=WindowState==WindowState.Normal?new CornerRadius(18):new CornerRadius(0);};
    }
}
internal static class Ui {
    internal static TextBlock Text(string text,double size=14)=>new(){Text=text,FontSize=size,Foreground=Brush.Parse("#F4F1FF"),TextWrapping=TextWrapping.Wrap};
    internal static Button Button(string label)=>new(){Content=label,CornerRadius=new CornerRadius(9),Padding=new Thickness(12,9),Margin=new Thickness(3),Background=Brush.Parse("#29243A"),Foreground=Brush.Parse("#F4F1FF")};
    internal static async Task<bool> Confirm(Window owner,string message){var w=new F5Dialog("Подтверждение",540,310);var p=new StackPanel{Margin=new Thickness(22),Spacing=16};p.Children.Add(Text(message));var buttons=new StackPanel{Orientation=Orientation.Horizontal,Spacing=8};var yes=Button("Подтвердить");yes.Click+=(_,_)=>w.Close(true);var no=Button("Отмена");no.Click+=(_,_)=>w.Close(false);buttons.Children.Add(no);buttons.Children.Add(yes);p.Children.Add(buttons);w.Body=new ScrollViewer{Content=p};return await w.ShowDialog<bool?>(owner)==true;}
    internal static async Task Notice(Window owner,string message){var w=new F5Dialog("Сообщение",540,300);var p=new StackPanel{Margin=new Thickness(22),Spacing=12};p.Children.Add(Text(message));var b=Button("Закрыть");b.Click+=(_,_)=>w.Close();p.Children.Add(b);w.Body=new ScrollViewer{Content=p};await w.ShowDialog(owner);}
    static FilePickerFileType Type(string filter){var parts=filter.Split('|');return new FilePickerFileType(parts[0]){Patterns=parts.Length>1?parts[1].Split(';'):new[]{"*"}};}
    internal static async Task<string?> Pick(Window owner,string filter){var files=await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions{Title="Выберите файл",AllowMultiple=false,FileTypeFilter=new[]{Type(filter)}});return files.Count==1?files[0].TryGetLocalPath():null;}
    internal static async Task<string?> Save(Window owner,string filter,string name){var file=await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions{Title="Сохранить файл",SuggestedFileName=name,FileTypeChoices=new[]{Type(filter)},ShowOverwritePrompt=true});return file?.TryGetLocalPath();}
    internal static Window ErrorWindow(string message){var w=new F5Dialog("Обслуживание",540,310);var p=new StackPanel{Margin=new Thickness(22),Spacing=12};p.Children.Add(Text(message));var close=Button("Закрыть");close.Click+=(_,_)=>w.Close();p.Children.Add(close);w.Body=new ScrollViewer{Content=p};return w;}
}
