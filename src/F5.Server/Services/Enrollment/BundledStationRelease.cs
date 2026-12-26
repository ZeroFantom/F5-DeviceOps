using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using F5.Shared;

// Only the installer-owned archive can be signed with the Local installation's key.
sealed class BundledStationRelease(string data, Releases releases, Func<string?> configuredKey) : BackgroundService {
    const string Archive = "station-bundle.zip";
    readonly string version = ReleaseVersion.Current;
    readonly UpdaterSelfRelease updater = new(data);
    readonly UpdaterSelfRelease migration = new(data,migration:true);
    internal volatile string? LocalKey;
    internal volatile string? VerifiedKey;
    internal volatile string Status = "Ожидается проверка пакета";
    internal static bool Installed => LinuxServerPackage.Kit != null || OperatingSystem.IsWindows() &&
        Path.GetFullPath(AppContext.BaseDirectory).StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) &&
        File.Exists(Path.Combine(AppContext.BaseDirectory, Archive));

    protected override async Task ExecuteAsync(CancellationToken ct) {
        while (!ct.IsCancellationRequested) {
            try {
                var configured = configuredKey();
                if (Installed && OperatingSystem.IsWindows()) PrepareInstalled(configured, ct);
                else if (LinuxServerPackage.Kit != null) PrepareLinux(configured, ct);
                var effective = configured ?? LocalKey;
                if (effective != VerifiedKey || !releases.Exists(version)) VerifiedKey = null;
                if (effective != null && VerifiedKey == null && releases.ReadExecutableReference(version, effective, ct) != null)
                    VerifiedKey = effective;
                Status = VerifiedKey != null ? "Пакет проверен. Станции запрашивают его по HTTPS каждые 5 минут. Допуск проверяется отдельно для каждого ПК."
                    : effective != null ? "Опубликуйте комплект текущей версии с подписью настроенного ключа клуба."
                    : "Для автоматической публикации установите Server из комплекта Windows.";
            } catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception e) {
                VerifiedKey = null;
                Status = "Подготовка обновления не завершена (" + e.GetType().Name + "). Повтор через минуту.";
                Console.Error.WriteLine("Station release: " + e.Message);
            }
            await Task.Delay(TimeSpan.FromMinutes(1), ct);
        }
    }

    [SupportedOSPlatform("windows")]
    void PrepareInstalled(string? configured, CancellationToken ct) {
        if (LocalKey != null && releases.Exists(version) && updater.Ready(version, LocalKey) && migration.Ready(version,LocalKey)) return;
        var name = "F5-DeviceOps-Release-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(data).ToUpperInvariant())));
        var provider = CngProvider.MicrosoftSoftwareKeyStorageProvider;
        var exists = CngKey.Exists(name, provider);
        if (!exists && configured != null) return;
        using var key = exists ? CngKey.Open(name, provider) : CngKey.Create(CngAlgorithm.Rsa, name,
            new CngKeyCreationParameters { Provider = provider, ExportPolicy = CngExportPolicies.None,
                Parameters = { new CngProperty("Length", BitConverter.GetBytes(3072), CngPropertyOptions.None) } });
        using var rsa = new RSACng(key);
        Publish(rsa, configured, ct);
    }

    internal void PrepareLinux(string? configured, CancellationToken ct) {
        if (LinuxServerPackage.Kit == null) throw new InvalidOperationException("No verified Linux package");
        if (LocalKey != null && releases.Exists(version) && updater.Ready(version, LocalKey)) return;
        using var rsa = LinuxServer.SigningKey(data, configured == null);
        if (rsa != null) Publish(rsa, configured, ct);
    }

    void Publish(RSA rsa, string? configured, CancellationToken ct) {
        var pub = ReleaseTrust.PublicKey(rsa.ToXmlString(false));
        if (configured != null && configured != pub) return;
        if (!releases.Exists(version)) {
            var root = Path.Combine(data, "releases");
            var stage = Directory.CreateDirectory(Path.Combine(root, ".bundled-" + Guid.NewGuid().ToString("N"))).FullName;
            try {
                var source = Path.Combine(LinuxServerPackage.Kit ?? AppContext.BaseDirectory, Archive);
                for (string? p = source; p != null; p = Path.GetDirectoryName(p))
                    if (File.GetAttributes(p).HasFlag(FileAttributes.ReparsePoint)) throw new InvalidDataException("Linked installer package");
                using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (input.Length is <= 0 or > 1073741824) throw new InvalidDataException("Invalid installer package size");
                var archive = Path.Combine(stage, "bundle.zip");
                using (var output = File.Create(archive)) input.CopyTo(output);
                ct.ThrowIfCancellationRequested();
                input.Position = 0;
                var manifest = JsonSerializer.SerializeToUtf8Bytes(new { schema = 1, version, architecture = "win-x64", size = input.Length,
                    sha256 = Convert.ToHexString(SHA256.HashData(input)), components = new[] { "agent", "service" } });
                File.WriteAllBytes(Path.Combine(stage, "manifest.json"), manifest);
                File.WriteAllBytes(Path.Combine(stage, "manifest.sig"), rsa.SignData(manifest, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
                Directory.Move(stage, Path.Combine(root, version));
            } finally { if (Directory.Exists(stage)) Directory.Delete(stage, true); }
        }
        LocalKey = pub;
        // A separate self-update failure must not block Agent and Service delivery.
        // Never sign the fallback sibling tree accepted for manual deployment.
        try {
            var kit = LinuxServerPackage.Kit ?? Path.Combine(AppContext.BaseDirectory, "deployment-kit");
            if (Directory.Exists(kit) && RemoteDeployment.ClientKitReady()){
                updater.PublishInstalled(kit, rsa, ct);
                if(OperatingSystem.IsWindows())migration.PublishInstalled(kit,rsa,ct);
            }
        } catch (Exception e) when (e is not OperationCanceledException) {
            Console.Error.WriteLine("Updater self-release: " + e.Message);
        }
    }
}
