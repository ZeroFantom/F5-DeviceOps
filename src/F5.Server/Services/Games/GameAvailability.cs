using F5.Shared;
using static F5.Shared.DeviceOpsDefaults;

/// <summary>Оценивает готовность станции к обновлению игры или лаунчера на основе последней инвентаризации.</summary>
internal sealed class GameAvailability(
    Store store,
    ClubCompatibilityPolicy compatibilityPolicy,
    ClubAnalytics analytics,
    Releases releases,
    SoftwareStore software)
{
    /// <summary>Определяет подтверждённое окно обслуживания станции.</summary>
    internal string? GameWindow(string id)
    {
        try
        {
            if (!store.PcServiceOnline(id))
                return null;
            var now = DateTimeOffset.UtcNow;
            var policy = compatibilityPolicy.Read(id);
            // Explicit legacy approvals remain valid. Current agents report desktop access independently of recent input.
            var approval = policy.Policy.Mode == "ordinary" && policy.Maintenance is { } window &&
                window.Until > now ? window.Id : null;
            return analytics.RecoveryWindow(id, now, approval);
        }
        catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or InvalidDataException or
            System.Text.Json.JsonException)
        {
            return null;
        }
    }

    /// <summary>Отклоняет устаревшие снимки и показания часов за пределами допуска.</summary>
    PcSoftware? FreshSample(string id, DateTimeOffset now)
    {
        var sample = software.ReadSample(id);
        return sample == null || sample.At > now + Server.ClockTolerance ||
            now - sample.At > Server.SoftwareFreshness ? null : sample;
    }

    /// <summary>Проверяет назначение пилотной станции и однозначность найденной игры.</summary>
    internal bool AllowUpdate(string id, string kind)
    {
        try
        {
            if (!string.Equals(Environment.GetEnvironmentVariable(F5.Shared.DeviceOpsDefaults.Variables.TargetGameUpdatePilotStation), id, StringComparison.Ordinal) || releases.Target(id)?.State == "applying")
                return false;
            var now = DateTimeOffset.UtcNow;
            var sample = FreshSample(id, now);
            if (sample == null)
                return false;
            var key = GameRecovery.UpdateGame(kind);
            if (key == null)
                return false;
            var game = GameDiagnostics.VersionEvidence(key, sample, now);
            return game != null && game.ProductId == GameRecovery.UpdateAppId(kind) && sample.Games.Count(x =>
                x.Launcher == "Steam" && x.ProductId == game.ProductId) == 1;
        }
        catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or InvalidDataException or
            System.Text.Json.JsonException)
        {
            return false;
        }
    }

    /// <summary>Проверяет окно, версию и происхождение клиента лаунчера.</summary>
    internal bool AllowLauncher(string id, string kind)
    {
        try
        {
            if (!string.Equals(Environment.GetEnvironmentVariable(F5.Shared.DeviceOpsDefaults.Variables.LauncherClientPilotStation), id, StringComparison.Ordinal) || GameWindow(id) == null || store.GameReviewPending(id) || releases.Target(id)?.State == "applying")
                return false;
            var product = LauncherWorkflow.FromKind(kind);
            if (product == null)
                return false;
            var sample = FreshSample(id, DateTimeOffset.UtcNow);
            if (sample == null)
                return false;
            var client = (sample.Launchers ?? []).Concat(sample.AdditionalLaunchers ?? []).SingleOrDefault(x =>
                x.Key == product.Key);
            return client != null && LauncherLocation.Candidate(client) && (product.Key != "steam" ||
                client.Evidence == "Steam client manifest");
        }
        catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or InvalidDataException or
            System.Text.Json.JsonException)
        {
            return false;
        }
    }
}
