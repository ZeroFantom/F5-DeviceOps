using System.Security.Cryptography;
using System.Text.Json;

/// <summary>Локальная квитанция завершения обязательной настройки сервера.
/// Не содержит паролей, ключей, токенов или одноразовых кодов.
/// Источники подтверждений обязаны проверяться сервером до вызова Complete.</summary>
internal sealed class ServerInitialization
{
    const string FileName = "server-initialization.json";
    const int MaxBytes = 8192;
    readonly string path;
    readonly object gate = new();
    internal sealed record Receipt(
        int Schema,
        string Club,
        string OwnerId,
        long BotId,
        long TelegramId,
        string TlsFingerprint,
        string SshFingerprint,
        string StorageRevision,
        DateTimeOffset CompletedUtc,
        string? PinRevision = null);
    // These are server-side results, never a request DTO. A receipt does not prove live dependency availability.
    internal sealed record Evidence(
        string Club,
        string OwnerId,
        long BotId,
        long TelegramId,
        string TlsFingerprint,
        string SshFingerprint,
        string StorageRevision,
        bool ClubConfirmed,
        bool TlsConfirmed,
        bool SshConfirmed,
        bool OwnerConfirmed,
        bool BotConfirmed,
        bool TelegramConfirmed,
        bool StorageConfirmed,
        string? PinRevision = null,
        bool PinConfirmed = false);
    internal ServerInitialization(string dataDir)
    {
        path = Path.Combine(dataDir, FileName);
    }

    static bool TextValid(
        string? value,
        int max) => value is { Length: > 0 } && value.Length <= max && value.Trim() == value && !value.Any(char.IsControl);
    static bool HexFingerprint(string? value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);
    static bool TelegramNumber(long value) => value is> 0 and <= 4503599627370495;
    static bool Valid(
        Receipt? r) => r != null && (r.Schema == 1 || (r.Schema == 2 ||
            r.Schema == 3) && Guid.TryParseExact(r.PinRevision, "N", out _)) && TextValid(r.Club, 80) &&
            Guid.TryParseExact(r.OwnerId, "N", out _) && (r.Schema == 3 ? r.BotId == 0 &&
            r.TelegramId == 0 : TelegramNumber(r.BotId) && TelegramNumber(r.TelegramId)) &&
            HexFingerprint(r.TlsFingerprint) && HexFingerprint(r.SshFingerprint) && TextValid(r.StorageRevision, 128) &&
            r.CompletedUtc != default;
    internal Receipt? Read()
    {
        lock (gate)
            return ReadCore();
    }

    // Migration phase: legacy installations retain their existing policy until the mandatory wizard is available.
    // Once a receipt exists, only a personal owner session can mutate staff. The emergency key has no owner ID.
    internal bool CanManageStaff(string? actorId)
    {
        var owner = Read()?.OwnerId;
        return owner == null || string.Equals(owner, actorId, StringComparison.Ordinal);
    }

    internal bool IsOwner(string? id)
    {
        var owner = Read()?.OwnerId;
        return owner != null && string.Equals(owner, id, StringComparison.Ordinal);
    }

    internal bool RequiresManagedStaff => Read() != null;

    Receipt? ReadCore()
    {
        FileStream input;
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Linked initialization receipt");
            input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        }
        catch (FileNotFoundException)
        {
            return null;
        }

        using (input)
        {
            if (input.Length is < 1 or > MaxBytes)
                throw new InvalidDataException("Invalid initialization receipt size");
            using var doc = JsonDocument.Parse(input);
            if (doc.RootElement.ValueKind != JsonValueKind.Object || doc.RootElement.EnumerateObject().GroupBy(p =>
                p.Name, StringComparer.OrdinalIgnoreCase).Any(g => g.Count() != 1))
                throw new InvalidDataException("Invalid initialization receipt");
            var r = doc.RootElement.Deserialize<Receipt>();
            if (!Valid(r))
                throw new InvalidDataException("Invalid initialization receipt");
            return r;
        }
    }

    /// <summary>Фиксирует завершение ровно один раз после серверных проверок.</summary>
    internal Receipt Complete(Evidence evidence)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        lock (gate)
        {
            if (ReadCore() != null)
                throw new InvalidOperationException("Server initialization already completed");
            if (!(evidence.ClubConfirmed && evidence.TlsConfirmed && evidence.SshConfirmed && evidence.OwnerConfirmed &&
                evidence.StorageConfirmed && (evidence.BotId == 0 && evidence.TelegramId == 0 ? !evidence.BotConfirmed &&
                !evidence.TelegramConfirmed : evidence.BotConfirmed && evidence.TelegramConfirmed) && evidence.PinConfirmed))
                throw new InvalidOperationException("Mandatory initialization checks are incomplete");
            var r = new Receipt(
                evidence.BotId == 0 && evidence.TelegramId == 0 ? 3 : 2,
                evidence.Club,
                evidence.OwnerId,
                evidence.BotId,
                evidence.TelegramId,
                evidence.TlsFingerprint,
                evidence.SshFingerprint,
                evidence.StorageRevision,
                DateTimeOffset.UtcNow,
                evidence.PinRevision);
            if (!Valid(r))
                throw new InvalidDataException("Invalid initialization evidence");
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    JsonSerializer.Serialize(output, r);
                    output.Flush(true);
                }

                File.Move(temp, path, false);
                return ReadCore() ?? throw new IOException("Initialization receipt missing after publication");
            }
            finally
            {
                File.Delete(temp);
            }
        }
    }

    internal static void SelfTest()
    {
        var root = Path.Combine(Path.GetTempPath(), "f5-first-run-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var init = new ServerInitialization(root);
            var e = new Evidence(
                "CI",
                Guid.NewGuid().ToString("N"),
                123456,
                123457,
                new string ('A', 64),
                new string ('B', 64),
                "1",
                true,
                true,
                true,
                true,
                true,
                true,
                true,
                Guid.NewGuid().ToString("N"),
                true);
            if (init.Read() != null)
                throw new InvalidOperationException("Fresh installation not empty");
            foreach (var bad in new[]
            {
                e with
                {
                    ClubConfirmed = false
                },
                e with
                {
                    TlsConfirmed = false
                },
                e with
                {
                    SshConfirmed = false
                },
                e with
                {
                    OwnerConfirmed = false
                },
                e with
                {
                    BotConfirmed = false
                },
                e with
                {
                    TelegramConfirmed = false
                },
                e with
                {
                    StorageConfirmed = false
                },
                e with
                {
                    PinConfirmed = false
                }
            }

            )
            {
                bool refused = false;
                try
                {
                    init.Complete(bad);
                }
                catch (InvalidOperationException)
                {
                    refused = true;
                }

                if (!refused || init.Read() != null)
                    throw new InvalidOperationException("Incomplete initialization accepted");
            }

            bool invalid = false;
            try
            {
                init.Complete(e with { OwnerId = "invalid" });
            }
            catch (InvalidDataException)
            {
                invalid = true;
            }

            if (!invalid || init.Read() != null)
                throw new InvalidOperationException("Invalid initialization identity accepted");
            bool badPin = false;
            try
            {
                init.Complete(e with { PinRevision = null });
            }
            catch (InvalidDataException)
            {
                badPin = true;
            }

            if (!badPin || init.Read() != null)
                throw new InvalidOperationException("Missing club PIN revision accepted");
            var offlineRoot = Path.Combine(root, "offline");
            Directory.CreateDirectory(offlineRoot);
            var offline = new ServerInitialization(offlineRoot);
            var offlineReceipt = offline.Complete(e with { BotId = 0, TelegramId = 0, BotConfirmed = false,
                TelegramConfirmed = false });
            if (offlineReceipt.Schema != 3 || offline.Read() != offlineReceipt || !offline.IsOwner(e.OwnerId) ||
                offline.CanManageStaff(null))
                throw new Exception("Offline initialization failed or weakened owner policy");
            var r = init.Complete(e);
            var reopened = new ServerInitialization(root);
            if (reopened.Read() != r)
                throw new InvalidOperationException("Initialization receipt not persistent");
            if (!reopened.RequiresManagedStaff || !reopened.CanManageStaff(e.OwnerId) || !reopened.IsOwner(e.OwnerId) ||
                reopened.CanManageStaff(null) || reopened.CanManageStaff(Guid.NewGuid().ToString("N")) ||
                reopened.IsOwner(null))
                throw new InvalidOperationException("Owner staff policy failed");
            var snapshot = File.ReadAllBytes(Path.Combine(root, FileName));
            bool duplicate = false;
            try
            {
                reopened.Complete(e with { Club = "Other" });
            }
            catch (InvalidOperationException)
            {
                duplicate = true;
            }

            if (!duplicate || !File.ReadAllBytes(Path.Combine(root, FileName)).SequenceEqual(snapshot))
                throw new InvalidOperationException("Initialization receipt overwritten");
            File.WriteAllText(Path.Combine(root, FileName), "{}");
            bool corrupt = false;
            try
            {
                reopened.Read();
            }
            catch (InvalidDataException)
            {
                corrupt = true;
            }

            if (!corrupt)
                throw new InvalidOperationException("Corrupt initialization receipt accepted");
            Console.WriteLine("PASS: mandatory initialization evidence, persistent one-time receipt, invalid state rejection");
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}
