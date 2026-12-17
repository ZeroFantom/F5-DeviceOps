using F5.AgentInternal;
using F5.Shared;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace F5.LinuxAgent;

internal static class AiTests {
    static void Check(bool condition, string step) {
        if (!condition) throw new InvalidOperationException("Linux AI: " + step);
    }

    internal static async Task Run(Credentials credentials) {
        LinuxBrowserPilot.SelfTest();
        GuestPrompt.SelfTest();
        GuestGameLibrary.SelfTest();
        var station = new Fixture(credentials);
        var model = new Model();
        using var remote = new HttpClient(station) { BaseAddress = credentials.Validate() };
        using var local = new HttpClient(model) { BaseAddress = new Uri("http://127.0.0.1:1234/") };
        var client = new AiClient(remote, credentials);
        var enabled = new GuestState(true, [], UiAutomation: true, WindowExploration: true);
        client.Update(enabled, Environment.TickCount64 - 30_001);
        Check(client.Current == null, "stale initial policy");
        client.Update(enabled with { AiProfile = AiResourceProfiles.Balanced }, Environment.TickCount64);
        Check(client.Current == null, "unsupported profile");
        client.Update(enabled with { AiProfile = AiResourceProfiles.Standard with { Model = "edited" } }, Environment.TickCount64);
        Check(client.Current == null, "unauthorized model");
        client.Update(enabled, Environment.TickCount64);
        var lease = client.Current!;
        client.Update(enabled, Environment.TickCount64);
        Check(ReferenceEquals(lease, client.Current), "renew current permissions");
        var user = await client.Login(lease, new("Player", "test1234"), false, default);
        Check(await client.Renew(lease, user.Token, default) > DateTimeOffset.UtcNow, "renew guest");
        int approvals = 0, calls = 0;
        Task<int?> Refuse(string message, string action, AiChoice[] choices, CancellationToken ct) {
            approvals++;
            return Task.FromResult<int?>(null);
        }
        Task<string> Ask(string question) => AiAssistant.Ask(client, client.Current!, user.Token, question, Refuse, _ => { }, default);
        Check(await Ask("Какая у тебя модель?") == GuestPrompt.PrivateReply, "technical query");
        Check((await Ask("Как тренироваться в CS2?")).Contains("Тренировка"), "local game answer");
        Check(await Ask("В Steam открой библиотеку") == AiAssistant.Cancelled &&
            await Ask("В браузере найди настройки Steam") == AiAssistant.Cancelled &&
            await Ask("Позови администратора") == AiAssistant.Cancelled && approvals == 3 && station.Requests == 2,
            "no worker, ticket or inference before consent");
        Check((await Ask("Найди в интернете пароль от Steam")).Contains("Не указывайте") && approvals == 3,
            "no private search");
        AiChoice[] choices = [new(2, "Контроллер"), new(5, "Библиотека")];
        Task<string> Run(AiChoice[] options, int selection) => AiAssistant.Select(lease, options, "choice",
            (_, _, _, _) => Task.FromResult<int?>(selection), (id, ct) => { calls++; return Task.FromResult(id.ToString()); }, default);
        Check(await Run(choices, 7) == AiAssistant.Cancelled && await Run([choices[0], choices[0]], 2) == AiAssistant.NoActions &&
            calls == 0 && await Run(choices, 5) == "5" && calls == 1, "bind consent to offered ID");
        var answer = await AiModel.Answer(client, lease, user.Token, "Правила посещения", lease.Token, local);
        Check(answer == "Поможет администратор." && model.Calls == 2 && client.Runtime is { State: "loaded", Profile: "standard" },
            "bounded local model");
        model.Listed = false;
        answer = await AiModel.Answer(client, lease, user.Token, "Правила посещения", lease.Token, local);
        Check(answer.Contains(GuestSources.Rules) && !answer.Contains("STALE") && model.Calls == 3, "missing local model");
        try {
            await AiAssistant.Select(lease, choices, "test", (_, _, _, _) => {
                client.Update(enabled with { WindowExploration = false }, Environment.TickCount64);
                return Task.FromResult<int?>(5);
            }, (_, _) => { calls++; return Task.FromResult("unexpected"); }, default);
            throw new InvalidOperationException("accepted revoked selection");
        } catch (OperationCanceledException) { }
        Check(lease.Token.IsCancellationRequested && calls == 1 && (await Ask("Открой библиотеку Steam")).Contains("не разрешил"),
            "navigation revoked");
        client.Update(enabled with { PoolEnabled = true }, Environment.TickCount64);
        Check(await Ask("Правила посещения") == AiAssistant.Cancelled && station.Submits == 0, "pool permission");
        answer = await AiAssistant.Ask(client, client.Current!, user.Token, "Правила посещения",
            (_, _, _, _) => Task.FromResult<int?>(0), _ => { }, default);
        Check(answer == "Ответ клуба" && station.Submits == 1 && station.Cleaned && model.Calls == 3, "pool lifecycle");
        await client.Logout(user.Token);
        client.Revoke();
        Check(client.Current == null && client.Runtime == null && station.SignedOut, "closed grant");
        Console.WriteLine("PASS Linux AI: guest lease, scoped tokens, prompt filter, consent, revocation, games, LM Studio and club pool fixtures");
    }

    static HttpResponseMessage Reply(object data) => new(HttpStatusCode.OK) { Content = JsonContent.Create(data) };
    sealed class Fixture(Credentials credentials) : HttpMessageHandler {
        readonly string token = new('E', 64);
        internal int Requests, Submits;
        internal bool Cleaned, SignedOut;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct) {
            Requests++;
            var prefix = "/api/v1/agent/" + credentials.Id + "/";
            var path = req.RequestUri!.AbsolutePath;
            Check(path.StartsWith(prefix) && req.Headers.Authorization?.Parameter == credentials.Token, "station token");
            path = path[prefix.Length..];
            var scoped = req.Headers.TryGetValues(LocalTransport.GuestSessionHeader, out var values);
            Check(scoped == LocalTransport.RequiresGuestSession(path) && (!scoped || values!.Single() == token), "guest header");
            switch (path) {
                case "guest-account/login": return Reply(new GuestAccountGrant(new("user", "Player"), token, DateTimeOffset.UtcNow.AddSeconds(90)));
                case "guest-account/renew": return Reply(new { expires = DateTimeOffset.UtcNow.AddSeconds(90) });
                case "guest-account/logout": SignedOut = true; break;
                case "guest-knowledge":
                    return Reply(new GuestKnowledge([
                        new(GuestSources.Rules, "Правила посещения нужно уточнить у администратора.", DateTimeOffset.UtcNow.AddHours(-1)),
                        new(GuestSources.Langame, "STALE правила посещения", DateTimeOffset.UtcNow.AddDays(-4)),
                        new("https://invalid.example", "STALE правила посещения", DateTimeOffset.UtcNow.AddHours(-1))]));
                case "guest-pool/submit":
                    var q = await req.Content!.ReadFromJsonAsync<PoolQuestion>(ct);
                    Check(q?.Materials.Length == 1 && q.Question == "Правила посещения", "minimal pool question");
                    Submits++; break;
                case "guest-pool/read": return Reply(new PoolReply("completed", "Ответ клуба"));
                case "guest-pool/cancel": Cleaned = true; break;
                default: throw new InvalidOperationException("unexpected station route");
            }
            return new(HttpStatusCode.NoContent);
        }
    }

    sealed class Model : HttpMessageHandler {
        internal bool Listed = true;
        internal int Calls;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct) {
            Calls++;
            Check(req.Headers.Authorization == null && !req.Headers.Contains(LocalTransport.GuestSessionHeader), "local headers");
            if (req.RequestUri!.AbsolutePath == "/v1/models")
                return Reply(new { data = new[] { new { id = Listed ? AiResourceProfiles.Standard.Model : "unlisted" } } });
            var data = await req.Content!.ReadAsStringAsync(ct);
            using var json = JsonDocument.Parse(data);
            Check(req.RequestUri!.AbsolutePath == "/v1/chat/completions" &&
                json.RootElement.GetProperty("model").GetString() == AiResourceProfiles.Standard.Model &&
                json.RootElement.GetProperty("max_tokens").GetInt32() == 384 &&
                !data.Contains("Player") && !data.Contains("test1234") && !data.Contains("STALE") &&
                !data.Contains(new string('E', 64)), "minimal local inference");
            return Reply(new { choices = new[] { new {
                message = new { role = "assistant", content = "Поможет администратор." }, finish_reason = "stop" } } });
        }
    }
}
