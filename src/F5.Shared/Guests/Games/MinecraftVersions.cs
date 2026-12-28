using System.Text.Json;

namespace F5.Shared;

/// <summary>Собирает только идентификаторы локальных версий Minecraft Java. Аккаунты, настройки лаунчера и миры не читаются.</summary>
public static class MinecraftVersions
{
    const int Limit = 64;

    /// <summary>Проверяет доступные версии в каталоге текущего пользователя, включая загрузчики с родительским JAR.</summary>
    public static string[] Installed()
    {
        try
        {
            var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            var root = TLauncherDirectories.Resolve(roaming, ".minecraft");
            return root == null ? [] : Discover(Path.Combine(root, "versions"));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException)
        {
            return [];
        }
    }

    /// <summary>Ограничивает список при приёме снимка от станции. Имя версии не является командой или адресом.</summary>
    public static string[] Normalize(IEnumerable<string>? versions) =>
        (versions ?? []).Where(GuestGamePresets.ValidMinecraftVersion)
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(Limit).ToArray();

    static bool Plain(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0;

    /// <summary>Сверяет полный ID профиля или конечный ID его локальной цепочки inheritsFrom. Состав модов не проверяет.</summary>
    public static bool MatchesWorld(string profile, string? reported)
    {
        if (!GuestGamePresets.ValidMinecraftVersion(profile) || !GuestGamePresets.ValidMinecraftVersion(reported)) return false;
        if (string.Equals(profile, reported, StringComparison.OrdinalIgnoreCase)) return true;
        try
        {
            using var pins = new TLauncherDirectories();
            var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            var game = pins.Open(roaming, ".minecraft");
            return game != null && Available(Path.Combine(game, "versions"), profile, expectedBase: reported);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or
            System.Security.SecurityException or ArgumentException)
        {
            return false;
        }
    }

    static bool Available(string root, string id, int depth = 0, string? expectedBase = null)
    {
        if (depth > 3 || !GuestGamePresets.ValidMinecraftVersion(id)) return false;
        try
        {
            if (depth == 0 && expectedBase != null && !Plain(root)) return false;
            var folder = Path.Combine(root, id);
            var json = Path.Combine(folder, id + ".json");
            if (!Plain(folder) || !Plain(json)) return false;
            using var stream = File.OpenRead(json);
            if (stream.Length is <= 0 or > 1024 * 1024) return false;
            using var doc = JsonDocument.Parse(stream, new() { MaxDepth = 32, AllowDuplicateProperties = false });
            var value = doc.RootElement;
            if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty("id", out var name) ||
                name.ValueKind != JsonValueKind.String || name.GetString() != id) return false;
            var jar = Path.Combine(folder, id + ".jar");
            var hasJar = File.Exists(jar);
            if (hasJar && (!Plain(jar) || new FileInfo(jar).Length == 0)) return false;
            if (hasJar && expectedBase == null) return true;
            if (value.TryGetProperty("inheritsFrom", out var parent))
                return parent.ValueKind == JsonValueKind.String && Available(root, parent.GetString()!, depth + 1, expectedBase);
            return hasJar && string.Equals(id, expectedBase, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            return false;
        }
    }

    static string[] Discover(string root)
    {
        if (!Directory.Exists(root) || !Plain(root)) return [];
        return Normalize(Directory.EnumerateDirectories(root).Take(512)
            .Select(dir => Path.GetFileName(dir)).Where(id => Available(root, id))
            .OrderDescending(StringComparer.OrdinalIgnoreCase));
    }

    internal static void SelfTest()
    {
        var root = Directory.CreateTempSubdirectory("f5-versions-").FullName;
        try
        {
            void Write(string id, string manifest)
            {
                var dir = Directory.CreateDirectory(Path.Combine(root, id));
                File.WriteAllText(Path.Combine(dir.FullName, id + ".json"), manifest);
            }
            Write("1.21", """{"id":"1.21"}""");
            File.WriteAllBytes(Path.Combine(root, "1.21", "1.21.jar"), [1]);
            Write("Fabric-1.21", """{"id":"Fabric-1.21","inheritsFrom":"1.21"}""");
            Write("loop", """{"id":"loop","inheritsFrom":"loop"}""");
            Write("bad", """{"id":"bad","inheritsFrom":"../1.21"}""");
            Write("missing", """{"id":"missing"}""");
            Write("broken", "{");
            if (!Discover(root).SequenceEqual(["Fabric-1.21", "1.21"]) ||
                Normalize(["1.21", "1.21", "--bad", "../x"]).Length != 1)
                throw new InvalidOperationException("Minecraft version discovery failed");

            Write("pack", """{"id":"pack","inheritsFrom":"Fabric-1.21"}""");
            File.WriteAllBytes(Path.Combine(root, "pack", "pack.jar"), [1]);
            Write("extra", """{"id":"extra","inheritsFrom":"pack"}""");
            Write("deep", """{"id":"deep","inheritsFrom":"extra"}""");
            Write("wrong", """{"id":"different","inheritsFrom":"1.21"}""");
            Write("duplicate", """{"id":"duplicate","inheritsFrom":"missing","inheritsFrom":"1.21"}""");
            Write("oversize", """{"id":"oversize","inheritsFrom":"1.21"}""" + new string(' ', 1024 * 1024));
            bool MatchesBase(string profile, string version = "1.21") => Available(root, profile, expectedBase: version);
            if (!MatchesWorld("Fabric-1.21", "Fabric-1.21") || MatchesWorld("../x", "../x") ||
                !MatchesBase("Fabric-1.21") || !MatchesBase("pack") || !MatchesBase("extra") ||
                MatchesBase("pack", "Fabric-1.21") || MatchesBase("Fabric-1.21", "1.21.1") ||
                new[] { "loop", "bad", "missing", "broken", "deep", "wrong", "duplicate", "oversize" }.Any(id => MatchesBase(id)))
                throw new InvalidOperationException("Minecraft profile inheritance mismatch");
            File.Delete(Path.Combine(root, "1.21", "1.21.jar"));
            if (MatchesBase("pack")) throw new InvalidOperationException("Missing base JAR accepted");
        }
        finally { Directory.Delete(root, true); }
    }
}
