using F5.Shared;
using System.Text;
using System.Text.RegularExpressions;

namespace F5.AgentInternal;

// Linux counterpart to the context budgets used by GuestPrompt. Count UTF-8 bytes
// conservatively instead of guessing how many tokens a particular runtime uses.
internal sealed record GuestProfile(AiResourceProfile Limits) {
    internal static readonly GuestProfile Desktop = new(AiResourceProfiles.Standard);
    internal static readonly GuestProfile Game = new(AiResourceProfiles.Economy);
    internal static string Input(string question, IEnumerable<string> snippets) =>
        "Материалы:\n" + string.Join("\n\n", snippets) + "\n\nВопрос: " + question;

    internal string[] Fit(string system, string question, IEnumerable<string> snippets) {
        int left = Math.Min(Limits.Input, Limits.Context - Limits.Output - 128)
            - Encoding.UTF8.GetByteCount(system) - Encoding.UTF8.GetByteCount(Input(question, []));
        var selected = new List<string>();
        foreach (var text in snippets) {
            var bytes = Encoding.UTF8.GetByteCount(text) + 2;
            if (bytes > left) continue;
            selected.Add(text);
            left -= bytes;
            if (selected.Count == (Limits.Key == "economy" ? 2 : 6)) break;
        }
        return selected.ToArray();
    }

    internal string[] Search(string question, GuestKnowledge knowledge) {
        static IEnumerable<string> Terms(string value) =>
            Regex.Matches(value.ToLowerInvariant(), @"[\p{L}\p{N}]{4,}").Select(m => m.Value[..Math.Min(5, m.Length)])
            .Where(s => s is not ("можно" or "какие" or "какой" or "чтобы" or "почем")).Distinct();
        var now = DateTimeOffset.UtcNow;
        var tokens = Terms(question).ToHashSet(StringComparer.Ordinal);
        if (tokens.Count == 0) return [];
        var candidates = (knowledge.Sources ?? []).Take(8)
            .Where(s => s != null && GuestSources.Known(s.Url) && s.Text is { Length: > 0 and <= 65_000 } &&
                s.Fetched <= now && now - s.Fetched < TimeSpan.FromHours(48))
            .OrderByDescending(s => s.Fetched).DistinctBy(s => s.Url)
            .SelectMany(s => s.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(x => x.Length >= 20).SelectMany(x => x.Chunk(Limits.Key == "economy" ? 170 : 540))
                .Select(x => new { Source = s.Url, Line = new string(x) }))
            .Select(x => new { Text = x.Source + "\n" + x.Line, Score = Terms(x.Line).Count(tokens.Contains) })
            .Where(x => x.Score > 0).OrderByDescending(x => x.Score).Select(x => x.Text).Distinct().Take(20);
        return Fit(GuestPrompt.System, question, candidates);
    }
}

// Probe fixed, known Steam manifests and folders only when the guest requests a
// recommendation. Never consume a manifest as a path or send this inventory to a model.
internal static class GuestGameAvailability {
    static readonly (string Name, string App, string Folder)[] Steam = [
        ("Counter-Strike 2", "730", "Counter-Strike Global Offensive"), ("Dota 2", "570", "dota 2 beta"),
        ("Portal 2", "620", "Portal 2"), ("Terraria", "105600", "Terraria"),
        ("Stardew Valley", "413150", "Stardew Valley"), ("Rocket League", "252950", "rocketleague"),
        ("PUBG: BATTLEGROUNDS", "578080", "PUBG"), ("Apex Legends", "1172470", "Apex Legends")
    ];
    internal static InstalledGame[] Read(string home) {
        if (!Path.IsPathFullyQualified(home)) return [];
        var roots = new[] { ".local/share/Steam", ".steam/steam", ".var/app/com.valvesoftware.Steam/.local/share/Steam",
            "snap/steam/common/.local/share/Steam" }.Select(dir => Path.Combine(home, dir, "steamapps")).ToArray();
        return Steam.Where(g => roots.Any(root =>
            File.Exists(Path.Combine(root, "appmanifest_" + g.App + ".acf")) &&
            Directory.Exists(Path.Combine(root, "common", g.Folder))))
            .Select(g => new InstalledGame(g.Name, "Steam", ProductId: g.App)).ToArray();
    }
    internal static int Rank(GuestGameLibrary.Game game, InstalledGame[]? inventory) {
        var id = Steam.FirstOrDefault(x => x.Name == game.Title).App;
        if (id != null && inventory?.Any(i => i.Launcher == "Steam" && i.ProductId == id) == true) return 0;
        return inventory?.Any(i => i.Name == game.Title && i.ProductId == null) == true ? 1 : 2;
    }
    internal static string Label(int rank, InstalledGame[]? inventory) => rank switch {
        0 => "Обнаружена в Steam", 1 => "Найдена папка", _ => "Установка на Linux не подтверждена"
    };
}
