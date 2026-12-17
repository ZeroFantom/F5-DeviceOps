#if F5_LINUX_UNIFIED
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using F5.LinuxAgent;
using F5.Shared;
using FluentAvalonia.Styling;
using System.Diagnostics;
using System.Runtime.Versioning;

[SupportedOSPlatform("linux")]
internal sealed class LinuxDesktop(Func<string[], LinuxHost?, Task> run, CancellationToken stop) : Application {
    const string Panel = "http://127.0.0.1:5275/";
    const string Ink = "#F5F5FA", Muted = "#B1B6CB", Accent = "#C3B5FF", Surface = "#1D202C";
    static readonly FontFamily UiFont = new("Ubuntu, Noto Sans, DejaVu Sans, Liberation Sans");
    IClassicDesktopStyleApplicationLifetime desktop = null!;
    Window window = null!;
    LinuxHost? host;
    Task server = Task.CompletedTask;

    internal static async Task Launch(Func<string[], LinuxHost?, Task> run) {
        using var stop = new CancellationTokenSource();
        LinuxDesktop? app = null;
        try {
            var result = AppBuilder.Configure(() => app = new LinuxDesktop(run, stop.Token)).UseX11().UseSkia()
                .StartWithClassicDesktopLifetime([], ShutdownMode.OnLastWindowClose);
            if (Environment.ExitCode == 0) Environment.ExitCode = result;
        } finally {
            stop.Cancel();
            try { if (app != null) await app.server.ConfigureAwait(false); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
    }

    public override void Initialize() {
        RequestedThemeVariant = ThemeVariant.Dark;
        Styles.Add(new FluentAvaloniaTheme { CustomAccentColor = Color.Parse(Accent) });
    }

    public override void OnFrameworkInitializationCompleted() {
        desktop = (IClassicDesktopStyleApplicationLifetime)ApplicationLifetime!;
        desktop.MainWindow = window = new Window {
            Title = "F5 DeviceOps · Linux", Width = 690, Height = 535, MinWidth = 460, MinHeight = 350,
            FontFamily = UiFont, Background = Brush.Parse("#11131B"), WindowStartupLocation = WindowStartupLocation.CenterScreen
        };
        // Glyphs use vector outlines so the launcher also works without Windows symbol fonts.
        const string both = "M0 1H14V6H12V3H2V18H6V20H0Z M4 5H8V7H4Z M8 8H24V20H8Z M10 10V18H22V10Z M15 20H17V22H20V24H12V22H15Z";
        const string rack = "M1 2H23V11H1Z M3 4V9H21V4Z M5 5.5H8V7.5H5Z M1 13H23V22H1Z M3 15V20H21V15Z M5 16.5H8V18.5H5Z";
        const string monitor = "M0 1H24V18H0Z M2 3V16H22V3Z M11 18H13V21H18V23H6V21H11Z";
        Screen("Что запустить на этом ПК?", new StackPanel { Spacing = 12, Children = {
            Mode(both, "Сервер и агент", "Управлять клубом и видеть этот ПК в рабочих станциях", () => Start(true), true),
            Mode(rack, "Сервер", "Открыть веб-панель для управления другими ПК", () => Start(false)),
            Mode(monitor, "Агент", "Подключить этот ПК к уже работающему серверу", () => ShowAgent(new(), false))
        } });
        base.OnFrameworkInitializationCompleted();
    }

    static TextBlock Text(string text, int size, string color = Ink, bool bold = false) => new() {
        Text = text, FontSize = size, FontFamily = UiFont, Foreground = Brush.Parse(color),
        FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal, VerticalAlignment = VerticalAlignment.Center,
        TextWrapping = TextWrapping.Wrap
    };
    static Grid Pair(Control left, Control right, string columns = "*,Auto") {
        Grid.SetColumn(right, 1);
        return new Grid { ColumnDefinitions = new(columns), ColumnSpacing = 16, Children = { left, right } };
    }
    static Button Mode(string path, string title, string detail, Action start, bool primary = false) {
        var icon = new Border {
            Background = Brush.Parse(primary ? Accent : "#2B3041"), CornerRadius = new(12),
            Width = 48, Height = 48, VerticalAlignment = VerticalAlignment.Center,
            Child = new PathIcon { Data = Geometry.Parse(path), Width = 23, Height = 23,
                Foreground = Brush.Parse(primary ? "#241941" : Accent) }
        };
        var labels = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center,
            Children = { Text(title, 18, bold: true), Text(detail, 14, Muted) } };
        var arrow = new PathIcon { Data = Geometry.Parse("M0 0L2 0L10 8L2 16L0 16L8 8Z"),
            Width = 10, Height = 16, Foreground = Brush.Parse(primary ? Accent : Muted) };
        var button = new Button {
            Content = Pair(Pair(icon, labels, "Auto,*"), arrow), MinHeight = 91, Padding = new(20, 14),
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            CornerRadius = new(14), Background = Brush.Parse(primary ? "#29253F" : Surface),
            BorderBrush = Brush.Parse(primary ? "#7965BA" : "#333749"), BorderThickness = new(1)
        };
        AutomationProperties.SetName(button, title + ". " + detail);
        button.Click += (_, _) => start();
        return button;
    }

    void Screen(string heading, Control body) {
        var logo = new Border { Background = Brush.Parse(Accent), Padding = new(11, 7), CornerRadius = new(10),
            Child = Text("F5", 19, "#151223", true) };
        var banner = Pair(Pair(logo, Text("DeviceOps", 18, bold: true), "Auto,*"),
            Text("Linux x64  ·  v" + ReleaseVersion.Current, 13, Muted));
        window.Content = new ScrollViewer {
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = new StackPanel { Margin = new(30, 26), VerticalAlignment = VerticalAlignment.Center,
                MaxWidth = 680, Spacing = 24, Children = { banner, Text(heading, 26, bold: true), body } }
        };
    }

    void Start(bool withAgent) {
        if (host != null) return;
        Screen("Запускаем сервер", new ProgressBar { IsIndeterminate = true, Height = 4 });
        host = new LinuxHost(withAgent, stop, (status, code, options) =>
            Dispatcher.UIThread.Post(() => Render(status, code, options)));
        server = Task.Run(async () => {
            await run([], host);
            // Kestrel handles SIGTERM itself. Close its UI and the local agent as well.
            // A failed startup leaves the diagnostic on screen until the operator closes it.
            if (!stop.IsCancellationRequested && Environment.ExitCode == 0)
                Dispatcher.UIThread.Post(() => desktop.Shutdown());
        });
    }

    static Button OpenPanel(bool setup = false) {
        var url = setup ? Panel + "setup" : Panel;
        var button = new Button { Content = setup ? "Открыть настройку" : "Открыть веб-панель",
            FontFamily = UiFont, Padding = new(16, 10), CornerRadius = new(8), Classes = { "accent" } };
        ToolTip.SetTip(button, url);
        button.Click += (_, _) => {
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose(); }
            catch { button.Content = url; }
        };
        return button;
    }

    void Render(string status, string? code, Options? options) {
        if (stop.IsCancellationRequested || !window.IsVisible) return;
        if (options != null && window is not StationWindow) {
            ShowAgent(options, true);
            return;
        }
        var error = status.StartsWith("Ошибка", StringComparison.Ordinal);
        var body = new StackPanel { Spacing = 18, Children = { Text(status, 16, error ? "#FFADAF" : Muted) } };
        if (code != null) {
            // Deliberately non-selectable. The one-time code never enters the browser URL, clipboard or logs.
            var token = Text(code, 21, Ink, true);
            token.FontFamily = new("Ubuntu Mono, DejaVu Sans Mono, Liberation Mono");
            token.TextWrapping = TextWrapping.NoWrap;
            body.Children.Add(new Border { Background = Brush.Parse(Surface), CornerRadius = new(14), Padding = new(20),
                Child = new StackPanel { Spacing = 9, Children = {
                    Text("Одноразовый код  ·  10 минут", 14, Accent, true),
                    new Viewbox { Child = token, StretchDirection = Avalonia.Media.StretchDirection.DownOnly,
                        HorizontalAlignment = HorizontalAlignment.Left },
                    Text("Введите код в браузере. Никому его не сообщайте.", 14, Muted)
                } }
            });
            var renew = new Button { Content = "Новый код", FontFamily = UiFont, Padding = new(15, 10), CornerRadius = new(8) };
            var warning = Text("Новый код завершит текущий сеанс настройки в браузере.", 14, "#FFD093");
            warning.IsVisible = false;
            renew.Click += (_, _) => {
                if (!warning.IsVisible) { warning.IsVisible = true; renew.Content = "Выдать новый код"; return; }
                renew.IsEnabled = false;
                host?.Renew();
            };
            body.Children.Add(new WrapPanel { Children = { OpenPanel(true), new Border { Padding = new(10, 0, 0, 0), Child = renew } } });
            body.Children.Add(warning);
        } else if (!error) {
            body.Children.Add(OpenPanel());
        }
        if (!error) body.Children.Add(Text("При закрытии окна сервер остановится.", 13, Muted));
        Screen(error ? "Сервер недоступен" : code != null ? "Первый запуск" : "Веб-панель F5", body);
    }

    void ShowAgent(Options options, bool withServer) {
        var station = new StationWindow(options);
        if (withServer) {
            station.Title = "F5 · Сервер и агент Linux";
            var header = new Border { Background = Brush.Parse(Surface), Padding = new(26, 10),
                Child = Pair(Text("Сервер · в сети", 15, "#65DEBA", true), OpenPanel()) };
            var content = (Control)station.Content!;
            station.Content = null;
            Grid.SetRow(content, 1);
            station.Content = new Grid { RowDefinitions = new("Auto,*"), Children = { header, content } };
        }
        var previous = window;
        desktop.MainWindow = window = station;
        station.Show();
        previous.Close();
    }
}
#endif
