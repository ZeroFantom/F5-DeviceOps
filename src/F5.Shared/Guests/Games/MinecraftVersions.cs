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

    static bool Available(string root, string id, int depth = 0)
    {
        if (depth > 3 || !GuestGamePresets.ValidMinecraftVersion(id)) return false;
        try
        {
            var folder = Path.Combine(root, id);
            var json = Path.Combine(folder, id + ".json");
            if (!Plain(folder) || !Plain(json) || new FileInfo(json).Length is <= 0 or > 1024 * 1024) return false;
            using var stream = File.OpenRead(json);
            using var doc = JsonDocument.Parse(stream, new() { MaxDepth = 32 });
            var value = doc.RootElement;
            if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty("id", out var name) ||
                name.ValueKind != JsonValueKind.String || name.GetString() != id) return false;
            var jar = Path.Combine(folder, id + ".jar");
            if (File.Exists(jar)) return Plain(jar) && new FileInfo(jar).Length > 0;
            return value.TryGetProperty("inheritsFrom", out var parent) && parent.ValueKind == JsonValueKind.String &&
                Available(root, parent.GetString()!, depth + 1);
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
        }
        finally { Directory.Delete(root, true); }
    }
}
