using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Principal;
using System.Text.Json;
using F5.Shared;

// One-time local maintenance for stations whose 1.1.29 updater cannot
// reach staging on a console with a zero WTS LastInputTime.
static class Transition {
    const string From = "1.1.29", To = "1.1.30";
    static readonly string Programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
    static readonly string Root = Path.Combine(Programs, "F5-DeviceOps-Service");
    static readonly string Up = Path.Combine(Root, "updater");
    static readonly string Live = Path.Combine(Up, "bin");
    record Settings(string Server, string Id, string Token, string TlsPin);
    record Offer(string Version, int Protocol, bool Busy);
    static string Build(string dir, string name) =>
        AssemblyName.GetAssemblyName(Path.Combine(dir, name + ".dll")).Version!.ToString(3);
    static void Require(bool ok, string reason) {
        if (!ok) throw new InvalidOperationException(reason);
    }
    static void Plain(string path) =>
        Require(!File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint), "Linked installation path");
    static void CheckWindow() {
        Require(UpdateSessionGuard.SelfUpdateAllowed(), "Session unavailable");
        foreach (var name in new[]{"F5.Automation","F5.ControlCenter","F5.Setup","F5.Updater"})
            Require(Process.GetProcessesByName(name).Length == 0, "Maintenance or automation running");
        var queue = Path.Combine(Root, "automation");
        Require(!Directory.Exists(queue) || !Directory.EnumerateFiles(queue).Any(f =>
            f.EndsWith(".request.json", StringComparison.OrdinalIgnoreCase) ||
            f.EndsWith(".claimed.json", StringComparison.OrdinalIgnoreCase) ||
            Path.GetFileName(f).Equals("studio.claim", StringComparison.OrdinalIgnoreCase)), "Automation queued");
        Require(!Directory.Exists(Path.Combine(Up,"self-stage","pending")) &&
            !File.Exists(Path.Combine(Up,"self-stage","last-result.json")) &&
            !File.Exists(Path.Combine(Up,"transaction.json")) && !File.Exists(Path.Combine(Up,"self-repair.json")) &&
            !File.Exists(Path.Combine(Root,"migration.json")), "Review existing update state");
    }
    static bool Supported(string current, bool apply) => current == From || (!apply && current == To);
    static bool Eligible(JsonDocument doc) =>
        doc.RootElement.TryGetProperty("busy", out var busy) && busy.ValueKind == JsonValueKind.False &&
        doc.Deserialize<Offer>(JsonSerializerOptions.Web) is {Version:To,Protocol:1,Busy:false};
    static void SelfTest() {
        Require(Supported(From,true) && Supported(To,false) && !Supported(To,true) &&
            !Supported("1.1.28",true) && !Supported("1.1.31",true), "Version gate");
        foreach (var (version,protocol,busy,expected) in new[] {
            (To,1,false,true),(To,1,true,false),(To,2,false,false),(From,1,false,false)
        }) {
            using var doc = JsonSerializer.SerializeToDocument(new {version,protocol,busy});
            Require(Eligible(doc) == expected, "Offer gate");
        }
        using var missing = JsonSerializer.SerializeToDocument(new {version=To,protocol=1});
        Require(!Eligible(missing), "Missing occupancy evidence");
        UpdateSessionGuard.SelfTest();
        UpdaterTransitionKit.SelfTest();
        DirectorySwap.SelfTest();
        Console.WriteLine("PASS: transition version, offer, WTS, signed archive and rollback");
    }
    static async Task CheckServer(HttpClient http, CancellationToken ct) {
        using var rollout = await http.GetAsync("release", HttpCompletionOption.ResponseHeadersRead, ct);
        Require(rollout.StatusCode == HttpStatusCode.NoContent, "Agent/Service rollout or unknown state");
        using var response = await http.GetAsync("updater-release", ct);
        Require(response.StatusCode == HttpStatusCode.OK, "No updater offer");
        using var doc = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
        Require(Eligible(doc), "Incompatible offer or station busy");
    }
    static async Task<byte[]> Metadata(HttpClient http, string name, int limit, CancellationToken ct) {
        using var response = await http.GetAsync($"updater-release/{To}/{name}", ct);
        response.EnsureSuccessStatusCode();
        var data = await response.Content.ReadAsByteArrayAsync(ct);
        Require(data.Length <= limit, "Metadata too large");
        return data;
    }
    static async Task Run(bool apply) {
        using var identity = WindowsIdentity.GetCurrent();
        Require(Environment.Is64BitProcess && new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator),
            "Run elevated on Windows x64");
        var settings = Path.Combine(Root,"settings.json");
        var keyFile = Path.Combine(Up,"release-public.xml");
        foreach (var path in new[]{Root,Up,Live,settings,keyFile}) Plain(path);
        Require(ReleaseVersion.UpdateCompatible(To), "Unsupported target");
        var current = Build(Live,"F5.Updater");
        Console.WriteLine($"Updater {current}");
        Require(Build(Live,"F5.Shared") == current, "Inconsistent updater");
        if (apply && current == To) { Console.WriteLine("Already current"); return; }
        Require(Supported(current,apply), "Unsupported previous version");
        Require(Build(Path.Combine(Root,"bin"),"F5.Service") == To &&
            Build(Path.Combine(Programs,"F5-DeviceOps-Agent"),"F5.Agent") == To &&
            File.ReadAllText(Path.Combine(Up,"version.txt")).Trim() == To, "Update Agent and Service first");
        CheckWindow();
        var cfg = JsonSerializer.Deserialize<Settings>(File.ReadAllText(settings), JsonSerializerOptions.Web)!;
        var origin = new Uri(cfg.Server);
        Require(origin.Scheme == "https" && origin.PathAndQuery == "/" && origin.UserInfo == "" &&
            origin.Fragment == "" && cfg.TlsPin is {Length:64} && LocalTls.ValidPin(cfg.TlsPin) &&
            Guid.TryParseExact(cfg.Id,"N",out _) && cfg.Token.Length == 64 && cfg.Token.All(Uri.IsHexDigit), "Invalid enrollment");
        using var http = new HttpClient(LocalTls.Handler(origin,cfg.TlsPin)) {
            BaseAddress = new Uri(origin,$"/api/v1/service/{cfg.Id}/"), MaxResponseContentBufferSize = 16384,
            Timeout = TimeSpan.FromMinutes(10)
        };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",cfg.Token);
        http.DefaultRequestHeaders.Add("X-F5-Repair-Protocol","2");
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        var ct = timeout.Token;
        await CheckServer(http,ct);
        var key = File.ReadAllText(keyFile);
        var manifest = UpdaterTransitionKit.VerifyManifest(await Metadata(http,"transition.json",16384,ct),
            await Metadata(http,"transition.sig",1024,ct),key,To);
        var temp = Path.Combine(Root,"transition-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try {
            var kit = Path.Combine(temp,"kit");
            using var archive = new FileStream(Path.Combine(temp,"transition.zip"),FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None);
            using (var response = await http.GetAsync($"updater-release/{To}/transition.zip",HttpCompletionOption.ResponseHeadersRead,ct)) {
                response.EnsureSuccessStatusCode();
                using var input = await response.Content.ReadAsStreamAsync(ct);
                var buffer = new byte[131072];
                int n;
                while ((n = await input.ReadAsync(buffer,ct)) > 0) {
                    Require(archive.Position + n <= manifest.Size,"Archive too large");
                    await archive.WriteAsync(buffer.AsMemory(0,n),ct);
                }
            }
            archive.Position = 0;
            UpdaterTransitionKit.ExtractVerified(archive,manifest,kit,ct);
            var agent = Path.Combine(kit,"agent");
            Require(Build(agent,"F5.Agent") == To && Build(Path.Combine(kit,"updater"),"F5.Updater") == To,"Kit version mismatch");
            Console.WriteLine($"Verified signed {To} transition, {manifest.Size} bytes");
            if (!apply) return;
            await CheckServer(http,ct);
            using var operation = File.Open(Path.Combine(Root,"operation.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
            CheckWindow();
            Require(Build(Live,"F5.Updater") == From, "Updater changed");
            var start = new ProcessStartInfo(Path.Combine(agent,"F5.Agent.exe")) {
                UseShellExecute=false, WorkingDirectory=agent, CreateNoWindow=true
            };
            foreach (var arg in new[]{"--managed-updater-replace",cfg.Id,From,ReleaseTrust.Fingerprint(key),manifest.UpdaterHash})
                start.ArgumentList.Add(arg);
            using var child = Process.Start(start) ?? throw new IOException("Kit launch failed");
            await child.WaitForExitAsync();
            Require(child.ExitCode == 0 && Build(Live,"F5.Updater") == To, "Replacement not confirmed");
            Console.WriteLine("Updater replacement confirmed");
        } finally { Directory.Delete(temp,true); }
    }
    static async Task<int> Main(string[] args) {
        if (args is ["--self-test"]) { SelfTest(); return 0; }
        if (args is not (["--check"] or ["--apply"])) { Console.Error.WriteLine("Use --check, --apply or --self-test"); return 2; }
        try { await Run(args[0] == "--apply"); return 0; }
        catch (InvalidOperationException e) { Console.Error.WriteLine(e.Message); return 1; }
        catch (Exception e) { Console.Error.WriteLine(e.GetType().Name); return 1; }
    }
}
