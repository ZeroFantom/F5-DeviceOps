using Avalonia.Threading;
using F5.Shared;
using Id = F5.Shared.DeviceOpsDefaults.Commands;

namespace F5.AgentInternal;

internal sealed partial class GuestExperience
{
    /// <summary>Диагностика сама занимает очередь действий. Профиль проверяем независимо от очереди, режима администратора и ИИ.</summary>
    internal char GuestCheck => !GuestLeaseAvailable ? '2' : GuestSignedIn ? '1' : '0';
    internal char HostCheck => viceLinkRoom?.Active != true ? '0' : viceLinkRoom.RecentlyListed ? '1' : '2';
}

internal sealed partial class LocalWindow
{
    /// <summary>Только чтение в подтверждённом сеансе. В IPC уходят фиксированные признаки без путей и данных гостя.</summary>
    async Task<string> CheckApplication(string kind, Func<bool> guard, CancellationToken stop)
    {
        if (!guard() || !GuestUiAutomation.GuestDesktop()) return "declined";
        if (kind == Id.AppCheckTlauncher)
        {
            var result = Automation.Program.TLauncherStarterStatus();
            return guard() ? result : "declined";
        }
        if (kind is not (Id.AppCheckGta6 or Id.AppCheckGtaSession)) return "declined";
        var station = await Dispatcher.UIThread.InvokeAsync(() => cfg);
        char files = '2', package = '2', lan = '2';
        if (kind == Id.AppCheckGta6)
        {
            try
            {
                var installs = LocalGameFiles.Find();
                files = installs is [{ Game: not null }] ? '1' : '0';
                if (files == '1')
                {
                    var root = ViceLinkPackage.Root(installs[0]);
                    if (!LocalGameCache.LocalDirectory(root)) package = '0';
                    else { ViceLinkPackage.Verify(root); package = '1'; }
                }
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { }
            if (station != null)
            {
                try { lan = (await ReadGtaLanPolicy(station, stop))?.ViceLink switch { true => '1', false => '0', _ => '2' }; }
                catch (Exception e) when (!stop.IsCancellationRequested &&
                    e is IOException or HttpRequestException or TaskCanceledException or System.Text.Json.JsonException) { }
            }
        }
        if (!guard() || !GuestUiAutomation.GuestDesktop()) return "declined";
        char lease = 'u';
        try { lease = GtaSaveSlots.IsLocked(VodkaProfile.DataDirectory()) switch { true => 'b', false => 'f', _ => 'u' }; }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { }
        var state = "unknown";
        try { state = LocalGameLaunch.AlreadyRunning("vodka") || LocalGameLaunch.AlreadyRunning("vodka-launcher") ? "external" : "idle"; }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        return await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (cfg != station || stop.IsCancellationRequested || !RemoteReady) return "declined";
            var phase = GuestGtaLaunch.SessionCode((GtaSessionPhase)Volatile.Read(ref gtaSession)) ?? state;
            return kind == Id.AppCheckGtaSession ? $"exit.{phase}.{lease}" :
                $"gta.{phase}.{lease}{files}{package}{lan}{guest.GuestCheck}{guest.HostCheck}";
        });
    }
}
