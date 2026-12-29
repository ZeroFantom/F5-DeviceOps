using F5.Shared;

internal static partial class AppDispatch
{
    /// <summary>Проверяет однократное назначение запроса, область квитанции и различие между стартом процесса и окном Player.</summary>
    internal static async Task RobloxSelfTest()
    {
        const string kind = RobloxLaunch.Command;
        var id = Guid.NewGuid().ToString("N");
        if (!DesktopApps.Valid(kind) || DesktopApps.Valid("app-refresh-roblox") || DesktopApps.Valid("app-site-roblox") ||
            DesktopApps.Kinds.Count(k => k == kind) != 1 || DesktopApps.OpenOnly(kind) || DesktopApps.Product(kind) != null ||
            MaintenanceCommandCatalog.Find(kind) is not { Confirmation: "installation", Argument: "none", Route: "batch" } ||
            MaintenanceCommandCatalog.Valid(kind, "roblox://") ||
            DesktopApps.Allowed(new(id, kind, DateTimeOffset.UtcNow, Origin: "guest")) ||
            RobloxLaunch.Result(kind, "opened") != null || RobloxLaunch.Result("app-open-steam", RobloxLaunch.Opened) != null ||
            RobloxLaunch.Result(kind, "rbx-open:hosts:hosts") != null)
            throw new Exception("Roblox command boundary");
        var request = RequestOpen(id, TimeSpan.FromSeconds(4), check: kind);
        if (Observe(false, null, "shell", agent: (2, 1)) != null || Observe(true, null, agent: (2, 1)) != id)
            throw new Exception("Roblox requires an ordinary interactive desktop");
        Observe(true, new(id, "opened"), agent: (2, 1));
        Observe(true, new(id, RobloxLaunch.Opened), agent: (2, 2));
        if (request.IsCompleted) throw new Exception("Wrong Roblox receipt or different agent");
        var report = RobloxLaunch.Report(RobloxLaunch.Restored, true);
        Observe(false, new(id, report), agent: (2, 1));
        if (RobloxLaunch.Result(kind, await request) is not { Success: true } ok || !ok.Text.Contains("hosts") ||
            RobloxLaunch.Result(kind, RobloxLaunch.Unconfirmed) is not { Success: false })
            throw new Exception("Roblox window receipt");
    }
}
