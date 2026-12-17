using F5.AgentInternal;
using F5.Shared;
using System.Net.Http.Json;
using System.Text.Json;

namespace F5.LinuxAgent;

internal static class AiModel {
    static readonly HttpClient Loopback = new(new SocketsHttpHandler {
        AllowAutoRedirect = false, UseCookies = false, UseProxy = false, ConnectTimeout = TimeSpan.FromSeconds(3)
    }) {
        BaseAddress = new Uri("http://127.0.0.1:1234/"), Timeout = TimeSpan.FromSeconds(45),
        MaxResponseContentBufferSize = 65_536
    };

    sealed record Model(string Id);
    sealed record Catalog(Model[] Data);
    sealed record Message(string Role, string Content);
    sealed record Choice(Message Message, string finish_reason);
    sealed record Completion(Choice[] Choices);

    internal static async Task<string> Answer(AiClient club, AiLease lease, string token, string question,
        CancellationToken ct, HttpClient? local = null) {
        club.Check(lease, ct);
        var knowledge = await club.Knowledge(token, ct);
        club.Check(lease, ct);
        var policy = lease.Policy;
        var profile = policy.Pool ? GuestProfile.Desktop : new GuestProfile(policy.Profile);
        var materials = await Task.Run(() => profile.Search(question, knowledge), ct);
        if (materials.Length == 0) return GuestPrompt.UnknownReply;
        club.Check(lease, ct);
        if (policy.Pool) {
            var answer = await club.Pool(token, question, materials, ct);
            club.Check(lease, ct);
            return GuestPrompt.CleanAnswer(answer);
        }

        // Only use a locally advertised identifier for the exact policy model.
        // No CLI, dynamic endpoint, arbitrary model id, installation or download.
        var http = local ?? Loopback;
        var id = profile.Limits.Model;
        club.Report(lease, "busy");
        bool success = false;
        try {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(45));
            using var models = await http.GetAsync("v1/models", timeout.Token);
            var catalog = await models.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<Catalog>(timeout.Token);
            if (catalog?.Data is not { Length: > 0 and <= 512 } list || !list.Any(m => m?.Id == id))
                return Reference(materials);
            club.Check(lease, ct);
            using var response = await http.PostAsJsonAsync("v1/chat/completions", new {
                model = id, temperature = 0.1, max_tokens = profile.Limits.Output, stream = false,
                messages = new[] { new Message("system", GuestPrompt.System),
                    new Message("user", GuestProfile.Input(question, materials)) }
            }, timeout.Token);
            var result = await response.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<Completion>(timeout.Token);
            club.Check(lease, ct);
            if (result?.Choices is not [{ finish_reason: "stop", Message: { Role: "assistant", Content: { Length: > 0 and <= 4000 } text } }])
                return Reference(materials);
            success = true;
            return GuestPrompt.CleanAnswer(text);
        } catch (Exception e) when (!ct.IsCancellationRequested &&
            e is HttpRequestException or JsonException or OperationCanceledException or IOException) {
            return Reference(materials);
        } finally { club.Report(lease, success ? "loaded" : "unknown"); }
    }

    static string Reference(string[] materials) =>
        "Локальная модель недоступна. Выдержка из справки клуба\n" + GuestPrompt.CleanAnswer(materials[0]);
}
