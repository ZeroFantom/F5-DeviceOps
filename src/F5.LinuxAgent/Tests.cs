using F5.Shared;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace F5.LinuxAgent;

internal static class Tests {
    static void Check(bool ok, string step) {
        if (!ok) throw new InvalidOperationException("Linux Agent check failed: " + step);
    }

    static void Reject(Action action, string step) {
        try { action(); } catch (AgentError) { return; }
        Check(false, step);
    }

    internal static async Task Run() {
        var test = Directory.CreateTempSubdirectory("f5-agent-");
        try {
            LocalTls.SelfTest();
            LinuxAppPilot.SelfTest();
            var folder = Path.Combine(test.FullName, "private", "agent");
            var creds = new Credentials("https://192.168.9.4:5275/", Guid.NewGuid().ToString("N"),
                new string('A', 64), new string('B', 64), "LINUX-01");
            var ticket = new BootstrapBundle(creds.Server, new string('C', 64), DateTimeOffset.UtcNow.AddHours(1),
                ReleaseVersion.Current, creds.TlsPin);
            var zip = Path.Combine(test.FullName, "bundle.zip");
            using (var file = ZipFile.Open(zip, ZipArchiveMode.Create)) {
                using var config = file.CreateEntry("updater/F5-enrollment.json").Open();
                JsonSerializer.Serialize(config, ticket, StationState.Json);
            }
            Check(Enrollment.Read(zip) == ticket, "bundle");
            var first = new Options(Name: creds.Machine);
            Check(Recovery.For(first, new MissingInvitationError(), false) is { Pick: true, Retry: null }, "first launch");
            var locked = new AgentError("locked");
            Check(Recovery.For(first, locked, false) is { Pick: false, Message: "locked" }, "show actual startup error");
            var startup = first with { Bundle = zip };
            var reconnect = Recovery.For(startup, new HttpRequestException(), false);
            Check(reconnect.Pick && reconnect.Retry == startup, "retry selected ZIP");
            Check(Recovery.For(startup, locked, true) is { Pick: false, Retry: { Bundle: null, Name: null } }, "retry saved station");
            Reject(() => Enrollment.Validate(ticket with { Server = "http://192.168.9.4/" }), "plain HTTP");
            Reject(() => Enrollment.Validate(ticket with { ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1) }), "expired ticket");
            Reject(() => Enrollment.Validate(ticket with { TlsPin = "wrong" }), "TLS pin");
            Reject(() => Enrollment.Validate(ticket with { Version = "0.0.0" }), "old ticket");
            using (var file = ZipFile.Open(zip, ZipArchiveMode.Update))
                file.CreateEntry("updater/F5-enrollment.json");
            Reject(() => Enrollment.Read(zip), "duplicate enrollment");
            string nonce;
            using (var state = new StationState(folder)) {
                Check(state.Read() == null, "empty state");
                Reject(() => new StationState(folder).Dispose(), "single instance");
                nonce = state.Nonce(ticket.Ticket, creds.Machine, "tester");
            }
            using (var state = new StationState(folder)) {
                Check(BootstrapPairing.IdValid(nonce) && state.Nonce(ticket.Ticket, creds.Machine, "tester") == nonce
                    && state.Nonce(ticket.Ticket, creds.Machine, "tester2") != nonce, "retry nonce");
                state.Save(creds);
            }
            var station = Path.Combine(folder, "station.json");
            Check(!File.Exists(Path.Combine(folder, "pending.key")) && !File.ReadAllText(station).Contains(ticket.Ticket), "no invitation persisted");
            Check(File.GetUnixFileMode(station) == (UnixFileMode.UserRead | UnixFileMode.UserWrite), "user permissions");
            using (var state = new StationState(folder)) {
                Check(state.Read() == creds, "settings reload");
                File.SetUnixFileMode(station, UnixFileMode.GroupRead | UnixFileMode.UserRead | UnixFileMode.UserWrite);
                Reject(() => state.Read(), "shared credentials");
                File.Delete(station);
                File.CreateSymbolicLink(station, zip);
                Reject(() => state.Read(), "symlink");
            }
            Check(Inventory.Bit("10000 0 0 0 0", 272) && !Inventory.Bit("0 10000", 272), "Linux key capabilities");
            Inventory.SelfTest();
            await Lighting.SelfTest();
            var devices = Inventory.Capture(creds.Machine);
            Check(devices.AgentVersion == ReleaseVersion.Current && devices.Os.Contains("Linux") && devices.Devices.Length <= 500, "inventory");
            await PollTests(creds);
            await AiTests.Run(creds);
            await EnrollmentRetry(creds, ticket, nonce);
            Console.WriteLine("PASS Linux Agent: invitation retry, permissions, restart, peripherals, storage, inventory, cancel, expired jobs and notification deduplication");
        } finally { test.Delete(true); }
    }

    static async Task PollTests(Credentials creds) {
        var handler = new MockServer(creds);
        using var http = new HttpClient(handler) { BaseAddress = creds.Validate() };
        int shown = 0, opened = 0;
        var session = new StationSession(http, creds, new((_, _) => { }, _ => { }, Show: () => {
            opened++;
            return Task.FromResult(true);
        }, Toast: _ => {
            shown++;
            return Task.FromResult(true);
        }));
        await session.Tick(default);
        Check(handler.Snapshots == 2 && handler.Result?.State == "completed", "confirmed inventory refresh");
        handler.Job = handler.Job with { Id = Guid.NewGuid().ToString("N"), Kind = "restart-pc" };
        await session.Tick(default);
        Check(handler.Result?.State == "declined", "unsupported job");
        handler.Job = handler.Job with { Id = Guid.NewGuid().ToString("N"), Kind = "inventory", CancelRequested = true };
        await session.Tick(default);
        Check(handler.Result?.State == "cancelled" && handler.Snapshots == 2 && shown == 1, "cancel and notification replay");

        // An expired command is not a station authorization failure. The accepted
        // heartbeat still carries confirmations (including notices).
        handler.Job = handler.Job with { Id = Guid.NewGuid().ToString("N"), Kind = "agent-fullscreen", CancelRequested = false };
        handler.ExpireResult = true;
        await session.Tick(default);
        await session.Tick(default);
        Check(handler.Acks == 5 && opened == 1, "expired results preserve notices and suppress action replay");
    }

    static async Task EnrollmentRetry(Credentials creds, BootstrapBundle ticket, string nonce) {
        var request = new BootstrapAutoRequest(ticket.Ticket, nonce, creds.Machine, ReleaseVersion.Current, "tester");
        var expected = new BootstrapAutoGrant(creds.Server, creds.Machine, creds.Id, new string('D', 64), creds.Token, "tester", null);
        var handler = new Admission(request, expected);
        using var client = new HttpClient(handler) { BaseAddress = creds.Validate() };
        var waits = 0;
        Task Delay(TimeSpan _, CancellationToken ct) {
            waits++;
            return Task.CompletedTask;
        }
        var grant = await Enrollment.RequestGrant(client, request, Delay, default);
        Check(grant == expected && handler.Attempts == 2 && waits == 1, "same enrollment after restart");
        handler.Denied = true;
        try {
            await Enrollment.RequestGrant(client, request, Delay, default);
            Check(false, "rejected invitation accepted");
        } catch (AgentError e) {
            Check(handler.Attempts == 3 && waits == 1 && e.Message.Contains("403") && e.Message.Contains("приглашение") &&
                !e.Message.Contains("sensitive"), "denial is not retried or leaked");
        }
        handler.Denied = false;
        handler.Unavailable = true;
        try {
            await Enrollment.RequestGrant(client, request, Delay, default);
            Check(false, "unavailable server admitted enrollment");
        } catch (AgentError e) {
            Check(handler.Attempts == 6 && waits == 3 && e.Message.Contains("503"), "three attempts maximum");
        }
    }

    sealed class Admission(BootstrapAutoRequest expected, BootstrapAutoGrant grant) : HttpMessageHandler {
        internal int Attempts;
        internal bool Denied, Unavailable;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct) {
            Check(req.RequestUri!.AbsolutePath == "/api/bootstrap/auto" && req.Headers.Authorization == null &&
                await req.Content!.ReadFromJsonAsync<BootstrapAutoRequest>(cancellationToken: ct) == expected, "stable enrollment request");
            Attempts++;
            if (Denied) {
                var response = new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent("sensitive") };
                response.Headers.Add("X-F5-Bootstrap-Reason", "invitation");
                return response;
            }
            return Unavailable || Attempts == 1 ? new(HttpStatusCode.ServiceUnavailable) :
                new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(grant) };
        }
    }

    sealed class MockServer(Credentials credentials) : HttpMessageHandler {
        internal Job Job = new(Guid.NewGuid().ToString("N"), "inventory", DateTimeOffset.UtcNow, "delivered");
        internal JobResult? Result;
        internal int Snapshots, Acks;
        internal bool ExpireResult;
        readonly GuestNotice toast = new(Guid.NewGuid().ToString("N"), "toast", "QA", DateTimeOffset.UtcNow.AddMinutes(2));

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct) {
            var path = req.RequestUri!.AbsolutePath;
            var prefix = "/api/v1/agent/" + credentials.Id + "/";
            Check(req.Method == HttpMethod.Post && req.Headers.Authorization?.Parameter == credentials.Token, "bearer");
            if (path == prefix + "heartbeat") {
                var report = await req.Content!.ReadFromJsonAsync<Heartbeat>(cancellationToken: ct);
                Check(report is { RemoteCommands: false, StationTools: false }, "Windows capabilities disabled");
                if (report!.Snapshot != null) Snapshots++;
                return new(HttpStatusCode.OK) {
                    Content = JsonContent.Create(new PollResponse(Job, SnapshotStored: true, Guest: new(false, [toast])))
                };
            }
            if (path == prefix + "jobs/" + Job.Id + "/result") {
                if (ExpireResult) return new(HttpStatusCode.NotFound);
                Result = await req.Content!.ReadFromJsonAsync<JobResult>(cancellationToken: ct);
            } else {
                Check(path == prefix + "guest-notice/ack", "endpoint");
                Acks++;
            }
            return new(HttpStatusCode.OK);
        }
    }
}
