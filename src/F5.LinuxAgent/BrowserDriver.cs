using System.Diagnostics;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace F5.LinuxAgent;

// The controller speaks W3C WebDriver directly to a local ChromeDriver. Never
// discover binaries via PATH, download them, or attach to a user's open window.
internal sealed class BrowserDriver : IAsyncDisposable {
    [StructLayout(LayoutKind.Explicit, Size = 256)]
    struct Stat {
        [FieldOffset(20)] public uint Uid;
        [FieldOffset(28)] public ushort Mode;
    }
    [DllImport("libc")] static extern int statx(int dir, string path, int flags, uint mask, out Stat stat);

    static bool Trusted(string path) {
        for (string? p = path; p != null; p = Path.GetDirectoryName(p))
            if (statx(-100, p, 0x100, 0x7ff, out var s) != 0 || s.Uid != 0 ||
                (s.Mode & 0xf000) != (p == path ? 0x8000 : 0x4000) ||
                (s.Mode & (int)(UnixFileMode.GroupWrite | UnixFileMode.OtherWrite)) != 0) return false;
        return true;
    }

    static (string Driver, string Chrome) Locate() {
        const string custom = "/opt/f5/browser-pilot/chromedriver";
        const string chrome = "/opt/google/chrome/chrome";
        const string driver = "/usr/bin/chromedriver";
        const string chromium = "/usr/lib/chromium/chromium";
        if (Trusted(custom) && Trusted(chrome)) return (custom, chrome);
        if (Trusted(driver) && Trusted(chromium)) return (driver, chromium);
        if (Trusted(driver) && Trusted(chrome)) return (driver, chrome);
        throw new AgentError("Попросите администратора установить Chrome или Chromium и совместимый ChromeDriver.");
    }

    readonly DirectoryInfo home = Directory.CreateTempSubdirectory("f5-web-");
    readonly HttpClient http = new(new SocketsHttpHandler {
        UseProxy = false, AllowAutoRedirect = false, UseCookies = false
    }) { MaxResponseContentBufferSize = 1024 * 1024, Timeout = TimeSpan.FromSeconds(15) };
    Process? owner;
    string? session;

    internal static async Task<BrowserDriver> Start(CancellationToken ct) {
        ct.ThrowIfCancellationRequested();
        var (driver, chrome) = Locate();
        var pilot = new BrowserDriver();
        try {
            await pilot.Connect(driver, chrome, ct);
            return pilot;
        } catch {
            await pilot.DisposeAsync();
            throw;
        }
    }

    async Task Connect(string driver, string chrome, CancellationToken ct) {
        var route = "f5-" + Guid.NewGuid().ToString("N");
        var info = new ProcessStartInfo(driver) {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = home.FullName, ArgumentList = { "--port=0", "--url-base=/" + route }
        };
        // Do not leak server environment variables or reuse desktop credentials.
        info.Environment.Clear();
        foreach (var name in new[] { "DISPLAY", "LANG", "LC_ALL", "XDG_RUNTIME_DIR", "WAYLAND_DISPLAY", "XAUTHORITY" })
            if (Environment.GetEnvironmentVariable(name) is {} value) info.Environment[name] = value;
        if (!info.Environment.ContainsKey("XAUTHORITY"))
            info.Environment["XAUTHORITY"] = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".Xauthority");
        info.Environment["PATH"] = "/usr/bin:/bin";
        info.Environment["HOME"] = info.Environment["TMPDIR"] = home.FullName;
        owner = Process.Start(info) ?? throw new InvalidOperationException();
        owner.BeginErrorReadLine();
        const string started = "ChromeDriver was started successfully on port ";
        using var opening = CancellationTokenSource.CreateLinkedTokenSource(ct);
        opening.CancelAfter(TimeSpan.FromSeconds(8));
        while (await owner.StandardOutput.ReadLineAsync(opening.Token) is {} line) {
            if (!line.StartsWith(started, StringComparison.Ordinal) ||
                !ushort.TryParse(line[started.Length..].TrimEnd('.'), out var port) || port == 0) continue;
            http.BaseAddress = new Uri($"http://127.0.0.1:{port}/{route}/");
            break;
        }
        if (http.BaseAddress == null) throw new InvalidOperationException();
        _ = owner.StandardOutput.BaseStream.CopyToAsync(Stream.Null);
        var options = new {
            binary = chrome,
            args = new[] { "--remote-debugging-pipe", "--no-first-run", "--disable-sync", "--disable-extensions",
                "--disable-background-networking", "--password-store=basic", "--incognito" },
            excludeSwitches = new[] { "disable-popup-blocking" },
            prefs = new Dictionary<string, object> {
                ["credentials_enable_service"] = false, ["profile.password_manager_enabled"] = false,
                ["profile.default_content_setting_values.notifications"] = 2,
                ["profile.default_content_setting_values.automatic_downloads"] = 2
            }
        };
        var caps = new Dictionary<string, object> {
            ["browserName"] = "chrome", ["pageLoadStrategy"] = "eager", ["goog:chromeOptions"] = options,
            ["unhandledPromptBehavior"] = "ignore", ["timeouts"] = new { pageLoad = 10000, @implicit = 0 }
        };
        var response = await Send(HttpMethod.Post, "session", new { capabilities = new { alwaysMatch = caps } }, ct);
        if (response.GetProperty("sessionId").GetString() is not { Length: 32 } id || !id.All(Uri.IsHexDigit))
            throw new InvalidOperationException();
        session = "session/" + id;
        await Command("goog/cdp/execute", new { cmd = "Browser.setDownloadBehavior", @params = new { behavior = "deny" } }, ct);
    }

    async Task<JsonElement> Send(HttpMethod method, string path, object? body, CancellationToken ct) {
        ct.ThrowIfCancellationRequested();
        if (owner?.HasExited != false) throw new InvalidOperationException();
        using var request = new HttpRequestMessage(method, path);
        // ChromeDriver expects a fixed Content-Length for POST requests.
        if (body != null) {
            request.Content = JsonContent.Create(body);
            await request.Content.LoadIntoBufferAsync(ct);
        }
        using var response = await http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
        return json.GetProperty("value");
    }

    Task<JsonElement> Command(string path, object? body, CancellationToken ct) =>
        Send(body == null ? HttpMethod.Get : HttpMethod.Post, session + "/" + path, body, ct);

    internal Task Navigate(string url, CancellationToken ct) => Command("url", new { url }, ct);
    internal async Task<(string Tab, string Url)> Active(CancellationToken ct) {
        var tabs = await Command("window/handles", null, ct);
        if (tabs.GetArrayLength() != 1) throw new InvalidOperationException();
        var url = (await Command("url", null, ct)).GetString() ?? throw new InvalidOperationException();
        return (tabs[0].GetString() ?? throw new InvalidOperationException(), url);
    }

    static string Element(JsonElement item) {
        var id = item.GetProperty("element-6066-11e4-a52e-4f735466cecf").GetString();
        if (id is not { Length: > 0 and <= 256 } || id is "." or ".." ||
            id.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '-' or '_'))) throw new InvalidOperationException();
        return id;
    }

    internal async Task<string[]> Links(bool search, CancellationToken ct) {
        const string link = "a[href]:not([download],[onclick],[aria-disabled=true],[inert],[hidden],[target]:not([target=''],[target='_self']))";
        var value = search ? "#search " + link + ":has(h3)" : ":is(main,article,[role=main],#mw-content-text,#main-content) " + link;
        var items = await Command("elements", new { @using = "css selector", value }, ct);
        if (items.GetArrayLength() > 160) return [];
        return items.EnumerateArray().Select(Element).ToArray();
    }

    internal async Task<string?> Href(string id, CancellationToken ct) =>
        (await Command("element/" + id + "/property/href", null, ct)).GetString();

    internal async Task<string?> Title(string id, bool search, CancellationToken ct) {
        var path = "element/" + id + "/";
        if (!(await Command(path + "displayed", null, ct)).GetBoolean() ||
            !(await Command(path + "enabled", null, ct)).GetBoolean()) return null;
        if (search) {
            var headings = await Command(path + "elements", new { @using = "css selector", value = "h3" }, ct);
            if (headings.GetArrayLength() != 1) return null;
            path = "element/" + Element(headings[0]) + "/";
            if (!(await Command(path + "displayed", null, ct)).GetBoolean()) return null;
        }
        return (await Command(path + "text", null, ct)).GetString();
    }

    internal Task Click(string id, CancellationToken ct) => Command("element/" + id + "/click", new { }, ct);

    public async ValueTask DisposeAsync() {
        if (owner != null) {
            try {
                using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                if (session != null) await Send(HttpMethod.Delete, session, null, stop.Token);
            } catch { /* Driver or window already gone. */ }
            try {
                if (!owner.HasExited) owner.Kill(entireProcessTree: true);
                await owner.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2));
            } catch { /* Best effort on session teardown. */ }
            owner.Dispose();
        }
        http.Dispose();
        try { home.Delete(true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
