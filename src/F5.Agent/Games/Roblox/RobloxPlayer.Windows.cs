using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using F5.Shared;
using R = F5.Shared.RobloxLaunch;

namespace F5.AgentInternal.Automation;

internal static partial class Program
{
    internal static partial class RobloxPlayer
    {
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);

        [DllImport("kernel32.dll")] static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern bool QueryFullProcessImageNameW(SafeProcessHandle process, uint flags, StringBuilder path, ref uint length);

        // Query the executable name with limited rights. No module enumeration or access to process memory.
        static string? Image(Process player)
        {
            const uint queryLimitedInformation = 0x1000;
            using var handle = OpenProcess(queryLimitedInformation, false, player.Id);
            var path = new StringBuilder(1024);
            var size = (uint)path.Capacity;
            return !handle.IsInvalid && QueryFullProcessImageNameW(handle, 0, path, ref size) && !player.HasExited
                ? path.ToString() : null;
        }

        /// <summary>Отслеживает именно окно Player в активном сеансе. Загрузка, запуск установщика и его код выхода не считаются успехом.</summary>
        sealed class WindowsDesktop(Func<bool> current, CancellationToken token) : IDesktop
        {
            readonly record struct Window(int Pid, long Started, IntPtr Handle, string Path);
            Window? confirmedWindow;

            /// <summary>Проверяет файл именно того окна, которое появилось после запуска, включая передачу от установщика.</summary>
            public Client? OpenedClient(Release release)
            {
                if (confirmedWindow is not { } window) return null;
                var client = ReadClient(window.Path, release);
                return Inspect().Key == window ? client : null;
            }

            public void Check()
            {
                token.ThrowIfCancellationRequested();
                if (!current() || !GuestUiAutomation.GuestDesktop()) throw new Failure(R.Session);
            }

            public Task<Release?> Latest() => LatestRelease(token);
            public Client? Resolve(Release? release) => FindClient(release, Check);

            static bool InstallerRunning()
            {
                var tasks = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(SetupName));
                try { return tasks.Any(p => !p.HasExited); }
                finally { foreach (var task in tasks) task.Dispose(); }
            }

            static (Presence State, Window? Key) Inspect()
            {
                var players = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(PlayerName));
                try
                {
                    if (players.Length == 0) return (Presence.Absent, null);
                    if (players.Length != 1) return (Presence.Occupied, null);
                    var p = players[0];
                    if (!FreeWindowPolicy.Allowed(p) || !GuestAppPilot.SameUser(p)) return (Presence.Occupied, null);
                    var hwnd = p.MainWindowHandle;
                    if (hwnd == IntPtr.Zero || !IsWindowVisible(hwnd)) return (Presence.Pending, null);
                    if (Image(p) is not { } path || !PlayerPath(path)) return (Presence.Occupied, null);
                    using var pin = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                    if (!ManagedClientIdentity.Signed(path, R.Command)) return (Presence.Occupied, null);
                    var metadata = FileVersionInfo.GetVersionInfo(path);
                    if (!PlayerIdentity(metadata.OriginalFilename, metadata.FileDescription)) return (Presence.Occupied, null);
                    if (GetWindowThreadProcessId(hwnd, out var owner) == 0 || owner != p.Id || !IsWindowVisible(hwnd) || p.HasExited)
                        return (Presence.Pending, null);
                    return (Presence.Window, new(p.Id, p.StartTime.ToUniversalTime().Ticks, hwnd, path));
                }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or
                    UnauthorizedAccessException or IOException) { return (Presence.Occupied, null); }
                finally { foreach (var p in players) p.Dispose(); }
            }

            public async Task<Presence> Observe()
            {
                Check();
                confirmedWindow = null;
                var (state, window) = Inspect();
                if (window == null) return state == Presence.Absent && InstallerRunning() ? Presence.Occupied : state;
                await Task.Delay(1500, token);
                Check();
                var confirmed = Inspect().Key == window;
                Check();
                if (confirmed) confirmedWindow = window;
                return confirmed ? Presence.Window : Presence.Pending;
            }

            void RequireIdle()
            {
                Check();
                if (Inspect().State != Presence.Absent || InstallerRunning()) throw new Failure(R.Busy);
            }

            public async Task<Presence> Launch(Client client)
            {
                using var process = Start(client.Path, false, RequireIdle);
                var elapsed = Stopwatch.StartNew();
                while (elapsed.Elapsed < TimeSpan.FromSeconds(35))
                {
                    await Task.Delay(750, token);
                    var state = await Observe();
                    if (state == Presence.Window) return state;
                    // Account for an updater handing off to another Player process.
                    if (state == Presence.Absent && process.HasExited && elapsed.Elapsed >= TimeSpan.FromSeconds(9))
                        return Presence.Absent;
                }
                return Presence.Pending;
            }

            public async Task<Presence> Install()
            {
                RequireIdle();
                var temp = Path.GetTempPath();
                if (!SoftwareInventory.LocalPath(temp, true)) throw new Failure(R.Access);
                var folder = Directory.CreateTempSubdirectory("F5-Roblox-").FullName;
                var file = Path.Combine(folder, SetupName);
                try
                {
                    if (!SoftwareInventory.LocalPath(folder, true)) throw new Failure(R.Access);
                    try
                    {
                        using var download = CancellationTokenSource.CreateLinkedTokenSource(token);
                        download.CancelAfter(TimeSpan.FromSeconds(35));
                        await FetchInstaller(R.Command, file, () => { Check(); return true; }, download.Token);
                    }
                    catch (Exception e) when (!token.IsCancellationRequested &&
                        e is OperationCanceledException or HttpRequestException or InvalidDataException)
                    {
                        throw new Failure(R.Download);
                    }
                    using var installer = Start(file, true, RequireIdle);
                    return await WaitForInstaller(installer);
                }
                finally
                {
                    // Cleanup only our own download. An active bootstrapper may still hold it.
                    try
                    {
                        if (SoftwareInventory.LocalPath(file, false)) File.Delete(file);
                        if (SoftwareInventory.LocalPath(folder, true)) Directory.Delete(folder, recursive: false);
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                }
            }

            /// <summary>Проверяет автоматический запуск издателем и дожидается завершения возможной передачи другому установщику.</summary>
            async Task<Presence> WaitForInstaller(Process installer)
            {
                var elapsed = Stopwatch.StartNew();
                TimeSpan? idleSince = null;
                while (elapsed.Elapsed < TimeSpan.FromSeconds(110))
                {
                    await Task.Delay(900, token);
                    var state = await Observe();
                    if (state == Presence.Window) return state;
                    if (!installer.HasExited || state != Presence.Absent)
                    {
                        idleSince = null;
                        continue;
                    }
                    idleSince ??= elapsed.Elapsed;
                    if (elapsed.Elapsed - idleSince.Value < TimeSpan.FromSeconds(4)) continue;
                    if (installer.ExitCode != 0) throw new Failure(R.Installer);
                    return Presence.Absent;
                }
                throw new Failure(R.Timeout);
            }
        }
    }
}
