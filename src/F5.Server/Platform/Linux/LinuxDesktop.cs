#if F5_LINUX_UNIFIED
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using F5.LinuxAgent;
using F5.Shared;
using FluentAvalonia.Styling;
using System.Diagnostics;
using System.Runtime.Versioning;
using System.Net.Sockets;

[SupportedOSPlatform("linux")]
internal sealed class LinuxDesktop(Func<string[], LinuxHost?, Task> run, string role, Options? options, Socket listener, CancellationToken stop) : Application {
    const string Panel = "http://127.0.0.1:5275/";
    const string Ink = "#F5F5FA", Muted = "#B1B6CB", Accent = "#C3B5FF", Surface = "#1D202C";
    static readonly FontFamily UiFont = new("Ubuntu, Noto Sans, DejaVu Sans, Liberation Sans");
    IClassicDesktopStyleApplicationLifetime desktop = null!;
    Window window = null!;
    LinuxHost? host;
    Task server = Task.CompletedTask, install = Task.CompletedTask;
    LinuxTray? tray;
    WindowIcon logo = null!;
    TextBlock? hint;
    string? menuProblem;
    bool started, exiting, setup, ready, installed, autoHide = true;

    internal static async Task Launch(Func<string[], LinuxHost?, Task> run, string role, Options? options) {
        using var listener = LinuxActivation.ListenOrRaise();
        if (listener == null) {
            if (options?.Bundle != null || options?.Name != null) {
                Console.Error.WriteLine("F5 уже открыт. Новые параметры регистрации не применены.");
                Environment.ExitCode = 1;
            }
            return;
        }
        using var stop = new CancellationTokenSource();
        LinuxDesktop? app = null;
        try {
            var result = AppBuilder.Configure(() => app = new LinuxDesktop(run, role, options, listener, stop.Token)).UseX11().UseSkia()
                .StartWithClassicDesktopLifetime([], ShutdownMode.OnLastWindowClose);
            if (Environment.ExitCode == 0) Environment.ExitCode = result;
        } finally {
            stop.Cancel();
            try { if (app != null) await Task.WhenAll(app.server, app.install).ConfigureAwait(false); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
    }

    public override void Initialize() {
        RequestedThemeVariant = ThemeVariant.Dark;
        Styles.Add(new FluentAvaloniaTheme { CustomAccentColor = Color.Parse(Accent) });
    }

    public override void OnFrameworkInitializationCompleted() {
        desktop = (IClassicDesktopStyleApplicationLifetime)ApplicationLifetime!;
        using var stream = new MemoryStream(LinuxMenu.IconBytes);
        logo = new WindowIcon(stream);
        desktop.Exit += (_, _) => { exiting = true; tray?.Dispose(); };
        if (role == "agent") {
            desktop.MainWindow = window = CreateStation(options ?? new(), false);
            window.Opened += Startup;
            base.OnFrameworkInitializationCompleted();
            return;
        }
        desktop.MainWindow = window = new Window {
            Title = "F5 DeviceOps · Linux", Width = 690, Height = 535, MinWidth = 460, MinHeight = 350,
            FontFamily = UiFont, Background = Brush.Parse("#11131B"), WindowStartupLocation = WindowStartupLocation.CenterScreen
        };
        window.Icon = logo;
        window.Opened += Startup;
        if (role != "choose") {
            Screen("Запускаем F5", new ProgressBar { IsIndeterminate = true, Height = 4 });
            base.OnFrameworkInitializationCompleted();
            return;
        }
        // Glyphs use vector outlines so the launcher also works without Windows symbol fonts.
        const string both = "M0 1H14V6H12V3H2V18H6V20H0Z M4 5H8V7H4Z M8 8H24V20H8Z M10 10V18H22V10Z M15 20H17V22H20V24H12V22H15Z";
        const string rack = "M1 2H23V11H1Z M3 4V9H21V4Z M5 5.5H8V7.5H5Z M1 13H23V22H1Z M3 15V20H21V15Z M5 16.5H8V18.5H5Z";
        const string monitor = "M0 1H24V18H0Z M2 3V16H22V3Z M11 18H13V21H18V23H6V21H11Z";
        Screen("Что запустить на этом ПК?", new StackPanel { Spacing = 12, Children = {
            Mode(both, "Сервер и агент", "Управлять клубом и видеть этот ПК в рабочих станциях", () => Start(true), true),
            Mode(rack, "Сервер", "Открыть веб-панель для управления другими ПК", () => Start(false)),
            Mode(monitor, "Агент", "Подключить этот ПК к уже работающему серверу", () => BeginAgent(new()))
        } });
        base.OnFrameworkInitializationCompleted();
    }

    void Startup(object? sender, EventArgs e) {
        window.Opened -= Startup;
        _ = LinuxActivation.Accept(listener, Restore, stop);
        if (role == "agent") {
            Begin("agent");
            UpdateHint();
        }
        if (role is "server" or "both") Start(role == "both");
    }

    void BeginAgent(Options startup) {
        if (started) return;
        Begin("agent");
        ShowAgent(startup, false);
    }

    void Begin(string mode) {
        started = true;
        try {
            tray = new LinuxTray(logo, Restore, () => {
                if (!TryPanel(setup)) Restore();
            }, Exit);
            _ = tray.Watch(UpdateHint, stop);
        } catch { tray = null; } // A bare X server need not have an indicator host.
        install = Task.Run(() => {
            try {
                LinuxMenu.Install(mode);
                Dispatcher.UIThread.Post(() => { installed = true; UpdateHint(); });
            }
            catch (Exception ex) {
                var message = LinuxRun.MenuFailure(ex);
                Console.Error.WriteLine(message);
                Dispatcher.UIThread.Post(() => { menuProblem = message; UpdateHint(); });
            }
        });
    }

    void Attach(Window target) {
        target.Icon = logo;
        target.Closing += (_, e) => {
            if (target != window || exiting || e.CloseReason != WindowCloseReason.WindowClosing) return;
            e.Cancel = true;
            if (tray?.Available == true) target.Hide();
            else target.WindowState = WindowState.Minimized;
        };
        target.PropertyChanged += (_, e) => {
            if (target == window && e.Property == Window.WindowStateProperty &&
                target.WindowState == WindowState.Minimized && tray?.Available == true) target.Hide();
        };
    }

    void Exit() {
        if (exiting) return;
        exiting = true;
        desktop.Shutdown();
    }

    void Restore() {
        if (exiting || stop.IsCancellationRequested) return;
        autoHide = false;
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        if (!window.IsVisible) window.Show();
        window.Activate();
    }

    void OnReady() {
        if (ready) return;
        ready = true;
        UpdateHint();
    }

    void UpdateHint() {
        if (exiting || stop.IsCancellationRequested) return;
        if (hint != null) {
            hint.Text = menuProblem ?? (tray?.Available == true
                ? "Крестик скроет F5 в трей. Откройте снова через значок или меню приложений."
                : "Крестик свернёт F5. Для полной остановки нажмите «Выход».");
            hint.Foreground = Brush.Parse(menuProblem == null ? Muted : "#FFD093");
        }
        if (autoHide && ready && tray?.Available == true && installed && menuProblem == null) {
            autoHide = false;
            if (window.WindowState != WindowState.FullScreen) window.Hide();
        }
    }

    Control Footer() {
        hint = Text("", 13, Muted);
        var exit = StationButtons.Action("Выход");
        exit.Click += (_, _) => Exit();
        ToolTip.SetTip(exit, host == null ? "Остановить агент" : "Остановить F5 на этом ПК");
        return Pair(hint, exit);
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
        var button = StationButtons.Mode(Pair(Pair(icon, labels, "Auto,*"), arrow), primary);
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
        if (started) return;
        Begin(withAgent ? "both" : "server");
        Attach(window);
        Screen("Запускаем сервер", new ProgressBar { IsIndeterminate = true, Height = 4 });
        host = new LinuxHost(withAgent, stop, (status, code, options) =>
            Dispatcher.UIThread.Post(() => Render(status, code, options)));
        server = Task.Run(async () => {
            await run([], host);
            // Kestrel handles SIGTERM itself. Close its UI and the local agent as well.
            // A failed startup leaves the diagnostic on screen until the operator closes it.
            if (!stop.IsCancellationRequested && Environment.ExitCode == 0)
                Dispatcher.UIThread.Post(Exit);
        });
    }

    static bool TryPanel(bool setup) {
        try {
            Process.Start(new ProcessStartInfo(setup ? Panel + "setup" : Panel) { UseShellExecute = true })?.Dispose();
            return true;
        } catch { return false; }
    }

    static Button OpenPanel(bool setup = false) {
        var url = setup ? Panel + "setup" : Panel;
        var button = StationButtons.Action(setup ? "Открыть настройку" : "Открыть веб-панель", true);
        ToolTip.SetTip(button, url);
        button.Click += (_, _) => {
            if (!TryPanel(setup)) button.Content = url;
        };
        return button;
    }

    Control SetupCode(string code) {
        var token = new SelectableTextBlock {
            Text = code, FontFamily = new("Ubuntu Mono, DejaVu Sans Mono, Liberation Mono"),
            FontSize = 21, FontWeight = FontWeight.SemiBold, Foreground = Brush.Parse(Ink),
            SelectionBrush = Brush.Parse(Accent), SelectionForegroundBrush = Brush.Parse("#151223")
        };
        AutomationProperties.SetName(token, "Одноразовый код");
        var copy = StationButtons.Action("Скопировать код");
        copy.MinWidth = 152;
        var hint = Text("Код может остаться в истории буфера обмена. Никому его не сообщайте.", 13, Muted);
        copy.Click += async (_, _) => {
            if (host?.CanCopy(code) != true) {
                copy.IsEnabled = false;
                copy.Content = "Код недействителен";
                token.Text = "";
                hint.Text = "Код уже использован или истёк. Для повторного входа запросите новый код.";
                hint.Foreground = Brush.Parse("#FFD093");
                return;
            }
            var clipboard = TopLevel.GetTopLevel(copy)?.Clipboard;
            copy.IsEnabled = false;
            try {
                if (clipboard == null) throw new InvalidOperationException();
                // Only on a local click. Ask compatible clipboard managers (e.g. Klipper)
                // to skip history. Never flush, read back or overwrite a later selection.
                var item = DataTransferItem.CreateText(code);
                item.Set(DataFormat.CreateBytesPlatformFormat("x-kde-passwordManagerHint"), "secret"u8.ToArray());
                var data = new DataTransfer();
                data.Add(item);
                await clipboard.SetDataAsync(data);
                if (!ReferenceEquals(await clipboard.TryGetInProcessDataAsync(), data)) throw new InvalidOperationException();
                copy.Content = "Скопировано";
                hint.Text = "Вставьте код на странице настройки с помощью Ctrl+V.";
                hint.Foreground = Brush.Parse("#65DEBA");
            } catch {
                copy.Content = "Скопировать код";
                hint.Text = "Не удалось скопировать. Выделите код и нажмите Ctrl+C или введите его вручную.";
                hint.Foreground = Brush.Parse("#FFD093");
                token.Focus();
                token.SelectAll();
            } finally { copy.IsEnabled = true; }
        };
        return new Border { Background = Brush.Parse(Surface), CornerRadius = new(14), Padding = new(20, 16),
            Child = new StackPanel { Spacing = 12, Children = {
                Pair(Text("Одноразовый код  ·  10\u00A0минут", 14, Accent, true), copy),
                new Viewbox { Child = token, StretchDirection = StretchDirection.DownOnly,
                    HorizontalAlignment = HorizontalAlignment.Left },
                hint
            } }
        };
    }

    void Render(string status, string? code, Options? options) {
        if (stop.IsCancellationRequested || exiting) return;
        var error = status.StartsWith("Ошибка", StringComparison.Ordinal);
        setup = code != null;
        tray?.SetServer(!error);
        if (error) Restore();
        if (options != null && window is not StationWindow) {
            ShowAgent(options, true);
            return;
        }
        var body = new StackPanel { Spacing = 18, Children = { Text(status, 16, error ? "#FFADAF" : Muted) } };
        if (code != null) {
            body.Children.Add(SetupCode(code));
            var renew = StationButtons.Action("Новый код");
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
        body.Children.Add(Footer());
        Screen(error ? "Сервер недоступен" : code != null ? "Первый запуск" : "Веб-панель F5", body);
        if (!error && code == null) OnReady();
        else UpdateHint();
    }

    StationWindow CreateStation(Options startup, bool withServer) {
        var station = new StationWindow(startup);
        if (withServer) {
            station.Title = "F5 · Сервер и агент Linux";
            var header = new Border { Background = Brush.Parse(Surface), Padding = new(26, 10),
                Child = Pair(Text("Сервер · в сети", 15, "#65DEBA", true), OpenPanel()) };
            var content = (Control)station.Content!;
            station.Content = null;
            Grid.SetRow(content, 1);
            station.Content = new Grid { RowDefinitions = new("Auto,*"), Children = { header, content } };
        }
        var main = (Control)station.Content!;
        station.Content = null;
        var footer = new Border { Padding = new(26, 10), Background = Brush.Parse(Surface), Child = Footer() };
        Grid.SetRow(footer, 1);
        station.Content = new Grid { RowDefinitions = new("*,Auto"), Children = { main, footer } };
        Attach(station);
        station.Connected += OnReady;
        return station;
    }

    void ShowAgent(Options startup, bool withServer) {
        var previous = window;
        var station = CreateStation(startup, withServer);
        desktop.MainWindow = window = station;
        station.Show();
        if (!previous.IsVisible && tray?.Available == true) station.Hide();
        previous.Close();
        UpdateHint();
    }
}
#endif
