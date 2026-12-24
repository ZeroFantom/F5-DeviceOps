using System.Text;
using System.Text.RegularExpressions;

namespace F5.Shared;
// The original name, path and contents stay on the PC. Only fixed vocabulary crosses the relay.
/// <summary>Описание срабатывания по коду правила и расширению файла без исходного пути и содержимого.</summary>
public sealed record DownloadMatch(
    string Key,
    string Rule,
    string Extension,
    DateTimeOffset At,
    bool BrowserRename);

/// <summary>Сопоставляет локальное имя загруженного файла с известными признаками и дополнительным списком клуба.</summary>
public static partial class DownloadRules
{
    // Manually curated indicators and sources documented in README. Avoid generic loader and tool names.
    static readonly Dictionary<string, string> Brands = new()
    {
        ["neverlose"] = "Neverlose",
        ["aimware"] = "Aimware",
        ["memesense"] = "Memesense",
        ["nixware"] = "Nixware",
        ["exloader"] = "ExLoader",
        ["csghost"] = "CSGhost",
        ["plaguecheats"] = "PlagueCheats",
        ["iniuria"] = "Iniuria",
        ["spirthack"] = "Spirthack",
        ["legendware"] = "Legendware",
        ["rifk7"] = "Rifk7",
        ["midnightlauncher"] = "Midnight Launcher",
        ["osirisloader"] = "Osiris Loader",
        ["melonity"] = "Melonity",
        ["ambrela"] = "Ambrela",
        ["ambrella"] = "Ambrella"
    };

    /// <summary>Ограничивает проверку именами архивов, программ и других поддерживаемых форматов.</summary>
    public static bool AllowedExtension(string? value) =>
        value is ".zip" or ".rar" or ".7z" or ".tar" or ".gz" or ".exe" or ".dll" or ".msi" or ".bat" or ".cmd" or ".ps1" or
        ".ahk" or ".lua" or ".scr" or ".js" or ".vbs" or ".iso";

    /// <summary>Определяет промежуточный файл незавершённой загрузки браузера по расширению.</summary>
    public static bool Temporary(string? name) =>
        Path.GetExtension(name)?.ToLowerInvariant()is ".crdownload" or ".part" or ".opdownload";

    /// <summary>Распознаёт неоднозначное имя с версией и необязательным номером копии браузера.</summary>
    [GeneratedRegex(@"^umbrella(?:[ ._-]*v?\d+(?:\.\d+)*)?(?:\s*\(\d+\))?$", RegexOptions.CultureInvariant)]
    private static partial Regex UmbrellaName();

    /// <summary>Возвращает код совпавшего правила. Неоднозначные имена учитывает только после завершения загрузки браузером.</summary>
    public static string? Classify(string name, bool browserRename = false, DownloadNameIndex? additional = null)
    {
        if (!AllowedExtension(Path.GetExtension(name).ToLowerInvariant()))
            return null;
        var stem = Path.GetFileNameWithoutExtension(name).Normalize(NormalizationForm.FormKC).ToLowerInvariant();
        var compact = DownloadName.Compact(stem);
        var dota = compact.Contains("dota") || compact.Contains("дота");
        var cs = compact.Contains("cs2") || compact.Contains("кс2") || compact.Contains("counterstrike2");
        if (compact.Contains("umbrella") && (dota || compact.Contains("umbrellaloader") || compact.Contains("umbrellacheat")))
            return "dota-umbrella";
        // An unqualified name is ambiguous. Only flag it at browser completion, never on a directory scan.
        if (browserRename && UmbrellaName().IsMatch(stem))
            return "umbrella-possible";
        foreach (var brand in Brands.Keys)
            if (compact.Contains(brand, StringComparison.Ordinal))
                return brand;
        if ((cs || dota) && (compact.Contains("cheat") && !compact.Contains("anticheat") ||
            (compact.StartsWith("чит", StringComparison.Ordinal) || compact.Contains("2чит") ||
            compact.Contains("дотачит")) && !compact.Contains("античит") || compact.Contains("wallhack") ||
            compact.Contains("aimbot") || compact.Contains("maphack") || compact.Contains("triggerbot")))
            return dota ? "dota-indicator" : "cs-indicator";
        return additional?.Find(compact);
    }

    /// <summary>Преобразует встроенный код совпадения в название игры и пояснение для оператора.</summary>
    public static (string Game, string Reason)? Describe(string? rule) => rule switch
    {
        "umbrella-possible" => ("Dota 2?", "Umbrella · неоднозначное имя"),
        "dota-umbrella" => ("Dota 2", "Umbrella"),
        "dota-indicator" => ("Dota 2", "Название игры и признак чита"),
        "cs-indicator" => ("CS2", "Название игры и признак чита"),
        "melonity" or "ambrela" or "ambrella" => ("Dota 2", Brands[rule]),
        "exloader" => ("CS2 / Dota 2", Brands[rule]),
        not null when Brands.TryGetValue(rule, out var name) => ("CS2", name),
        _ => null
    };
}
