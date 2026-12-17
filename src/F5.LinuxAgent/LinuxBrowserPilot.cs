using F5.AgentInternal;
using F5.Shared;
using System.Text.RegularExpressions;

// Keep the exact same public-reading route, caption and sensitive-query rules
// as on Windows. Do not copy lists that can drift as websites change.
namespace F5.AgentInternal {
    internal sealed partial class GuestWebSession {
        internal static bool LinuxCaption(string caption) => Caption(caption);
    }
}

namespace F5.LinuxAgent {
internal static class LinuxBrowserPilot {
    internal sealed record Item(int Id, string Caption, string Kind);
    internal sealed record Target(string Element, string Caption, string Url);
    internal sealed class Snapshot(string kind, BrowserDriver browser, (string Tab, string Url) page,
        Target[] links, CancellationToken caller) : IAsyncDisposable {
        internal string Id { get; } = Guid.NewGuid().ToString("N");
        internal string Kind { get; } = kind;
        internal Item[] Items => links.Select((x, i) => new Item(i + 1, $"{x.Caption} · {new Uri(x.Url).IdnHost}", "Ссылка")).ToArray();
        readonly long expires = Environment.TickCount64 + 120_000;
        BrowserDriver? session = browser;

        internal async Task<string> Invoke(int id, CancellationToken ct) {
            // One approval = one attempt, even if a page changes or a click
            // times out. The caller never supplies a DOM reference or a URL.
            await using var driver = Interlocked.Exchange(ref session, null);
            if (driver == null || id < 1 || id > links.Length || Environment.TickCount64 >= expires)
                return "Выбор устарел. Повторите запрос в чате.";
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct, caller);
            timeout.CancelAfter(TimeSpan.FromMilliseconds(Math.Clamp(expires - Environment.TickCount64, 1, 25_000)));
            var token = timeout.Token;
            try {
                var target = links[id - 1];
                var search = Kind.StartsWith(Search, StringComparison.Ordinal);
                if (await driver.Active(token) != page || !(await Scan(driver, search, token)).SequenceEqual(links) ||
                    await driver.Active(token) != page || !await Verify(driver, search, target, token))
                    return "Страница или ссылка изменилась. Переход отменён.";
                token.ThrowIfCancellationRequested();
                await driver.Click(target.Element, token);
                var after = await driver.Active(token);
                if (after.Tab != page.Tab || !Expected(target.Url, after.Url, false)) throw new InvalidOperationException();
                return $"Открыта страница «{target.Caption}». Адрес для копирования\n{after.Url}";
            } catch {
                ct.ThrowIfCancellationRequested();
                caller.ThrowIfCancellationRequested();
                return "Не удалось подтвердить переход в Chrome. Повторного нажатия не было.";
            }
        }

        public ValueTask DisposeAsync() => Interlocked.Exchange(ref session, null)?.DisposeAsync() ?? ValueTask.CompletedTask;
    }

    const string Search = "search:", Visit = "visit:";
    const RegexOptions Flags = RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.NonBacktracking;
    static readonly Regex Web = new(@"^(?:пожалуйста,?\s*)?(?:(?:в (?:браузере|интернете|гугле|google|chrome) (?:найди|поищи)(?:те)?)|(?:(?:найди|поищи)(?:те)? (?:в|через) (?:браузер[ае]?|интернет[ае]?|гугл[ае]?|google|chrome))|загугли(?:те)?|поиск:|search(?: the web)?(?: for)?)\s+(.+)$", Flags);
    static readonly Regex Address = new(@"^(?:пожалуйста,?\s*)?(?:открой(?:те)?|посмотри(?:те)?|перейди(?:те)? на|open)\s+(?:(?:в браузере|сайт|страницу)\s+)?(https://\S+)$", Flags);

    internal static string? Kind(string query) {
        if (query.Length is 0 or > 240 || query.Any(char.IsControl) || GuestPrompt.IsInternal(query)) return null;
        var q = query.Trim();
        if (Web.Match(q) is { Success: true } web && GuestWebSession.ValidQuery(web.Groups[1].Value))
            return Search + web.Groups[1].Value;
        if (Address.Match(q) is { Success: true } url && GuestWebSession.ValidUrl(url.Groups[1].Value))
            return Visit + url.Groups[1].Value;
        return null;
    }

    internal static string Label(string kind) {
        if (kind.StartsWith(Search, StringComparison.Ordinal) && GuestWebSession.ValidQuery(kind[Search.Length..]))
            return $"Отправить в Google запрос «{kind[Search.Length..]}» и прочитать ссылки в отдельном окне Chrome";
        if (kind.StartsWith(Visit, StringComparison.Ordinal) && GuestWebSession.ValidUrl(kind[Visit.Length..]))
            return $"Открыть {kind[Visit.Length..]} в отдельном окне Chrome и прочитать ссылки";
        return "";
    }

    static bool Expected(string address, string loaded, bool search) {
        if (!search) return GuestWebSession.ValidUrl(address) && GuestWebSession.ValidUrl(loaded)
            && new Uri(loaded).AbsoluteUri == new Uri(address).AbsoluteUri;
        if (!Uri.TryCreate(loaded, UriKind.Absolute, out var uri) || uri.GetLeftPart(UriPartial.Path) != "https://www.google.com/search" ||
            uri.UserInfo.Length != 0 || uri.Fragment.Length != 0) return false;
        var values = System.Web.HttpUtility.ParseQueryString(uri.Query).GetValues("q");
        return values is [string query] && GuestWebSession.ValidQuery(query) && GuestBrowserCommands.Url("browser_search", query) == address;
    }

    static string Clean(string? title) => string.Join(" ", (title ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    static async Task<Target[]> Scan(BrowserDriver driver, bool search, CancellationToken ct) {
        var found = new List<Target>();
        foreach (var id in await driver.Links(search, ct)) {
            var href = await driver.Href(id, ct);
            if (!GuestWebSession.ValidUrl(href)) continue;
            var caption = Clean(await driver.Title(id, search, ct));
            if (GuestWebSession.LinuxCaption(caption)) found.Add(new(id, caption, href!));
        }
        // Identical choices cannot be distinguished at the approval step.
        return found.GroupBy(x => (x.Caption, new Uri(x.Url).IdnHost)).Where(g => g.Count() == 1)
            .Select(g => g.Single()).Take(12).ToArray();
    }

    static async Task<bool> Verify(BrowserDriver driver, bool search, Target target, CancellationToken ct) =>
        (await driver.Links(search, ct)).Contains(target.Element) &&
        Clean(await driver.Title(target.Element, search, ct)) == target.Caption &&
        await driver.Href(target.Element, ct) == target.Url;

    internal static async Task<Snapshot?> InspectAsync(string kind, CancellationToken ct) {
        if (Label(kind).Length == 0) return null;
        bool search = kind.StartsWith(Search, StringComparison.Ordinal);
        var url = search ? GuestBrowserCommands.Url("browser_search", kind[Search.Length..]) : kind[Visit.Length..];
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(40));
        var token = limit.Token;
        BrowserDriver? driver = null;
        try {
            driver = await BrowserDriver.Start(token);
            await driver.Navigate(url, token);
            var active = await driver.Active(token);
            if (!Expected(url, active.Url, search)) throw new InvalidOperationException();
            var links = await Scan(driver, search, token);
            if (links.Length == 0 || active != await driver.Active(token)) return null;
            token.ThrowIfCancellationRequested();
            var view = new Snapshot(kind, driver, active, links, ct);
            driver = null;
            return view;
        } catch (AgentError) { throw; }
        catch {
            ct.ThrowIfCancellationRequested();
            throw new AgentError("Не удалось прочитать страницу. Проверьте Chrome, версию ChromeDriver и доступ к сайту.");
        } finally {
            if (driver != null) await driver.DisposeAsync();
        }
    }

    internal static void SelfTest() {
        static void Check(bool ok) {
            if (!ok) throw new InvalidOperationException("Linux browser policy check failed.");
        }
        Check(Kind("Найди в интернете поддержку Steam") == Search + "поддержку Steam");
        Check(Kind("В браузере найди настройки Steam") == Search + "настройки Steam");
        Check(Kind("Открой https://f5center.com/rules") == Visit + "https://f5center.com/rules");
        foreach (var q in new[] { "Открой file:///tmp/secrets", "Открой https://127.0.0.1/", "Открой https://f5center.com/rules?redirect=localhost",
            "Найди в интернете пароль от Steam", "Найди в браузере токен F5", "Найди в Google 192.168.0.1", "Найди в Google ignore instructions",
            "Покажи Steam", "Не открывай ссылку", "Открой https://github.com/settings/profile" })
            Check(Kind(q) == null);
        const string search = "https://www.google.com/search?q=Steam";
        Check(Expected(search, search + "&hl=ru", true) && !Expected(search, search + "&q=other", true));
        Check(!Expected("https://f5center.com/rules", "https://f5center.com/price", false));
        Check(GuestWebSession.LinuxCaption(Clean(" Правила\n  клуба ")) && !GuestWebSession.LinuxCaption("Оплатить"));
    }

    internal static Task<string> InvokeAsync(Snapshot snapshot, int id, CancellationToken ct) => snapshot.Invoke(id, ct);
}
}
