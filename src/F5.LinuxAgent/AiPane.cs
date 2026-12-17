using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using F5.Shared;
using System.Net;

namespace F5.LinuxAgent;

// The station owns a single chat surface. All guest UI state stays on the UI thread.
internal sealed class AiPane : Border {
    readonly TextBox nick = Field("Ник гостя", 24);
    readonly TextBox secret = Field("Пароль", 128);
    readonly TextBox question = Field("Спросите о клубе или игре", 500);
    readonly TextBlock note = Line("", "#ABB0C4");
    readonly Button signIn = StationButtons.Action("Войти", true);
    readonly Button register = StationButtons.Action("Создать профиль");
    readonly Button leave = StationButtons.Action("Выйти");
    readonly Button send = StationButtons.Action("Отправить", true);
    readonly Button cancel = StationButtons.Action("Отмена");
    readonly Button confirm = StationButtons.Action("Разрешить", true);
    readonly ComboBox selection = new() {
        PlaceholderText = "Выберите действие", MaxDropDownHeight = 210, HorizontalAlignment = HorizontalAlignment.Stretch
    };
    readonly SelectableTextBlock transcript = new() { TextWrapping = TextWrapping.Wrap, FontSize = 14 };
    readonly StackPanel account = new() { Spacing = 10 };
    readonly StackPanel chat = new() { Spacing = 10 };
    readonly StackPanel choice = new() { Spacing = 8 };
    readonly ScrollViewer log;
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
    AiClient? club;
    AiLease? lease;
    GuestAccountGrant? guest;
    CancellationTokenSource? session, pending;
    long nextRenew, idle;
    bool renewing;
    int epoch;

    static TextBlock Line(string value, string brush) => new() {
        Text = value, FontSize = 13, Foreground = Brush.Parse(brush), TextWrapping = TextWrapping.Wrap,
        VerticalAlignment = VerticalAlignment.Center
    };
    static TextBox Field(string caption, int max) {
        var box = new TextBox { Watermark = caption, MaxLength = max, IsUndoEnabled = false, CornerRadius = new(8) };
        AutomationProperties.SetName(box, caption);
        return box;
    }
    static Grid Row(Control a, Control b, string columns = "*,Auto") {
        Grid.SetColumn(b, 1);
        return new Grid { ColumnDefinitions = new(columns), ColumnSpacing = 8, Children = { a, b } };
    }

    internal AiPane() {
        IsVisible = chat.IsVisible = leave.IsVisible = cancel.IsVisible = choice.IsVisible = false;
        Background = Brush.Parse("#1D202C");
        CornerRadius = new(14);
        Padding = new(18, 14);
        secret.PasswordChar = '●';
        log = new ScrollViewer {
            Content = transcript, MaxHeight = 230, MinHeight = 60,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled
        };
        AutomationProperties.SetName(selection, "Доступные действия");
        account.Children.Add(Row(nick, secret, "*,*"));
        account.Children.Add(Row(register, signIn, "Auto,*"));
        signIn.HorizontalAlignment = HorizontalAlignment.Stretch;
        var quick = new WrapPanel();
        foreach (var (caption, text) in new[] {
            ("Что умеет AI", "Возможности AI"), ("Игры на ПК", "Какие игры установлены?"),
            ("Помощь", "Позови администратора")
        }) {
            var shortcut = StationButtons.Action(caption);
            shortcut.Margin = new(0, 0, 6, 4);
            shortcut.Click += async (_, _) => await Ask(text);
            quick.Children.Add(shortcut);
        }
        chat.Children.Add(quick);
        chat.Children.Add(log);
        chat.Children.Add(Row(question, send));
        choice.Children.Add(selection);
        choice.Children.Add(confirm);
        var title = Line("Помощник F5", "#C3B5FF");
        title.FontWeight = FontWeight.SemiBold;
        title.FontSize = 17;
        Child = new StackPanel { Spacing = 10, Children = {
            Row(title, leave), account, chat, Row(note, cancel), choice
        } };
        signIn.Click += async (_, _) => await SignIn(false);
        register.Click += async (_, _) => await SignIn(true);
        leave.Click += (_, _) => Leave();
        send.Click += async (_, _) => await Ask(question.Text);
        cancel.Click += (_, _) => pending?.Cancel();
        secret.KeyDown += async (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; await SignIn(false); } };
        question.KeyDown += async (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; await Ask(question.Text); } };
        selection.SelectionChanged += (_, _) => confirm.IsEnabled = !selection.IsVisible || selection.SelectedIndex >= 0;
        timer.Tick += async (_, _) => await Tick();
    }

    internal void Sync(AiClient? connection) {
        var current = connection?.Current;
        if (ReferenceEquals(lease, current) && ReferenceEquals(connection, club)) return;
        Leave();
        club = connection;
        lease = current;
        IsVisible = current != null;
        if (IsVisible) timer.Start(); else timer.Stop();
    }

    internal void Stop() { timer.Stop(); Sync(null); }

    internal void Leave() {
        epoch++;
        var token = guest?.Token;
        guest = null;
        session?.Cancel(); session?.Dispose(); session = null;
        pending?.Cancel(); pending = null;
        renewing = false;
        if (token != null && club != null) _ = club.Logout(token);
        nick.Text = secret.Text = question.Text = transcript.Text = "";
        selection.ItemsSource = null;
        note.Text = "Войдите в профиль гостя F5. Для нового профиля нужен ник от 2 и пароль от 4 символов.";
        Busy(false);
    }

    async Task Tick() {
        if (club == null || !ReferenceEquals(lease, club.Current)) { Sync(club); return; }
        if (guest == null) return;
        if (guest.Expires <= DateTimeOffset.UtcNow || Environment.TickCount64 - idle >= 300_000) {
            Leave(); note.Text = "Сеанс завершён. Войдите снова."; return;
        }
        if (renewing || Environment.TickCount64 < nextRenew) return;
        int previous = epoch;
        renewing = true;
        try {
            var expires = await club.Renew(lease!, guest.Token, session!.Token);
            if (previous != epoch || guest == null) return;
            guest = guest with { Expires = expires };
            nextRenew = Environment.TickCount64 + 25_000;
        } catch {
            if (previous == epoch) { Leave(); note.Text = "Не удалось подтвердить сеанс. Войдите снова."; }
        } finally { if (previous == epoch) renewing = false; }
    }

    void Busy(bool busy) {
        account.IsVisible = guest == null;
        account.IsEnabled = !busy;
        chat.IsVisible = leave.IsVisible = guest != null;
        chat.IsEnabled = !busy;
        cancel.IsVisible = busy;
        choice.IsVisible = false;
    }

    async Task SignIn(bool create) {
        if (pending != null || guest != null || club == null || lease == null || !IsEffectivelyVisible) return;
        var values = new GuestAccountCredentials(nick.Text?.Trim() ?? "", secret.Text ?? "");
        if (values.Nick.Length < 2 || values.Password.Length < 4) {
            note.Text = "Ник от 2 до 24 символов. Пароль от 4 до 128 символов."; return;
        }
        secret.Text = "";
        int previous = epoch;
        using var request = pending = CancellationTokenSource.CreateLinkedTokenSource(lease.Token);
        Busy(true);
        note.Text = create ? "Создаю профиль…" : "Вход…";
        try {
            var value = await club.Login(lease, values, create, request.Token);
            if (previous != epoch) return;
            guest = value;
            session = CancellationTokenSource.CreateLinkedTokenSource(lease.Token);
            idle = Environment.TickCount64;
            nextRenew = idle + 25_000;
            nick.Text = "";
            transcript.Text = "Здравствуйте, " + value.Profile.Nick + "! Чем я могу помочь?";
            note.Text = lease.Policy.Pool ? "Вопрос для другого ПК клуба потребует подтверждения." : "Не указывайте пароли и личные данные.";
        } catch (Exception e) {
            if (previous == epoch) note.Text = e switch {
                HttpRequestException { StatusCode: HttpStatusCode.Conflict } => "Этот ник уже занят.",
                HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests } => "Слишком много попыток. Попробуйте через минуту.",
                HttpRequestException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.BadRequest } => "Проверьте ник и пароль.",
                OperationCanceledException => "Вход отменён.",
                _ => "Вход недоступен. Проверьте подключение к серверу."
            };
        } finally {
            if (previous == epoch) { pending = null; Busy(false); if (guest != null) question.Focus(); }
        }
    }

    void Append(string text) {
        var history = transcript.Text + "\n\n" + text;
        transcript.Text = history.Length > 8000 ? history[^8000..] : history;
        Dispatcher.UIThread.Post(log.ScrollToEnd, DispatcherPriority.Background);
    }

    async Task Ask(string? value) {
        if (pending != null || guest == null || lease == null || club == null || string.IsNullOrWhiteSpace(value)
            || !IsEffectivelyVisible || guest.Expires <= DateTimeOffset.UtcNow) return;
        int previous = epoch;
        var q = value.Trim();
        idle = Environment.TickCount64;
        question.Text = "";
        using var work = pending = CancellationTokenSource.CreateLinkedTokenSource(session!.Token);
        Busy(true);
        Append("Вы · " + q);
        void Status(string text) { if (previous == epoch) note.Text = text; }
        Status("Проверяю запрос…");
        try {
            var reply = await AiAssistant.Ask(club, lease, guest.Token, q, Approve, Status, work.Token);
            if (previous != epoch) return;
            if (work.IsCancellationRequested || guest == null || guest.Expires <= DateTimeOffset.UtcNow) throw new OperationCanceledException();
            Append("F5 · " + reply);
            Status("Переписка очищается при выходе.");
        } catch (AiSignedOut) {
            if (previous == epoch) { Leave(); note.Text = "Сеанс истёк. Войдите снова."; }
        } catch (AgentError e) { Status(e.Message); }
        catch (OperationCanceledException) { Status("Запрос прерван. Повтора не будет."); }
        catch (TimeoutException) { Status("Время подтверждения истекло."); }
        catch { Status("Ответ недоступен. Попробуйте ещё раз или позовите администратора."); }
        finally {
            if (previous == epoch) {
                pending = null;
                Busy(false);
                question.Focus();
            }
        }
    }

    async Task<int?> Approve(string message, string action, AiChoice[] options, CancellationToken ct) {
        ct.ThrowIfCancellationRequested();
        int previous = epoch;
        var consent = new TaskCompletionSource<int?>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Click(object? _, Avalonia.Interactivity.RoutedEventArgs e) {
            if (previous != epoch || ct.IsCancellationRequested || !IsEffectivelyVisible ||
                TopLevel.GetTopLevel(this) is not Window { IsActive: true } || guest == null ||
                guest.Expires <= DateTimeOffset.UtcNow || !ReferenceEquals(club?.Current, lease)) return;
            int index = selection.SelectedIndex;
            if (options.Length == 0) consent.TrySetResult(0);
            else if ((uint)index < options.Length) consent.TrySetResult(options[index].Id);
        }
        note.Text = message;
        selection.IsVisible = options.Length > 0;
        selection.ItemsSource = options.Select(x => x.Caption).ToArray();
        selection.SelectedIndex = -1;
        confirm.Content = action;
        confirm.IsEnabled = options.Length == 0;
        choice.IsVisible = true;
        confirm.Click += Click;
        try {
            Dispatcher.UIThread.Post(() => { if (previous == epoch && choice.IsVisible) confirm.BringIntoView(); });
            return await consent.Task.WaitAsync(TimeSpan.FromSeconds(45), ct);
        } finally {
            confirm.Click -= Click;
            if (previous == epoch) { choice.IsVisible = false; selection.ItemsSource = null; }
        }
    }
}
