using F5.Shared;
using R = F5.Shared.RobloxLaunch;

namespace F5.AgentInternal.Automation;

internal static partial class Program
{
    internal static partial class RobloxPlayer
    {
        sealed class Fixture(params Presence[] launches) : IDesktop
        {
            internal static readonly Release Current = new("version-52ce6b53b208434f", new(0, 751, 0, 7511605));
            internal static readonly Client Ready = new(PlayerName, Current.Version);
            internal Presence Initial = Presence.Absent;
            internal Presence Setup = Presence.Absent;
            internal Release? Remote = Current;
            internal Client? Installed = Ready;
            internal Client? Recovered = Ready;
            internal Client? Opened = Ready;
            public Client? OpenedClient(Release release) => Opened;
            internal bool LoseSession;
            internal int Starts, Installs, Checks;
            public void Check()
            {
                if (++Checks > 1 && LoseSession) throw new Failure(R.Session);
            }
            public Task<Presence> Observe() => Task.FromResult(Initial);
            public Task<Release?> Latest() => Task.FromResult(Remote);
            public Client? Resolve(Release? release) => Installs == 0 ? Installed : Recovered;
            public Task<Presence> Launch(Client client) => Task.FromResult(launches[Starts++]);
            public Task<Presence> Install()
            {
                Installs++;
                return Task.FromResult(Setup);
            }
        }

        /// <summary>Сценарии без сети, реальных файлов, установки и процессов. Выполняются в тесте сценариев Windows.</summary>
        internal static void SelfTest()
        {
            static void Expect(Fixture machine, string result, int starts, int installs)
            {
                string outcome;
                try { outcome = Execute(machine).GetAwaiter().GetResult(); }
                catch (Failure e) { outcome = e.Code; }
                if (outcome != result || machine.Starts != starts || machine.Installs != installs)
                    throw new Exception($"Roblox expected {result} ({starts}/{installs}), got {outcome} ({machine.Starts}/{machine.Installs})");
            }
            Expect(new() { Initial = Presence.Window }, R.Existing, 0, 0);
            Expect(new() { Initial = Presence.Occupied }, R.Busy, 0, 0);
            Expect(new() { LoseSession = true }, R.Session, 0, 0);
            Expect(new(Presence.Window), R.Opened, 1, 0);
            Expect(new(Presence.Window) { Remote = null }, R.Local, 1, 0);
            Expect(new(Presence.Pending), R.Unconfirmed, 1, 0);
            Expect(new() { Installed = null, Setup = Presence.Window }, R.Restored, 0, 1);
            var previous = new Client(PlayerName, new Version(0, 700, 0, 1));
            Expect(new() { Installed = previous, Setup = Presence.Window, Opened = previous }, R.VersionMismatch, 0, 1);
            Expect(new(Presence.Window) { Opened = null }, R.VersionMismatch, 1, 0);
            Expect(new() { Installed = null, Recovered = null }, R.Installer, 0, 1);
            Expect(new(Presence.Window) { Installed = previous }, R.Restored, 1, 1);
            Expect(new(Presence.Absent, Presence.Window), R.Restored, 2, 1);
            Expect(new(Presence.Absent, Presence.Absent), R.Unconfirmed, 2, 1);
            if (ParseRelease("""{"version":"0.751.0.7511605","clientVersionUpload":"version-52ce6b53b208434f"}"""u8.ToArray()) != Fixture.Current ||
                ParseRelease("""{"version":"0.751.0.7511605","clientVersionUpload":"version-../evil.exe"}"""u8.ToArray()) != null ||
                VersionFolder("version-1234") || ParseVersion("0, 751, 0, 7511605") != Fixture.Current.Version ||
                !PlayerIdentity(PlayerName, null) || PlayerIdentity("RobloxStudioBeta.exe", "Roblox Studio") ||
                PlayerIdentity("Roblox.exe", "Roblox") || !Official(R.Command, new(InstallerUrl)) ||
                Official(R.Command, new(InstallerUrl + "?source=x")) ||
                Official(R.Command, new("https://setup.rbxcdn.com/RobloxStudioInstaller.exe")) ||
                Official(R.Command, new("https://setup.rbxcdn.com.example.com/RobloxPlayerInstaller.exe")) ||
                !MapsRoblox("::1 localhost WWW.ROBLOX.COM. # comment") || !MapsRoblox("0.0.0.0 setup.rbxcdn.com") ||
                MapsRoblox("# 127.0.0.1 roblox.com") || MapsRoblox("127.0.0.1 notroblox.com roblox.com.invalid # roblox.com"))
                throw new Exception("Roblox version, identity or host boundary");
            try { Select([Fixture.Ready, Fixture.Ready with { Path = "other" }], null); }
            catch (Failure e) when (e.Code == R.Ambiguous) { return; }
            throw new Exception("An ambiguous player directory must not launch");
        }
    }
}
