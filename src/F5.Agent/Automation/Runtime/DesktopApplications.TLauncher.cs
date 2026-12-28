using System.Diagnostics;
using System.Runtime.InteropServices;
using F5.Shared;
using Microsoft.Win32.SafeHandles;
using Id = F5.Shared.DeviceOpsDefaults.Commands;

namespace F5.AgentInternal.Automation;

internal static partial class Program
{
    static readonly SemaphoreSlim TLauncherOperation = new(1, 1);

    /// <summary>Диагностика не создаёт папки, не читает аккаунты и не запускает клиент.</summary>
    internal static string TLauncherStarterStatus()
    {
        if (!GuestUiAutomation.GuestDesktop()) return "starter-unconfirmed";
        try
        {
            using var pins = new TLauncherDirectories();
            var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            var app = pins.Open(roaming, ".tlauncher");
            var game = pins.Open(roaming, ".minecraft");
            var starter = StarterStatus(app, false);
            if (starter != "starter-ready") return starter;
            var (file, issue) = FindTLauncher(game);
            if (file == null) return issue == "missing" ? starter : "tlauncher-ambiguous";
            pins.PinClient(file);
            return TLauncherRelease.Inspect(file) is { } exe ? $"tl-checked:{exe.Version}" : "tl-invalid";
        }
        catch (UnauthorizedAccessException) { return "starter-access-denied"; }
        catch (Exception e) when (TLauncherFileIssue(e)) { return "starter-unconfirmed"; }
    }

    static bool TLauncherFileIssue(Exception e) => e is IOException or InvalidDataException or ArgumentException or
        System.Security.SecurityException or System.ComponentModel.Win32Exception or NotSupportedException;

    static string StarterStatus(string? app, bool repair)
    {
        if (app == null) return "starter-missing";
        if (!GuestUiAutomation.GuestDesktop()) return "starter-unconfirmed";
        var starter = Path.Combine(app, "starter");
        try
        {
            if (!SoftwareInventory.LocalPath(starter, true))
            {
                if (!MissingTLauncherPath(starter)) return "starter-unconfirmed";
                if (!repair) return "starter-missing";
                Directory.CreateDirectory(starter);
                if (!SoftwareInventory.LocalPath(starter, true)) return "starter-unconfirmed";
            }
            const uint listDirectory = 1, addFile = 2, addDirectory = 4, openExisting = 3;
            const uint directoryHandle = 0x02000000, openReparsePoint = 0x00200000;
            using var handle = OpenStarter(starter, listDirectory | addFile | addDirectory, FileShare.ReadWrite | FileShare.Delete,
                IntPtr.Zero, openExisting, directoryHandle | openReparsePoint, IntPtr.Zero);
            if (handle.IsInvalid) return StarterError(Marshal.GetLastWin32Error());
            return GuestUiAutomation.GuestDesktop() && SoftwareInventory.LocalPath(starter, true)
                ? "starter-ready" : "starter-unconfirmed";
        }
        catch (UnauthorizedAccessException) { return "starter-access-denied"; }
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    static extern SafeFileHandle OpenStarter(string path, uint access, FileShare share, IntPtr security, uint mode, uint flags, IntPtr template);

    static bool MissingTLauncherPath(string child)
    {
        try { _ = File.GetAttributes(child); return false; }
        catch (FileNotFoundException) { return true; }
        catch (DirectoryNotFoundException) { return true; }
    }

    static string StarterError(int code) => code switch
    {
        2 or 3 => "starter-missing",
        5 => "starter-access-denied",
        _ => "starter-unconfirmed"
    };

    static (string? Client, string? Issue) FindTLauncher(string? game)
    {
        var (known, state) = Locate("tlauncher");
        string? local = game == null ? null : Path.Combine(game, "TLauncher.exe");
        if (local != null && !SoftwareInventory.LocalPath(local, false))
        {
            if (!MissingTLauncherPath(local)) return (null, "starter-unconfirmed");
            local = null;
        }
        return TLauncherLocation(known, state.InstallDrive, local);
    }

    static (string? Client, string? Issue) TLauncherLocation(string? known, string? drive, string? local)
    {
        if (drive == "ambiguous" || known != null && local != null && !string.Equals(known, local, StringComparison.OrdinalIgnoreCase))
            return (null, "tlauncher-ambiguous");
        if (known != null) return (known, null);
        if (drive == "unknown" && local != null) return (local, null);
        return (null, drive == "unknown" ? "missing" : "tlauncher-ambiguous");
    }

    /// <summary>Запускает только подписанный пускатель. Команда ремонта и политика машины действуют без повышения прав пользователя.</summary>
    internal static async Task<string> RunTLauncher(string kind, Func<bool> guard, CancellationToken stop)
    {
        bool opening = kind == TLauncherMaintenance.Open;
        bool repair = kind == Id.AppRepairTlauncher;
        if ((!opening && !repair && kind != TLauncherMaintenance.Update) || !guard() || !GuestUiAutomation.GuestDesktop())
            return "declined";
        if (!await TLauncherOperation.WaitAsync(0, stop)) return "busy";
        bool session() => !stop.IsCancellationRequested && guard() && GuestUiAutomation.GuestDesktop();
        try
        {
            using var pins = new TLauncherDirectories();
            var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string? app = pins.Open(roaming, ".tlauncher");
            string? game = pins.Open(roaming, ".minecraft");
            var (file, issue) = FindTLauncher(game);
            bool automatic = opening && TLauncherDirectories.AutoUpdate;
            if (file == null)
            {
                if (issue != "missing" || game == null || !(repair || automatic)) return issue!;
                file = Path.Combine(game, "TLauncher.exe");
            }
            pins.PinClient(file);
            var before = MissingTLauncherPath(file) ? null : TLauncherRelease.Inspect(file);
            if (before == null && !MissingTLauncherPath(file)) return "tl-invalid";
            if (before == null && !repair && !automatic) return "missing";
            if (before != null)
            {
                CheckApp(session);
                app ??= pins.Open(roaming, ".tlauncher", true);
                var status = StarterStatus(app, true);
                if (status != "starter-ready") return status;
            }

            var launchCode = "tl-open";
            var verified = before;
            if (!opening || automatic)
            {
                bool permission() => session() && (!opening || TLauncherDirectories.AutoUpdate);
                bool busy() => Running(file) || Running("java") || Running("javaw");
                if (busy() && !opening) return "busy";
                if (!busy())
                {
                    var outcome = await TLauncherRelease.Maintain(file, before, repair, automatic, permission, busy, stop);
                    if (outcome.Release == null)
                    {
                        if (before == null || !opening || outcome.Code is not ("tl-network" or "tl-unknown" or "tl-downgrade"))
                            return outcome.Code;
                        launchCode = outcome.Code == "tl-network" ? "tl-offline" : "tl-local";
                    }
                    else
                    {
                        verified = outcome.Release;
                        CheckApp(session);
                        app ??= pins.Open(roaming, ".tlauncher", true);
                        var status = StarterStatus(app, true);
                        if (status != "starter-ready") return status;
                        if (!opening) return $"{outcome.Code}:{verified.Version}";
                        if (verified != before) launchCode = "tl-upgraded";
                    }
                }
            }

            if (!opening || verified == null) return "busy";
            CheckApp(session);
            using var pin = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (TLauncherRelease.Inspect(file) != verified || StarterStatus(app, false) != "starter-ready")
                return "tl-invalid";
            CheckApp(session);
            using var process = Process.Start(new ProcessStartInfo(file) { WorkingDirectory = Path.GetDirectoryName(file)!, UseShellExecute = false });
            return process == null ? "failed" : $"{launchCode}:{verified.Version}";
        }
        catch (UnauthorizedAccessException) { return "starter-access-denied"; }
        catch (Exception e) when (TLauncherFileIssue(e)) { return "starter-unconfirmed"; }
        finally { TLauncherOperation.Release(); }
    }

    static void TLauncherSelfTest()
    {
        const string wrapper = @"D:\TLauncher\TLauncher.exe";
        if (TLauncherLocation(wrapper, "D:", wrapper.ToLowerInvariant()).Client != wrapper ||
            TLauncherLocation(wrapper, "D:", @"C:\Games\TLauncher.exe").Issue != "tlauncher-ambiguous" ||
            TLauncherLocation(null, "ambiguous", wrapper).Client != null ||
            TLauncherLocation(null, "unknown", wrapper).Client != wrapper ||
            TLauncherLocation(null, "E:", wrapper).Client != null ||
            TLauncherLocation(null, "unknown", null).Issue != "missing" ||
            StarterError(5) != "starter-access-denied" || StarterError(3) != "starter-missing" ||
            StarterError(32) != "starter-unconfirmed" || InstallerUrl("tlauncher") != null)
            throw new Exception("TLauncher client ambiguity, guest access or installer exclusion");
        TLauncherRelease.SelfTest();
    }
}
