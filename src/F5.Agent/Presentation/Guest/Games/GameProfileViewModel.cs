using F5.Shared;
using System.Globalization;
using Defaults = F5.Shared.DeviceOpsDefaults.Agent.GameHub;

namespace F5.AgentInternal;

/// <summary>Поля редактора до проверки. Неполные значения допустимы только во время ввода.</summary>
internal sealed record GameProfileDraft(
    string? Game, string? Scaling, string? Width, string? Height, string? Hz, string? Dpi,
    string? Polling, string? Pointer, string? Sensitivity, string? Target, string? TargetDpi);

/// <summary>Ошибка поля, которую можно показать посетителю рядом с редактором.</summary>
internal sealed class GameProfileFieldException(string message) : Exception(message);

/// <summary>
/// Рассчитывает подсказку и чувствительность в редакторе Game Hub.
/// Не меняет настройки Windows или игры. Правила допустимых значений определены в общем каталоге профилей.
/// </summary>
internal sealed class GameProfileViewModel : ObservableObject
{
    string guide = "";
    string calculation = "";

    public string Guide { get => guide; private set => Set(ref guide, value); }
    public string Calculation { get => calculation; private set => Set(ref calculation, value); }
    internal GuestGameGuide[] Games { get; } = GuestGameHubCatalog.Games();

    /// <summary>Показывает параметры выбранной игры и пересчёт для указанной целевой мыши.</summary>
    internal void Update(GameProfileDraft draft)
    {
        var game = Games.FirstOrDefault(g => g.Id == draft.Game);
        Guide = game == null ? "" : string.Join("\n", game.Title, game.Display, game.Mouse, game.Settings,
            game.Diagnostics, game.Training);
        try { Calculation = Calculate(Profile(draft), draft.Target, draft.TargetDpi); }
        catch (GameProfileFieldException e) { Calculation = e.Message; }
    }

    /// <summary>Создаёт профиль для применения или переноса. Целевая мышь относится только к калькулятору.</summary>
    internal static GuestGamingProfile Profile(GameProfileDraft draft)
    {
        if (draft.Game == null || draft.Scaling == null)
            throw new GameProfileFieldException("Выберите игру и масштабирование.");

        var profile = GuestGameHubCatalog.Default(draft.Game) with
        {
            Game = draft.Game,
            Scaling = draft.Scaling,
            Width = Integer(draft.Width, "Ширина"),
            Height = Integer(draft.Height, "Высота"),
            Hz = Integer(draft.Hz, "Частота экрана"),
            Dpi = Integer(draft.Dpi, "DPI"),
            PollingRate = Integer(draft.Polling, "Частота опроса"),
            PointerSpeed = Integer(draft.Pointer, "Скорость указателя"),
            Sensitivity = Sensitivity(draft.Sensitivity)
        };
        Validate(profile);
        return profile;
    }

    /// <summary>Проверяет скорость независимо от остальных незаполненных полей редактора.</summary>
    internal static int PointerSpeed(string? input)
    {
        var value = Integer(input, "Скорость указателя");
        Validate(GuestGameHubCatalog.Default(Defaults.InitialGame) with { PointerSpeed = value });
        return value;
    }

    /// <summary>Преобразует нарушение контракта профиля в понятную ошибку формы.</summary>
    static void Validate(GuestGamingProfile profile)
    {
        if (GuestGameHubCatalog.ValidationError(profile) is { } reason)
            throw new GameProfileFieldException(reason);
    }

    /// <summary>Принимает только десятичную запись целого числа без знаков и разделителей групп.</summary>
    static int Integer(string? input, string label) =>
        int.TryParse(input, NumberStyles.None, CultureInfo.InvariantCulture, out var value)
            ? value
            : throw new GameProfileFieldException($"{label} — введите целое число.");

    /// <summary>Разрешает точку или запятую в десятичной дроби и пустое поле при неизвестной чувствительности.</summary>
    static double? Sensitivity(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        return double.TryParse(input.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value)
            ? value
            : throw new GameProfileFieldException("Введите чувствительность числом либо оставьте поле пустым.");
    }

    /// <summary>Использует коэффициенты общего каталога, пропуская перевод угла для неподдерживаемых игр.</summary>
    static string Calculate(GuestGamingProfile profile, string? target, string? targetDpi)
    {
        var culture = CultureInfo.InvariantCulture;
        string result = "";
        if (GuestGameHubCatalog.Edpi(profile) is double edpi)
            result += "eDPI: " + edpi.ToString("0.##", culture) + " (только внутри одной игры). ";
        result += GuestGameHubCatalog.Cm360(profile) is double cm
            ? "cm/360°: " + cm.ToString("0.00", culture) + " · стандартный yaw без учёта ADS и ускорения. "
            : "cm/360° не рассчитывается для этой игры. ";
        if (target == null) return result;

        var dpi = Integer(targetDpi, "Целевой DPI");
        if (GuestGameHubCatalog.ValidationError(profile with { Dpi = dpi }) is { } error)
            throw new GameProfileFieldException("Целевая мышь · " + error);
        if (GuestGameHubCatalog.Convert(profile, target, dpi) is double converted)
            result += "Целевая чувствительность ≈ " + converted.ToString("0.0000", culture) + ". Проверьте в игре.";
        return result;
    }
}
