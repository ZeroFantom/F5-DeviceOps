using F5.Shared;
using R = F5.Shared.RobloxLaunch;

namespace F5.AgentInternal.Automation;

internal static partial class Program
{
    /// <summary>Одна команда может запустить установщик только один раз. Вход в Roblox всегда остаётся у игрока.</summary>
    internal static partial class RobloxPlayer
    {
        internal const string InstallerUrl = "https://setup.rbxcdn.com/RobloxPlayerInstaller.exe";
        const string ReleaseUrl = "https://clientsettingscdn.roblox.com/v2/client-version/WindowsPlayer";
        const string PlayerName = "RobloxPlayerBeta.exe";
        const string SetupName = "RobloxPlayerInstaller.exe";
        static readonly SemaphoreSlim Operation = new(1, 1);
        static readonly TimeSpan Budget = TimeSpan.FromSeconds(215);

        enum Presence { Absent, Pending, Window, Occupied }
        sealed record Client(string Path, Version Version);
        sealed record Release(string Folder, Version Version);
        sealed class Failure(string code) : Exception { internal string Code => code; }

        /// <summary>Граница Windows для воспроизводимой проверки переходов без запуска клиентского ПО в тестах.</summary>
        interface IDesktop
        {
            void Check();
            Task<Presence> Observe();
            Task<Release?> Latest();
            Client? Resolve(Release? release);
            Task<Presence> Launch(Client client);
            Task<Presence> Install();
            Client? OpenedClient(Release release);
        }

        internal static async Task<string> Run(Func<bool> current, CancellationToken stop)
        {
            if (!Operation.Wait(0)) return R.Busy;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
            timeout.CancelAfter(Budget);
            try
            {
                var desktop = new WindowsDesktop(current, timeout.Token);
                var mapped = HostsOverride();
                string code;
                try { code = await Execute(desktop); }
                catch (Failure e) { code = e.Code; }
                catch (OperationCanceledException) { code = !stop.IsCancellationRequested && timeout.IsCancellationRequested ? R.Timeout : R.Session; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
                {
                    code = R.Access;
                }
                return R.Report(code, mapped);
            }
            finally { Operation.Release(); }
        }

        /// <summary>Ни отсутствие ответа CDN, ни медленный запуск живого клиента не являются поводом для переустановки.</summary>
        static async Task<string> Execute(IDesktop desktop)
        {
            desktop.Check();
            var state = await desktop.Observe();
            if (state == Presence.Window) return R.Existing;
            if (state != Presence.Absent) return R.Busy;

            var release = await desktop.Latest();
            desktop.Check();
            string Confirm(string result)
            {
                if (release == null) return R.Local;
                var opened = desktop.OpenedClient(release);
                desktop.Check();
                return opened != null && opened.Version >= release.Version ? result : R.VersionMismatch;
            }
            var client = desktop.Resolve(release);
            if (client != null && (release == null || client.Version >= release.Version))
            {
                state = await desktop.Launch(client);
                if (state == Presence.Window) return Confirm(R.Opened);
                if (state != Presence.Absent) return R.Unconfirmed;
            }

            // Missing, damaged, older or exited before showing a usable window.
            desktop.Check();
            state = await desktop.Install();
            if (state == Presence.Window) return Confirm(R.Restored);
            if (state != Presence.Absent) return R.Unconfirmed;
            desktop.Check();
            client = desktop.Resolve(release);
            if (client == null || release != null && client.Version < release.Version) return R.Installer;
            return await desktop.Launch(client) == Presence.Window ? Confirm(R.Restored) : R.Unconfirmed;
        }
    }
}
