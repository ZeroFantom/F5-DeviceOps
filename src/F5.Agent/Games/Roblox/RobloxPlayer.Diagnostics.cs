using System.Net;
using System.Text.Json;
using F5.Shared;

namespace F5.AgentInternal.Automation;

internal static partial class Program
{
    internal static partial class RobloxPlayer
    {
        static bool VersionFolder(string? name) => name is { Length: 24 } &&
            name.StartsWith("version-", StringComparison.OrdinalIgnoreCase) && name.AsSpan(8).IndexOfAnyExcept("0123456789abcdefABCDEF") < 0;

        /// <summary>С сервера издателя берутся только идентификатор каталога и числовая версия Windows Player.</summary>
        static Release? ParseRelease(byte[] body)
        {
            using var doc = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 4 });
            var data = doc.RootElement;
            if (data.ValueKind != JsonValueKind.Object ||
                !data.TryGetProperty("clientVersionUpload", out var folder) || folder.ValueKind != JsonValueKind.String ||
                !VersionFolder(folder.GetString()) || !data.TryGetProperty("version", out var build) ||
                build.ValueKind != JsonValueKind.String || !Version.TryParse(build.GetString(), out var version) ||
                version.ToString() != build.GetString() || version.Revision <= 0) return null;
            return new(folder.GetString()!, version);
        }

        /// <summary>Не блокирует запуск проверенной локальной копии при отказе сайта версий или DNS.</summary>
        static async Task<Release?> LatestRelease(CancellationToken token)
        {
            try
            {
                using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
                {
                    MaxResponseContentBufferSize = 8192, Timeout = TimeSpan.FromSeconds(7)
                };
                using var response = await http.GetAsync(ReleaseUrl, token);
                return response.StatusCode == HttpStatusCode.OK
                    ? ParseRelease(await response.Content.ReadAsByteArrayAsync(token)) : null;
            }
            catch (Exception e) when (e is HttpRequestException or JsonException or IOException or
                OperationCanceledException && !token.IsCancellationRequested) { return null; }
        }

        /// <summary>Диагностика локальных переопределений. Наружу передаётся только факт совпадения домена.</summary>
        static bool MapsRoblox(string line)
        {
            var fields = line.Split('#', 2)[0].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length < 2 || !IPAddress.TryParse(fields[0], out _)) return false;
            foreach (var token in fields.Skip(1))
            {
                string host = token.TrimEnd('.');
                if (host.Equals("roblox.com", StringComparison.OrdinalIgnoreCase) ||
                    host.EndsWith(".roblox.com", StringComparison.OrdinalIgnoreCase) ||
                    host.Equals("rbxcdn.com", StringComparison.OrdinalIgnoreCase) ||
                    host.EndsWith(".rbxcdn.com", StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        static bool HostsOverride()
        {
            try
            {
                var path = Path.Combine(Environment.SystemDirectory, "drivers", "etc", "hosts");
                if (!SoftwareInventory.LocalPath(path, false)) return false;
                using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (file.Length > 2 * 1024 * 1024) return false;
                using var lines = new StreamReader(file);
                while (lines.ReadLine() is { } line)
                    if (MapsRoblox(line)) return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            return false;
        }
    }
}
