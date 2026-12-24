using System.Globalization;
using System.Text.RegularExpressions;
using Defaults = F5.Shared.DeviceOpsDefaults.Agent.Timer;

namespace F5.AgentInternal;

/// <summary>Локальные команды таймера обрабатываются без модели ИИ и отправки вопроса на сервер.</summary>
internal static class GuestTimer
{
    internal enum Intent { Start, Cancel, Status, Invalid }

    /// <summary>Разобранная просьба гостя. Длительность заполняется только для запуска.</summary>
    internal sealed record Command(Intent Kind, int Seconds = 0);

    static readonly Regex StartPattern = new(@"(?i)^\s*(?:пожалуйста,?\s*)?(?:(?:поставь(?:те)?|установи(?:те)?|запусти(?:те)?|создай(?:те)?|включи(?:те)?)\s+)?таймер\s+(?:на\s+)?(.{1,80})\s*[.!]?\s*$",
        RegexOptions.CultureInvariant, Defaults.ParseTimeout);
    static readonly Regex CancelPattern = new(@"(?i)^\s*(?:пожалуйста,?\s*)?(?:отмени(?:те)?|останови(?:те)?|закрой(?:те)?|убери(?:те)?)\s+таймер\s*[.!]?\s*$",
        RegexOptions.CultureInvariant, Defaults.ParseTimeout);
    static readonly Regex StatusPattern = new(@"(?i)^\s*(?:сколько\s+осталось\s+(?:на|до)\s+таймере?|покажи(?:те)?\s+таймер|таймер)\s*[.!?]?\s*$",
        RegexOptions.CultureInvariant, Defaults.ParseTimeout);
    static readonly Regex DurationPattern = new(@"(?i)\G\s*(\d{1,5})\s*(час(?:а|ов)?|ч|минут(?:а|ы)?|мин|м|секунд(?:а|ы)?|сек|с)(?=\s|$)\s*",
        RegexOptions.CultureInvariant, Defaults.ParseTimeout);

    /// <summary>Отличает вопрос к помощнику от команды таймера с неверно указанным временем.</summary>
    internal static Command? Parse(string? question)
    {
        if (string.IsNullOrWhiteSpace(question) || question.Length > Defaults.MaxQuestionLength)
            return null;
        try
        {
            if (CancelPattern.IsMatch(question)) return new(Intent.Cancel);
            if (StatusPattern.IsMatch(question)) return new(Intent.Status);
            var match = StartPattern.Match(question);
            return match.Success ? Duration(match.Groups[1].Value.Trim().TrimEnd('.', '!').Trim()) : null;
        }
        catch (RegexMatchTimeoutException) { return null; }
    }

    /// <summary>Суммирует часы, минуты и секунды, отвергая повторы единиц и превышение лимита.</summary>
    static Command Duration(string input)
    {
        int position = 0, total = 0;
        var units = new HashSet<int>();
        while (position < input.Length)
        {
            var part = DurationPattern.Match(input, position);
            if (!part.Success || part.Index != position ||
                !int.TryParse(part.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int n))
                return new(Intent.Invalid);
            var unit = part.Groups[2].Value.ToLowerInvariant();
            int factor = unit.StartsWith('ч') ? 3600 : unit.StartsWith('м') ? 60 : 1;
            if (!units.Add(factor) || n > (Defaults.MaxSeconds - total) / factor)
                return new(Intent.Invalid);
            total += n * factor;
            position += part.Length;
        }
        return total > 0 ? new(Intent.Start, total) : new(Intent.Invalid);
    }

    /// <summary>Округляет остаток вверх, чтобы ноль не появлялся до момента завершения.</summary>
    internal static int Remaining(long end, long now, long frequency) =>
        end <= now ? 0 : (int)Math.Min(Defaults.MaxSeconds, Math.Ceiling((end - now) / (double)frequency));

    /// <summary>Показывает часы только для интервалов не короче часа.</summary>
    internal static string Format(int seconds) => seconds >= 3600
        ? string.Create(CultureInfo.InvariantCulture, $"{seconds/3600:00}:{seconds/60%60:00}:{seconds%60:00}")
        : string.Create(CultureInfo.InvariantCulture, $"{seconds/60:00}:{seconds%60:00}");

    /// <summary>Проверяет разбор фраз и поведение модели без окон, сетевых запросов и ожидания.</summary>
    internal static void SelfTest() => GuestTimerTests.Run();
}
