using F5.Shared;
using System.Net;
using System.Net.Http.Json;

internal sealed partial class GuestConsoleBridge
{
    /// <summary>Проверяет границу IPC и выдачу локального разрешения без подключения к сети или запуска программ.</summary>
    internal static async Task SelfTest()
    {
        var witness = new GuestInternetSessionWitness(TimeProvider.System);
        var console = new GuestDesktopStamp(1, 1, 2, 0, 77, 42, "fixture");
        var calls = 0;
        var grants = 0;
        var bridge = new GuestConsoleBridge(witness, () => grants++, pid => pid == 77 ? console : null);
        var station = Guid.NewGuid().ToString("N");
        var id = Guid.NewGuid().ToString("N");
        var serviceToken = new string('b', 64);
        var server = new Uri("https://fixture.invalid");
        var post = new LocalAgentRequest(station, new string('a',64), "POST", LocalTransport.GuestInternetPath,
            """{"target":"zapret-warp"}""");
        var job = new Job(id,GuestConnection.Command("zapret-warp")!,DateTimeOffset.UtcNow,
            Origin:GuestConnection.ConsoleOrigin, Actor:"zapret-warp");
        var caller = (77u, 42L);
        string? header = null;
        bool switchSession = false;
        using var http = new HttpClient(new Stub(message =>
        {
            if (message.RequestUri?.AbsolutePath != $"/api/v1/service/{station}/guest-internet" ||
                message.Headers.Authorization?.Parameter != serviceToken ||
                message.Headers.Contains(LocalTransport.GuestSessionHeader)) throw new InvalidOperationException("Wrong console scope");
            var value = message.Headers.GetValues(GuestConnection.ConsoleHeader).Single();
            if (!Guid.TryParseExact(value, "N", out _) || calls == 1 && header != value)
                throw new InvalidOperationException("Missing console binding");
            calls++;
            header = value;
            if (switchSession) witness.SessionChanged();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new GuestConnectionStatus(id,"queued","fixture"))
            };
        }));
        async Task Expect(LocalAgentRequest request,int expected)
        {
            var reply = await bridge.Relay(http,server,station,serviceToken,caller,request,CancellationToken.None);
            if(reply.Status != expected) throw new InvalidOperationException($"Unexpected console reply {reply.Status}");
        }
        void Advertise() => bridge.Observe(caller,post.Token,bridge.Generation,"""{"guestInternet":true}""");
        witness.Start();
        await Expect(post,403);
        Advertise();
        await Expect(post with{Token = new string('f',64)},403);
        await Expect(post with{Body = """{"target":"discord"}"""},403);
        await Expect(post,200);
        if (!bridge.Permits(job) || bridge.Permits(job with {Id = station}) || bridge.Permits(job with {Actor="warp"}))
            throw new InvalidOperationException("Console job mismatch");
        await Expect(post,409);
        var status = post with { Body=System.Text.Json.JsonSerializer.Serialize(new{jobId=id}) };
        await Expect(status,200);
        witness.SessionChanged();
        if (bridge.Permits(job)) throw new InvalidOperationException("Permit survived console change");
        await Expect(status,403);
        Advertise();
        switchSession=true;
        await Expect(post,403);
        if(calls!=3 || grants!=1 || bridge.Permits(job)) throw new InvalidOperationException("Stale console grant");
    }

    sealed class Stub(Func<HttpRequestMessage,HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage message,CancellationToken cancellationToken) =>
            Task.FromResult(respond(message));
    }
}
