using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using F5.Shared;
using FluentAvalonia.Styling;

namespace F5.LinuxAgent;

internal sealed class Desktop : Application {
    internal static Options Startup = new();
    public override void Initialize() {
        RequestedThemeVariant = ThemeVariant.Dark;
        Styles.Add(new FluentAvaloniaTheme { CustomAccentColor = Color.Parse("#BDA9FF") });
    }

    public override void OnFrameworkInitializationCompleted() {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime lifetime)
            lifetime.MainWindow = new StationWindow(Startup);
        base.OnFrameworkInitializationCompleted();
    }
}

internal sealed record Recovery(string Message, bool Pick, Options? Retry) {
    internal static Recovery For(Options options, Exception error, bool registered) {
        if (error is MissingInvitationError)
            return new("Выберите комплект станции из веб-панели F5. Распаковывать ZIP не нужно.", true, null);
        // Keep the selected archive on a network failure. Once the grant was saved,
        // reconnect with the saved registration and never send the invitation again.
        return new(Program.Explain(error), !registered && options.Local == null && options.Bundle != null,
            registered ? options with { Bundle = null, Name = null } : options);
    }
}

internal sealed class StationWindow : Window {
    static readonly FontFamily UiFont = new("Ubuntu, Noto Sans, DejaVu Sans, Liberation Sans");
    static readonly IBrush Ink = Brush.Parse("#F5F5FA");
    static readonly IBrush Muted = Brush.Parse("#ABB0C4");
    static readonly IBrush Accent = Brush.Parse("#C3B5FF");
    static readonly IBrush Ok = Brush.Parse("#65DEBA");
    static readonly IBrush Surface = Brush.Parse("#1D202C");
    readonly CancellationTokenSource stop = new();
    readonly TextBlock station = Text(BootstrapPairing.LocalStationName, 30, Ink);
    readonly TextBlock platform = Text("Linux x64", 14, Muted);
    readonly TextBlock status = Text("Запуск", 14, Muted);
    readonly TextBlock details = Text("", 13, Muted);
    readonly StackPanel rows = new() { Spacing = 2 };
    readonly Button pick = StationButtons.Action("Выбрать комплект", true);
    readonly Button retry = StationButtons.Action("Повторить", true);
    readonly Button exitFull = StationButtons.Action("Выйти из полноэкранного режима", false);
    readonly AiPane assistant = new();
    bool started;
    internal event Action? Connected;
    Options? retryOptions;
    object? activeAttempt;

    static TextBlock Text(string text, int size, IBrush brush) => new() {
        Text = text, FontFamily = UiFont, Foreground = brush, FontSize = size, VerticalAlignment = VerticalAlignment.Center,
        TextWrapping = TextWrapping.Wrap
    };
    static Grid Pair(Control left, Control right, string columns = "*,Auto") {
        Grid.SetColumn(right, 1);
        return new Grid { ColumnDefinitions = new(columns), ColumnSpacing = 16, Children = { left, right } };
    }

    internal StationWindow(Options options) {
        FontFamily = UiFont;
        retry.IsVisible = pick.IsVisible = exitFull.IsVisible = false;
        Title = "F5 · Агент Linux";
        Width = 740; Height = 580; MinWidth = 490; MinHeight = 370;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Brush.Parse("#11131B");
        var identity = new StackPanel { Spacing = 4, Children = { station, platform } };
        var brand = Text("F5", 18, Brush.Parse("#151223"));
        brand.FontWeight = FontWeight.Bold;
        var badge = new Border { Background = Accent, Padding = new(10, 7), CornerRadius = new(9), Child = brand };
        var banner = Pair(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, Children = {
            badge, Text("Агент Linux", 16, Ink)
        } }, Text("v" + ReleaseVersion.Current, 13, Muted));
        pick.Margin = retry.Margin = exitFull.Margin = new(0, 0, 8, 4);
        var controls = new WrapPanel { Children = { pick, retry, exitFull } };
        var summary = new Border {
            Background = Surface, CornerRadius = new(14), Padding = new(22, 16),
            Child = new StackPanel { Spacing = 10, Children = { identity, status, controls } }
        };
        // Scroll the entire view so setup and recovery controls remain reachable on short displays.
        var section = Pair(Text("Устройства", 19, Ink), details);
        Content = new ScrollViewer {
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = new StackPanel { Margin = new(26, 22), Spacing = 18,
                Children = { banner, summary, assistant, section, rows } }
        };
        exitFull.Click += (_, _) => Restore();
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Restore(); };
        PropertyChanged += (_, e) => {
            if ((e.Property == IsVisibleProperty && !IsVisible) ||
                (e.Property == WindowStateProperty && WindowState == WindowState.Minimized)) assistant.Leave();
        };
        Closed += (_, _) => { assistant.Stop(); stop.Cancel(); toast?.Close(); };
        retry.Click += async (_, _) => { if (retryOptions != null) await Start(retryOptions); };
        pick.Click += async (_, _) => {
            try {
                var files = await StorageProvider.OpenFilePickerAsync(new() {
                    Title = "Выберите комплект станции с сервера F5",
                    FileTypeFilter = [new FilePickerFileType("Приглашение F5") { Patterns = ["*.zip", "*.json"] }]
                });
                if (files.Count == 1 && files[0].TryGetLocalPath() is {} path)
                    await Start(options with { Bundle = path });
            } catch { SetStatus("Не удалось открыть файл. Используйте --enroll в терминале.", false); }
        };
        Opened += async (_, _) => {
            if (started) return;
            started = true;
            ShowDevices(await Task.Run(() => Inventory.Capture(options.Name ?? BootstrapPairing.LocalStationName, true)));
            await Start(options);
        };
    }

    void Restore() {
        if (WindowState == WindowState.FullScreen) WindowState = WindowState.Normal;
        exitFull.IsVisible = false;
    }

    void SetStatus(string text, bool online) {
        if (online) Connected?.Invoke();
        status.Foreground = online ? Ok : Accent;
        status.Text = online ? $"●  {text}  ·  {DateTime.Now:HH:mm:ss}" : text;
    }

    void ShowDevices(Snapshot snapshot) {
        station.Text = snapshot.Machine;
        platform.Text = snapshot.Os;
        details.Text = $"{snapshot.Devices.Length}  ·  {snapshot.InventoryAt?.ToLocalTime():HH:mm:ss}";
        rows.Children.Clear();
        if (snapshot.InventoryError != null) rows.Children.Add(Text(snapshot.InventoryError, 14, Muted));
        foreach (var device in snapshot.Devices) {
            var label = device.Class switch {
                "Processor" => "Процессор", "Memory" => "Память", "BaseBoard" => "Плата",
                "Display" => "Видеокарта", "Monitor" => "Монитор", "Keyboard" => "Клавиатура",
                "DiskDrive" => "Накопитель", "Net" => "Сетевой адаптер",
                "Mouse" => "Мышь", "AudioEndpoint" => "Звук", "HIDClass" => "Геймпад", _ => device.Class
            };
            rows.Children.Add(new Border {
                BorderBrush = Surface, BorderThickness = new(0, 0, 0, 1), Padding = new(2, 10),
                Child = Pair(Text(label, 14, Muted), Text(device.Name, 14, Ink), "140,*")
            });
        }
    }

    async Task Start(Options options) {
        if (activeAttempt != null || stop.IsCancellationRequested) return;
        var attempt = activeAttempt = new object();
        retry.IsVisible = pick.IsVisible = false;
        var events = new Events(
            (message, ok) => Dispatcher.UIThread.Post(() => {
                // A failed file read may finish before the queued “registering”
                // callback. Never overwrite the error or a later retry's status.
                if (activeAttempt == attempt) SetStatus(message, ok);
            }),
            snapshot => Dispatcher.UIThread.Post(() => ShowDevices(snapshot)),
            async () => await Dispatcher.UIThread.InvokeAsync(() => {
                if (stop.IsCancellationRequested) return false;
                if (!IsVisible) Show();
                WindowState = WindowState.FullScreen;
                exitFull.IsVisible = true;
                Activate();
                return IsVisible;
            }),
            async next => await Dispatcher.UIThread.InvokeAsync(() => DisplayToast(next)),
            Ai: client => Dispatcher.UIThread.Post(() => {
                if (activeAttempt == attempt && !stop.IsCancellationRequested) assistant.Sync(client);
            }));
        try {
            await Task.Run(() => Program.Connect(options, events, stop.Token), stop.Token);
        } catch (Exception e) when (!stop.IsCancellationRequested) {
            bool registered = false;
            try { registered = File.Exists(Path.Combine(StationState.DefaultRoot(), "station.json")); }
            catch (AgentError) { /* DefaultRoot itself may have caused the error. */ }
            var recovery = Recovery.For(options, e, registered);
            pick.IsVisible = recovery.Pick;
            retryOptions = recovery.Retry;
            retry.IsVisible = retryOptions != null;
            SetStatus(recovery.Message, false);
        } catch (Exception) when (stop.IsCancellationRequested) {
            // Closing the main window cancels any in-flight request.
        } finally { assistant.Sync(null); activeAttempt = null; }
    }

    Window? toast;
    bool DisplayToast(GuestNotice notice) {
        if (stop.IsCancellationRequested || notice.Kind != "toast" || notice.Expires <= DateTimeOffset.UtcNow) return false;
        try {
            var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
            var width = screen == null ? 355 : Math.Clamp(screen.WorkingArea.Width / screen.Scaling - 36, 200, 355);
            var height = screen == null ? 480 : Math.Clamp(screen.WorkingArea.Height / screen.Scaling - 36, 150, 480);
            var bar = new ProgressBar { Height = 3, Maximum = 1, Value = 1, Foreground = Accent };
            var remaining = Text("", 13, Muted);
            var message = new ScrollViewer {
                Content = Text(notice.Text, 15, Ink), MaxHeight = height - 108,
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled
            };
            var window = new Window {
                Width = width, MaxHeight = height, SizeToContent = SizeToContent.Height, CanResize = false,
                Topmost = true, ShowInTaskbar = false, ShowActivated = false,
                SystemDecorations = SystemDecorations.None, Background = Surface,
                Content = new StackPanel { Margin = new(18), Spacing = 12, Children = {
                    Pair(Text("F5  ·  Сообщение клуба", 14, Accent), remaining), message, bar
                } }
            };
            if (screen != null) window.Position = new(screen.WorkingArea.Right - (int)((width + 18) * screen.Scaling),
                screen.WorkingArea.Y + (int)(18 * screen.Scaling));
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            var clock = new F5.AgentInternal.GuestNoticeClock(notice, Environment.TickCount64, DateTimeOffset.UtcNow);
            remaining.Text = $"{clock.Seconds(Environment.TickCount64)} с";
            window.Closed += (_, _) => { timer.Stop(); if (toast == window) toast = null; };
            timer.Tick += (_, _) => {
                var now = Environment.TickCount64;
                remaining.Text = $"{clock.Seconds(now)} с";
                bar.Value = clock.Fraction(now);
                if (bar.Value <= 0) window.Close();
            };
            window.Show();
            if (!window.IsVisible) { window.Close(); return false; }
            toast?.Close();
            toast = window;
            timer.Start();
            return window.IsVisible;
        } catch { return false; }
    }
}
