using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using F5.Shared;
using System.Globalization;

namespace F5.AgentInternal;

internal sealed partial class LocalWindow {
    GameProgressWindow? gameProgressWindow;
    bool gameProgressDismissed;
    partial void ShowGameProgress(GameProgress? value){
        if(value==null||exiting||!desktopAvailable){
            var current=gameProgressWindow;
            gameProgressWindow=null;
            current?.Close();
            gameProgressDismissed=false;
            return;
        }
        if(gameProgressDismissed||!value.Valid())return;
        try{
            if(gameProgressWindow==null){
                var popup=gameProgressWindow=new GameProgressWindow();
                popup.Closed+=(_,_)=>{
                    if(gameProgressWindow==popup){gameProgressDismissed=true;gameProgressWindow=null;}
                };
                popup.Update(value);
                popup.Present();
            }else gameProgressWindow.Update(value);
        }catch(Exception e) when(e is not OutOfMemoryException){
            WriteLog("GameProgress · "+e.GetType().Name);
            gameProgressDismissed=true;
        }
    }
}

// Progress is a passive overlay. Dismissing it neither cancels nor repeats the job.
internal sealed class GameProgressWindow : Window {
    static readonly IBrush Primary=Brush.Parse("#F5F7FF"), Muted=Brush.Parse("#B4C0DA"), Mint=Brush.Parse("#71E0C4");
    static TextBlock Caption(string text,double size,IBrush color,bool strong=false)=>new(){
        Text=text,FontSize=size,Foreground=color,FontWeight=strong?FontWeight.SemiBold:FontWeight.Normal,
        VerticalAlignment=VerticalAlignment.Center,TextTrimming=TextTrimming.CharacterEllipsis
    };
    readonly TextBlock title=Caption("",22,Primary,true),sub=Caption("",14,Muted),
        elapsed=Caption("—",18,Primary,true),read=Caption("—",18,Primary,true),written=Caption("—",18,Primary,true),
        activity=Caption("",13,Mint,true);
    readonly Grid stats=new(){ColumnDefinitions=new("*,*,*")};
    readonly ProgressBar bar=new(){Height=5,Foreground=Mint,Background=Brush.Parse("#324058"),IsIndeterminate=true};
    public GameProgressWindow(){
        Title="F5 · GTA 6";Width=424;SizeToContent=SizeToContent.Height;ShowActivated=false;
        CanResize=false;ShowInTaskbar=false;Topmost=true;SystemDecorations=SystemDecorations.None;
        WindowStartupLocation=WindowStartupLocation.Manual;
        Background=Brushes.Transparent;TransparencyLevelHint=[WindowTransparencyLevel.Transparent];
        var logo=new Border{Width=31,Height=26,CornerRadius=new(7),Background=Brush.Parse("#E8593D"),
            Child=new TextBlock{Text="F5",FontSize=15,FontWeight=FontWeight.Bold,Foreground=Brushes.White,
                VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center}};
        var header=new Grid{ColumnDefinitions=new("Auto,*,Auto")};
        var game=Caption("ПОДГОТОВКА ИГРЫ",13,Primary,true);game.Margin=new(12,0);
        var close=new Button{Content="×",FontSize=21,Padding=new(4,0),Foreground=Muted,Background=Brushes.Transparent,
            BorderThickness=new(0),Width=32,Height=32,HorizontalContentAlignment=HorizontalAlignment.Center,Cursor=new(StandardCursorType.Hand)};
        close.Click+=(_,_)=>Close();
        ToolTip.SetTip(close,"Скрыть индикатор. Задание продолжится.");
        AutomationProperties.SetName(close,"Скрыть индикатор запуска GTA 6");
        Grid.SetColumn(game,1);Grid.SetColumn(close,2);
        header.Children.Add(logo);header.Children.Add(game);header.Children.Add(close);
        header.PointerPressed+=(_,e)=>{if(!e.Handled&&!close.IsPointerOver&&e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)BeginMoveDrag(e);};
        void Metric(int index,string name,TextBlock value){
            var col=new StackPanel{Spacing=3,Children={Caption(name,13,Muted),value}};
            Grid.SetColumn(col,index);stats.Children.Add(col);
        }
        Metric(0,"Прошло",elapsed);Metric(1,"Прочитано",read);Metric(2,"Записано",written);
        sub.TextWrapping=TextWrapping.Wrap;
        var primary=new StackPanel{Spacing=5,Children={title,sub}};
        var state=new Grid{ColumnDefinitions=new("Auto,*"),Children={
            new Border{Background=Mint,Width=8,Height=8,CornerRadius=new(4),Margin=new(0,0,9,0)},activity}};
        Grid.SetColumn(activity,1);
        var content=new StackPanel{Spacing=16,Margin=new(22,14,22,18),Children={header,primary,bar,stats,
            new Border{Height=1,Background=Brush.Parse("#364053")},state}};
        Content=new Border{BorderBrush=Brush.Parse("#455069"),Background=Brush.Parse("#191F2C"),
            BorderThickness=new(1),CornerRadius=new(15),Child=new StackPanel{Children={GtaCover.Banner(),content}}};
        Opened+=(_,_)=>GuestFloating.NoActivate(this);
    }
    internal void Present(){
        if(Screens.Primary is {} screen){
            var area=screen.WorkingArea;
            Width=Math.Min(Width,Math.Max(260,area.Width/screen.Scaling-24));
            var width=(int)Math.Ceiling(Width*screen.Scaling);
            Position=GuestFloating.Clamp(area,new(area.Right-width-24,area.Y+24),width,(int)(295*screen.Scaling));
        }
        Show();
    }
    static string SizeLabel(long? bytes){
        if(bytes==null)return "—";
        var large=bytes>=1_000_000_000;
        return (bytes.Value/(large?1_000_000_000m:1_000_000m)).ToString("0.0",CultureInfo.InvariantCulture)
            .Replace('.',',')+(large?" ГБ":" МБ");
    }
    internal void Update(GameProgress value){
        var preparing=value.Stage==GameStage.Preparing;
        stats.IsVisible=preparing;
        elapsed.Text=TimeSpan.FromSeconds(value.Seconds).ToString(@"hh\:mm\:ss");
        read.Text=SizeLabel(value.ReadBytes);written.Text=SizeLabel(value.WrittenBytes);
        (title.Text,sub.Text,activity.Text)=value.Stage switch{
            GameStage.Checking=>("Проверка файлов","Сверяем игровой комплект с разрешением на этом ПК.","Проверка версии и расположения"),
            GameStage.Cached=>("Кэш уже готов","Повторный прогрев не требуется.","Проверка завершена"),
            GameStage.Launching=>("Запуск GTA 6","Ожидаем появления окна игры.","Открываем игру через VODKA"),
            _=>("Подготовка шейдеров","Игра откроется после успешного прогрева.",value.WrittenBytes>5_000_000?"Обработка и запись кэша":"Чтение игровых файлов")
        };
    }
}
