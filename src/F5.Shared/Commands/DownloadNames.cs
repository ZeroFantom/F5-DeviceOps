using System.Text;
using System.Text.Json.Serialization;

namespace F5.Shared;
// Server-assigned literals only. Never interpret patterns supplied by a feed or an operator.
/// <summary>Проверенное буквальное имя из списка наблюдения за загрузками конкретной игры.</summary>
public sealed record DownloadName(string Game, string Name)
{
    /// <summary>Максимальное число имён файлов, добавленных вручную.</summary>
    public const int ManualLimit = 200;
    /// <summary>Максимальное число имён файлов из внешнего списка.</summary>
    public const int FeedLimit = 200;

    /// <summary>Составляет ключ, сохраняющий название правила вместе с кодом игры.</summary>
    [JsonIgnore]
    public string Code => "list:" + Game + ":" + Name;

    /// <summary>Нормализует Unicode и регистр, оставляя для сравнения буквы и цифры.</summary>
    public static string Compact(string value) =>
        new(value.Normalize(NormalizationForm.FormKC).ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    /// <summary>Исключает пути, слишком общие названия и повторные расширения перед добавлением правила.</summary>
    public static DownloadName? Create(string? game, string? input)
    {
        if (game is not ("cs2" or "dota2") || input is not { Length: > 0 and <= 72 })
            return null;
        var name = input.Trim().Normalize(NormalizationForm.FormKC);
        if (name.Contains('/') || name.Contains('\\') || name.Contains(':'))
            return null;
        if (DownloadRules.AllowedExtension(Path.GetExtension(name).ToLowerInvariant()))
            name = Path.GetFileNameWithoutExtension(name).Trim();
        if (DownloadRules.AllowedExtension(Path.GetExtension(name).ToLowerInvariant()) || name.Length is 0 or > 64 ||
            !char.IsLetterOrDigit(name[0]) || !char.IsLetterOrDigit(name[^1]) || name.Any(c =>
            !char.IsLetterOrDigit(c) && c is not (' ' or '.' or '-' or '_')))
            return null;
        var key = Compact(name);
        if (key.Length < 4 || !key.Any(char.IsLetter) ||
            key is "loader" or "installer" or "install" or "setup" or "update" or "updater" or "launcher" or "client" or
            "windows" or "steam" or "dota" or "dota2")
            return null;
        return new(game, name);
    }

    // Only decode previously accepted codes from the server database. Removed rules retain their labels.
    /// <summary>Восстанавливает подпись исторического срабатывания после повторной проверки сохранённого кода.</summary>
    public static (string Game, string Reason)? StoredLabel(string code) =>
        code.Split(':', 3)is ["list", var game, var name] && Create(game, name)is { } item &&
        item.Code == code ? (game == "cs2" ? "CS2" : "Dota 2", name) : null;
}

/// <summary>Подготавливает проверенные имена для поиска совпадений от наиболее конкретных к коротким.</summary>
public sealed class DownloadNameIndex
{
    readonly (string Key, string Code)[] entries;

    /// <summary>Проверяет лимит и нормализованную форму записей до создания индекса.</summary>
    public DownloadNameIndex(DownloadName[] names)
    {
        if (names.Length > DownloadName.ManualLimit + 2 * DownloadName.FeedLimit || names.Any(n => n == null ||
            DownloadName.Create(n.Game, n.Name) != n))
            throw new InvalidDataException();
        entries = names.Select(n => (Key: DownloadName.Compact(n.Name), n.Code)).OrderByDescending(x => x.Key.Length).ToArray();
    }

    /// <summary>Возвращает код самого длинного совпадения в уже нормализованном имени файла.</summary>
    public string? Find(string compact)
    {
        foreach (var entry in entries)
            if (compact.Contains(entry.Key, StringComparison.Ordinal))
                return entry.Code;
        return null;
    }
}
