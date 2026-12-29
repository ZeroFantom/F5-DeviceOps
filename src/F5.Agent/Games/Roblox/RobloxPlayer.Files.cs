using System.Diagnostics;
using F5.Shared;
using R = F5.Shared.RobloxLaunch;

namespace F5.AgentInternal.Automation;

internal static partial class Program
{
    internal static partial class RobloxPlayer
    {
        static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;

        static IEnumerable<string> Locations() =>
            new[] { Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolder.ProgramFilesX86,
                Environment.SpecialFolder.ProgramFiles }
            .Select(folder => Environment.GetFolderPath(folder))
            .Where(folder => !string.IsNullOrWhiteSpace(folder))
            .Select(folder => Path.Combine(folder, "Roblox", "Versions"))
            .Distinct(Paths);

        /// <summary>Ограничивает поиск стандартными папками Player, исключая Studio, загруженные архивы, ссылки и произвольные пути.</summary>
        static bool PlayerPath(string path)
        {
            var directory = Path.GetDirectoryName(path);
            return directory != null && VersionFolder(Path.GetFileName(directory)) &&
                Paths.Equals(Path.GetFileName(path), PlayerName) &&
                Locations().Contains(Path.GetDirectoryName(directory), Paths) &&
                Paths.Equals(path, Path.GetFullPath(path)) && SoftwareInventory.LocalPath(path, false);
        }

        static bool PlayerIdentity(string? original, string? description) =>
            Paths.Equals(original, PlayerName) || Paths.Equals(description, "Roblox Game Client") ||
            Paths.Equals(description, "Roblox Player");

        // A Windows VS_FIXEDFILEINFO revision is only 16 bits. Use the vendor's full text instead.
        static Version? ParseVersion(string? text) =>
            Version.TryParse(text?.Replace(", ", ".").Replace(',', '.'), out var value) && value.Revision >= 0
                ? value : null;

        static Client? ReadClient(string path, Release? release)
        {
            if (!PlayerPath(path)) return null;
            using var pin = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (!ManagedClientIdentity.Signed(path, R.Command)) return null;
            var metadata = FileVersionInfo.GetVersionInfo(path);
            if (!PlayerIdentity(metadata.OriginalFilename, metadata.FileDescription)) return null;
            var version = ParseVersion(metadata.FileVersion) ?? ParseVersion(metadata.ProductVersion);
            // The exact signed deployment in the matching CDN folder can also use its published build number.
            if (release != null && Paths.Equals(Path.GetFileName(Path.GetDirectoryName(path)), release.Folder) &&
                (version == null || version.Major == release.Version.Major && version.Minor == release.Version.Minor &&
                    version.Build == release.Version.Build && version.Revision == (release.Version.Revision & 0xffff)))
                version = release.Version;
            return version == null ? null : new Client(path, version);
        }

        static Client? Select(IEnumerable<Client> candidates, Release? release)
        {
            var sorted = candidates.OrderByDescending(c => c.Version).ToArray();
            if (sorted.Length == 0) return null;
            var best = sorted.Where(c => c.Version == sorted[0].Version).ToArray();
            if (release != null && best.FirstOrDefault(c =>
                Paths.Equals(Path.GetFileName(Path.GetDirectoryName(c.Path)), release.Folder)) is { } exact) return exact;
            if (best.Length > 1) throw new Failure(R.Ambiguous);
            return best[0];
        }

        static Client? FindClient(Release? release, Action check)
        {
            List<Client> clients = [];
            foreach (var root in Locations())
            {
                if (!SoftwareInventory.LocalPath(root, true)) continue;
                int count = 0;
                foreach (var folder in Directory.EnumerateDirectories(root, "version-*"))
                {
                    if (++count > 32) throw new Failure(R.Ambiguous);
                    if (!VersionFolder(Path.GetFileName(folder))) continue;
                    check();
                    var path = Path.Combine(folder, PlayerName);
                    if (ReadClient(path, release) is { } client) clients.Add(client);
                }
            }
            return Select(clients, release);
        }

        /// <summary>Удерживает проверенный файл до запуска без оболочки, пользовательских аргументов или повышения прав.</summary>
        static Process Start(string path, bool installer, Action check)
        {
            if (installer ? !Paths.Equals(Path.GetFileName(path), SetupName) || !SoftwareInventory.LocalPath(path, false)
                          : !PlayerPath(path)) throw new Failure(R.Access);
            using var pin = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (!ManagedClientIdentity.Signed(path, R.Command)) throw new Failure(R.Signature);
            var info = FileVersionInfo.GetVersionInfo(path);
            if (installer ? !Paths.Equals(info.ProductName, "Roblox Bootstrapper") || !Paths.Equals(info.OriginalFilename, "Roblox.exe")
                          : !PlayerIdentity(info.OriginalFilename, info.FileDescription)) throw new Failure(R.Signature);
            var start = new ProcessStartInfo(path) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(path)! };
            if (!installer) start.ArgumentList.Add("-app");
            check();
            return Process.Start(start) ?? throw new Failure(installer ? R.Installer : R.Unconfirmed);
        }
    }
}
