using F5.Shared;
using System.Text.Json;

sealed partial class NetworkTrafficStore
{
    /// <summary>Проверяет разрешения сети на настоящей очереди SQLite с синтетическим отчётом службы. Вызовов сети нет.</summary>
    static void GuestConsoleNetworkTest(string root, Database db, Store store, EnrollmentCreated pc, ServiceHeartbeat ready)
    {
        static void Check(bool success, string scenario)
        {
            if (!success) throw new InvalidOperationException("Console network: " + scenario);
        }
        static int? Code(IResult result) => (result as IStatusCodeHttpResult)?.StatusCode;
        var id = pc.Id;
        var account = new GuestAccounts(db);
        var support = new GuestSupport(root);
        var marker = Guid.NewGuid();
        var api = new GuestInternetAccess(db, store, account, support);
        IResult Request(GuestConnectionRequest request) => api.Request(id, pc.ServiceToken, marker, request);
        int? Policy(int revision, bool enabled, Dictionary<string, bool> exceptions) =>
            Code(api.SettingsForClub(true, new(revision, enabled, exceptions, true)));
        GuestConnectionStatus Start(string target)
        {
            var result = Request(new(target)) as IValueHttpResult;
            return result?.Value is GuestConnectionStatus { State: "queued" } status
                ? status : throw new InvalidOperationException("Guest job was not queued");
        }
        Job? Dispatch(Guid? console, bool current = true)
        {
            Job? job = null;
            api.Dispatch(id, console, current, permit =>
            {
                job = store.Poll(id, null, true, ready, guestPermit: permit);
                return Results.NoContent();
            });
            return job;
        }

        store.Poll(id, new Snapshot(pc.Machine, "Windows", [], null, ReleaseVersion.Current), false);
        Check(!api.Visible(id) && Code(Request(new("zapret"))) == 403, "default off");
        Check(Policy(0, true, new() { ["foreign"] = false }) == 400 && Policy(0, true, new()) == 200, "club scope");
        Check(Policy(0, false, new()) == 409, "stale revision");
        Check(!api.Visible(id), "accounts and network tools required");
        File.WriteAllText(Path.Combine(root, "guest-accounts-enabled.json"), JsonSerializer.Serialize(new[] { id }));
        File.WriteAllText(Path.Combine(root, "guest-network-tools.json"), JsonSerializer.Serialize(new[] { id }));
        support = new GuestSupport(root);
        api = new(db, store, account, support);
        Check(api.Visible(id), "saved policy");
        Check(Policy(1, true, new() { [id] = false }) == 200 && !api.Visible(id), "station deny");
        Check(Policy(2, false, new() { [id] = true }) == 200 && api.Visible(id), "station allow");
        store.Poll(id, new Snapshot(pc.Machine, "Windows", [], null, "0.1.0"), false);
        Check(!api.Visible(id) && Code(Request(new("zapret"))) == 403, "older Agent");
        store.Poll(id, new Snapshot(pc.Machine, "Windows", [], null, ReleaseVersion.Current), false);
        store.Poll(id, null, true, ready with { Version = "0.1.0" });
        Check(!api.Visible(id) && Code(Request(new("zapret"))) == 403, "older Service");
        store.Poll(id, null, true, ready);
        Check(Code(api.Request(id, pc.Token, marker, new("zapret"))) == 401, "Agent role denied");
        Check(Code(api.Request(id, pc.ServiceToken, null, new("zapret"))) == 403, "console required");
        foreach (var target in new[] { "discord", "youtube", "warp", "langame-vpn", "restart-pc" })
            Check(Code(Request(new(target))) == 400, "restricted target");
        Check(Code(Request(new("zapret", Confirm: true))) == 400 && Code(Request(new("zapret", Guid.NewGuid().ToString("N")))) == 400,
            "mixed request");

        var first = Start("zapret");
        Check(Code(Request(new("zapret"))) == 409, "no token replay");
        Check(Code(api.Request(id, pc.ServiceToken, Guid.NewGuid(), new(JobId: first.JobId))) == 404, "status belongs to same console");
        Check(Dispatch(marker) is { Origin: GuestConnection.ConsoleOrigin, Actor: "zapret" } job && job.Id == first.JobId &&
            !store.ActiveNetworkJob(id, job.Id, "zapret") && !store.ActiveNetworkJob(id, job.Id, "warp"), "no installer access");
        Check(store.Complete(id, first.JobId, new("completed", "fixture"), true), "completion");
        Check(Request(new(JobId: first.JobId)) is IValueHttpResult { Value: GuestConnectionStatus { State: "completed" } },
            "status after completion");
        Check(Code(new GuestNetworkAccess().Request(store, id, "profile", new(JobId: first.JobId))) == 404, "profile isolation");

        foreach (var reason in new[] { "console", "version", "policy", "restart", "missing" })
        {
            api = new(db, store, account, support);
            marker = Guid.NewGuid();
            var pending = Start("zapret-warp");
            if (reason == "policy") Check(Policy(3, false, new()) == 200 && Policy(4, true, new()) == 200, "permission turnover");
            if (reason == "restart") api = new(db, store, account, support);
            Guid? current = reason switch { "console" => Guid.NewGuid(), "missing" => null, _ => marker };
            Check(Dispatch(current, reason != "version") == null && Dispatch(marker) == null &&
                store.JobStatus(id, pending.JobId, "LAB")?.State == "declined", "revocation on " + reason);
        }
        Console.WriteLine("PASS: guest console opt-in, club and station exceptions, version checks, isolated grants, replay and revocation");
    }
}
