using F5.AgentInternal;
using F5.Shared;
using System.Text.RegularExpressions;

namespace F5.LinuxAgent;

internal sealed record AiChoice(int Id, string Caption);
internal delegate Task<int?> AiApproval(string message, string action, AiChoice[] choices, CancellationToken ct);

internal static class AiAssistant {
    internal const string Cancelled = "Действие отменено.";
    internal const string NoActions = "В этом окне не нашлось доступных действий.";
    static readonly Regex Sensitive = Pattern(@"\b(?:парол\w*|логин\w*|секрет\w*|токен\w*|ключ\w* доступа|код подтверждения|token|password|secret|pin|пин)\b|\S+@\S+|(?:[0-9][ -]?){10,}");
    static readonly Regex Move = Pattern(@"\b(?:открой(?:те)?|перейди(?:те)?|посмотри(?:те)?|выбери(?:те)?|нажми(?:те)?|кликни(?:те)?|покажи(?:те)?|проверь(?:те)?|изучи(?:те)?|найди(?:те)?|переключи(?:те)?|зайди(?:те)?)\b");
    static readonly Regex Deny = Pattern(@"^(?:как|почему|можно ли|зачем|что будет)\b|\b(?:не|нельзя|удали\w*|установи\w*|скачай\w*|купи\w*|оплат\w*|запусти\w*|войти|зарегистр\w*|cmd|bash|sudo|терминал\w*)\b");
    static Regex Pattern(string text) => new(text, RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(60));

    internal static async Task<string> Ask(AiClient club, AiLease lease, string token, string q,
        AiApproval approve, Action<string> status, CancellationToken cancel) {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel, lease.Token);
        limit.CancelAfter(TimeSpan.FromSeconds(120));
        var ct = limit.Token;
        club.Check(lease, ct);
        if (q.Length is < 1 or > 500 || q.Any(c => char.IsControl(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format))
            return "Задайте вопрос одной строкой до 500 символов.";
        if (GuestPrompt.IsInternal(q)) return GuestPrompt.PrivateReply;
        if (Sensitive.IsMatch(q)) return "Не указывайте пароли, коды и личные данные. Обратитесь к администратору.";
        if (GuestPrompt.IsGreeting(q)) return "Здравствуйте! Задайте вопрос о клубе или игре. Напишите «Возможности AI», чтобы узнать, чем я могу помочь.";
        var neat = q.TrimEnd('!', '.', '?').ToLowerInvariant();
        if (neat == "возможности ai") return "Правила клуба · советы по играм · помощь администратора" +
            (lease.Policy.Navigation ? "\nПопробуйте «Открой библиотеку Steam», «Покажи вкладки в окне звука» или «Найди в интернете поддержку Steam»." : "");
        if (neat is "позови администратора" or "статус обращения") {
            var create = neat == "позови администратора";
            if (create && await approve("Передать номер ПК администратору? Переписка останется на станции.", "Вызвать", [], ct) == null)
                return Cancelled;
            club.Check(lease, ct);
            return await club.Ticket(token, create, ct);
        }
        var browser = LinuxBrowserPilot.Kind(q);
        var app = browser == null && q.Length <= 160 && Move.IsMatch(q) && !q.Contains("://") ? LinuxAppPilot.Kind(q) : null;
        if (app != null || browser != null) {
            if (Deny.IsMatch(q)) return "Уточните действие без оплаты, ввода данных и установки программ.";
            if (!lease.Policy.Navigation) return "Администратор не разрешил управление окнами на этом ПК.";
            return await Navigate(club, lease, token, app, browser, approve, status, ct);
        }
        // Never forward rejected navigation requests or private URLs to inference.
        if (q.Contains("://") || Move.IsMatch(q) && Deny.IsMatch(q)) return "Не удалось определить разрешённое действие.";
        if (GuestGameLibrary.IsRecommendation(q) || GuestGameLibrary.WantsInventory(q)) {
            var games = await Task.Run(() => GuestGameAvailability.Read(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)), ct);
            return GuestGameLibrary.WantsInventory(q) ? GuestGameLibrary.ListInstalled(games) : GuestGameLibrary.Recommend(q, games).Text;
        }
        if (GuestGameLibrary.Answer(q) is {} game) return game.Text;
        if (lease.Policy.Pool && await approve("Передать этот вопрос и справку свободному ПК клуба?", "Передать", [], ct) == null)
            return Cancelled;
        status(lease.Policy.Pool ? "Жду ответ от ПК клуба…" : "Проверяю справку клуба…");
        return await AiModel.Answer(club, lease, token, q, ct);
    }

    static async Task<string> Navigate(AiClient club, AiLease lease, string token, string? app, string? browser,
        AiApproval approve, Action<string> status, CancellationToken ct) {
        var label = app == null ? LinuxBrowserPilot.Label(browser!) : LinuxAppPilot.Label(app);
        if (string.IsNullOrWhiteSpace(label)) return NoActions;
        var description = app == null ? label :
            "Прочитать доступные кнопки и вкладки в " + label + "? После согласия переключитесь в это окно за 10 секунд.";
        if (await approve(description, "Разрешить", [], ct) == null) return Cancelled;
        await club.Renew(lease, token, ct);
        if (app != null) {
            status("Переключитесь в " + label + ". На выбор окна есть 10 секунд.");
            var view = await LinuxAppPilot.InspectAsync(app, ct);
            if (view == null) return NoActions;
            var options = view.Items.Where(i => !i.Selected).Select(i => new AiChoice(i.Id, i.Caption)).ToArray();
            return await Select(lease, options, "Выберите раздел " + label + ". После согласия вернитесь в окно за 6 секунд.",
                approve, async (id, cancellation) => {
                    await club.Renew(lease, token, cancellation);
                    status("Вернитесь в " + label + " за 6 секунд.");
                    return await LinuxAppPilot.InvokeAsync(view, id, cancellation);
                }, ct);
        }
        status("Открываю страницу в отдельном браузере…");
        await using var page = await LinuxBrowserPilot.InspectAsync(browser!, ct);
        if (page == null) return NoActions;
        return await Select(lease, page.Items.Select(i => new AiChoice(i.Id, i.Caption)).ToArray(),
            "Выберите публичную ссылку для перехода.", approve, async (id, cancellation) => {
                await club.Renew(lease, token, cancellation);
                status("Проверяю выбранную ссылку…");
                return await LinuxBrowserPilot.InvokeAsync(page, id, cancellation);
            }, ct);
    }

    internal static async Task<string> Select(AiLease lease, AiChoice[] options, string message, AiApproval approve,
        Func<int,CancellationToken,Task<string>> invoke, CancellationToken ct) {
        if (!lease.Policy.Navigation || options.Length is 0 or > 100 ||
            options.Any(i => string.IsNullOrWhiteSpace(i.Caption) || i.Caption.Length > 256 || i.Caption.Any(char.IsControl)) ||
            options.Select(i => i.Id).Distinct().Count() != options.Length) return NoActions;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(lease.Token, ct);
        limit.Token.ThrowIfCancellationRequested();
        var id = await approve(message, "Открыть", [.. options], limit.Token);
        limit.Token.ThrowIfCancellationRequested();
        if (id == null || !options.Any(i => i.Id == id)) return Cancelled;
        // The only opaque input to either worker is the selected ID from this exact snapshot.
        return await invoke(id.Value, limit.Token);
    }
}
