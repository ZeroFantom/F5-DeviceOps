using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using F5.Shared;

namespace F5.AgentInternal.Automation;

/// <summary>Обслуживает только подписанный прямой EXE TLauncher. Не исполняет установщики и не изменяет JAR, аккаунты или миры.</summary>
internal sealed record TLauncherRelease(Version Version, string Digest)
{
    const string Direct = "https://tlauncher.org/exe";
    const string ReviewedPackage = "starter-core-1.269-v8-native.exe";
    const string ReviewedSha256 = "C053B982E7ED3AB28EDDCC1C74F418BDEA7425E1462535A319FDE6B2F73197B2";
    const int MinimumBytes = 65536, MaxBytes = 192 * 1024 * 1024;
    static readonly Version MinimumRelease = new(1, 268, 0, 0);

    // /exe is the vendor portable bootstrapper. /installer, mirrors, beta and arbitrary URLs are forbidden.
    static string? Package(Uri? url)
    {
        if (url is not { IsAbsoluteUri: true, Scheme: "https", IsDefaultPort: true, UserInfo.Length: 0, Fragment.Length: 0 } ||
            url.AbsolutePath != "/f.php" || !Regex.IsMatch(url.IdnHost, @"\Adl[1-9][0-9]?\.tlauncher\.org\z")) return null;
        var query = Regex.Match(url.Query, @"\A\?f=files(?:%2[Ff]|/)(starter-core-[0-9]{1,3}\.[0-9]{1,6}-v[0-9]{1,3}-native\.exe)\z");
        return query.Success ? query.Groups[1].Value : null;
    }

    /// <summary>Проверяет подпись Windows под блокировкой чтения и использует фактическую версию файла, без вывода по имени загрузки.</summary>
    internal static TLauncherRelease? Inspect(string path)
    {
        if (!SoftwareInventory.LocalPath(path, false)) return null;
        using var locked = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (locked.Length is < MinimumBytes or > MaxBytes || !ManagedClientIdentity.Signed(path, "tlauncher")) return null;
        var info = FileVersionInfo.GetVersionInfo(path);
        if (info.OriginalFilename != "TLauncher.exe" || info.ProductName != "TLauncher" ||
            info.FileMajorPart <= 0 || info.FileVersion != info.ProductVersion) return null;
        var version = new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart, info.FilePrivatePart);
        if (info.FileVersion != version.ToString()) return null;
        return new(version, Convert.ToHexString(SHA256.HashData(locked)));
    }

    static string Decide(TLauncherRelease? current, TLauncherRelease offered, bool repair)
    {
        if (offered.Version < MinimumRelease) return "tl-invalid";
        if (current == null) return repair ? "tl-restored" : "missing";
        if (current == offered) return repair ? "tl-ready" : "tl-current";
        if (current.Version > offered.Version) return "tl-downgrade";
        if (repair) return "tl-restored";
        return current.Version == offered.Version ? "tl-unknown" : "tl-updated";
    }

    /// <summary>Проверяет, что при загрузке не сменились гость и локальная копия. Повторно проверяет EXE после атомарной замены.</summary>
    internal static async Task<(string Code, TLauncherRelease? Release)> Maintain(string path, TLauncherRelease? before,
        bool repair, bool automatic, Func<bool> allowed, Func<bool> busy, CancellationToken stop)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(TimeSpan.FromSeconds(automatic ? 40 : 150));
        var staging = Path.Combine(Path.GetDirectoryName(path)!, $".f5-tlauncher-{Guid.NewGuid():N}.exe");
        var wrote = false;
        try
        {
            using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
                { Timeout = Timeout.InfiniteTimeSpan };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("F5-DeviceOps/" + ReleaseVersion.Current);
            if (!allowed()) return ("declined", null);
            using var redirect = await http.GetAsync(Direct, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            var url = redirect.Headers.Location;
            if ((int)redirect.StatusCode is not (301 or 302 or 303 or 307 or 308) || Package(url) is not { } package)
                return ("tl-network", null);
            // Fast path for the exact previously audited digest. A CDN filename alone is never a version.
            if (package == ReviewedPackage && before?.Digest == ReviewedSha256 && !repair)
                return ("tl-current", before);
            if (!allowed()) return ("declined", null);
            using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (response.StatusCode != HttpStatusCode.OK ||
                response.Content.Headers.ContentLength is not (>= MinimumBytes and <= MaxBytes))
                return ("tl-network", null);
            await using (var dest = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                wrote = true;
                await using var input = await response.Content.ReadAsStreamAsync(timeout.Token);
                if (!await CopyExecutable(input, dest, response.Content.Headers.ContentLength.Value, allowed, timeout.Token))
                    return ("tl-network", null);
            }
            if (!allowed()) return ("declined", null);
            var offered = Inspect(staging);
            if (offered == null || package == ReviewedPackage && offered.Digest != ReviewedSha256) return ("tl-invalid", null);
            var code = Decide(before, offered, repair || automatic && before == null);
            if (code is "tl-ready" or "tl-current") return (code, before);
            if (code is not ("tl-updated" or "tl-restored")) return (code, null);
            if (before != null && Inspect(path) != before) return ("tl-invalid", null);
            if (!allowed()) return ("declined", null);
            if (busy()) return ("busy", null);
            Install(staging, path, before != null, () => Inspect(path) == offered);
            return (code, offered);
        }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested) { return ("tl-network", null); }
        catch (HttpRequestException) { return ("tl-network", null); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return ("tl-storage", null);
        }
        finally
        {
            if (wrote) RemoveTemp(staging);
        }
    }

    static async Task<bool> CopyExecutable(Stream source, Stream destination, long size, Func<bool> allowed, CancellationToken stop)
    {
        var buffer = new byte[128 * 1024];
        long total = 0, checkedAt = Environment.TickCount64;
        while (true)
        {
            int read = await source.ReadAsync(buffer, stop);
            if (read == 0) return total == size;
            if ((total += read) > size || total > MaxBytes) return false;
            if (Environment.TickCount64 - checkedAt > 1000)
            {
                if (!allowed()) throw new OperationCanceledException();
                checkedAt = Environment.TickCount64;
            }
            await destination.WriteAsync(buffer.AsMemory(0, read), stop);
        }
    }

    // The verified parent is pinned by the caller. Never overwrite an unexpected file on first install.
    static void Install(string staging, string target, bool replacing, Func<bool> verified)
    {
        var backup = staging + ".bak";
        if (replacing) File.Replace(staging, target, backup);
        else File.Move(staging, target, overwrite: false);
        try
        {
            if (!verified()) throw new InvalidDataException("Проверка установленного пускателя не пройдена.");
        }
        catch
        {
            if (replacing) File.Replace(backup, target, null);
            else File.Move(target, staging, overwrite: false);
            throw;
        }
        if (replacing) RemoveTemp(backup);
    }

    static void RemoveTemp(string file)
    {
        try { File.Delete(file); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    internal static void SelfTest()
    {
        var installed = new TLauncherRelease(MinimumRelease, ReviewedSha256);
        var newer = new TLauncherRelease(new(1, 269, 0, 0), new string('A', 64));
        var cdn = "https://dl1.tlauncher.org/f.php?f=files%2F" + ReviewedPackage;
        if (Package(new(cdn)) != ReviewedPackage ||
            new[] { Direct, cdn.Replace("https:", "http:"), cdn.Replace(".org/", ".org.example.org/"),
                cdn.Replace("dl1", "user@dl1"), cdn.Replace("native", "beta"), cdn + "&extra=1",
                cdn.Replace("starter-core", "TLauncher-Installer") }.Any(url => Package(new(url)) != null) ||
            Decide(installed, newer, false) != "tl-updated" || Decide(installed, installed, false) != "tl-current" ||
            Decide(newer, installed, true) != "tl-downgrade" || Decide(null, newer, true) != "tl-restored" ||
            Decide(null, newer, false) != "missing" || Decide(installed, installed with { Digest = newer.Digest }, false) != "tl-unknown")
            throw new Exception("TLauncher package, repair or version boundaries");
        var temp = Directory.CreateTempSubdirectory("F5-starter-");
        try
        {
            string target = Path.Combine(temp.FullName, "old"), staging = Path.Combine(temp.FullName, "new");
            File.WriteAllText(target, "before");
            File.WriteAllText(staging, "unverified");
            try { Install(staging, target, true, () => false); throw new Exception("Unexpected install"); }
            catch (InvalidDataException) { }
            if (File.ReadAllText(target) != "before") throw new Exception("TLauncher rollback");
            File.WriteAllText(staging, "after");
            Install(staging, target, true, () => File.ReadAllText(target) == "after");
            if (File.Exists(staging + ".bak")) throw new Exception("TLauncher backup cleanup");
        }
        finally { temp.Delete(true); }
    }
}
