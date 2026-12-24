using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using Microsoft.Win32;

namespace F5.Shared;

/// <summary>Observed machine registry policy, not proof of effective policy in a running browser.</summary>
public record BrowserMode(
    string Key,
    string State,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        string? Override = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        string? ClubState = null);

/// <summary>Изменение режима приватности конкретного браузера или возврат к политике клуба.</summary>
public record BrowserChange(string Key, string State);

/// <summary>Сопоставляет браузеры с политиками Windows и проверяет допустимость запросов на изменение.</summary>
public static class BrowserModes
{
    /// <summary>Системный ключ браузера, его подпись и расположение политики приватного режима в реестре.</summary>
    public record Spec(string Key, string Label, string Path, string Name);
    /// <summary>Каталог браузеров, для которых станция умеет применять политики.</summary>
    public static readonly Spec[] Browsers = [
        new("edge", "Microsoft Edge", @"SOFTWARE\Policies\Microsoft\Edge", "InPrivateModeAvailability"),
        new("yandex", "Яндекс Браузер", @"SOFTWARE\Policies\YandexBrowser", "IncognitoModeAvailability"),
        new("firefox", "Firefox", @"SOFTWARE\Policies\Mozilla\Firefox", "PrivateBrowsingModeAvailability"),
        new("chrome", "Google Chrome", @"SOFTWARE\Policies\Google\Chrome", "IncognitoModeAvailability")
    ];
    /// <summary>Идентификатор задания на переопределение режимов отдельных браузеров.</summary>
    public const string OverrideCommand = CommandId.BrowserOverrides;

    /// <summary>Проверяет поддерживаемые состояния и исключает повтор одного браузера в пакете изменений.</summary>
    public static bool ValidChanges(BrowserChange[]? changes) => changes is { Length: > 0 and <= 4 } && changes.All(x =>
        x != null && Browsers.Any(b =>
        b.Key == x.Key) && x.State is "forced" or "normal" or "disabled" or "inherit") && changes.Select(x =>
        x.Key).Distinct().Count() == changes.Length;

    /// <summary>Требует распознанных локальных и клубных политик у всех изменяемых браузеров.</summary>
    public static bool CanOverride(BrowserMode[]? rows, BrowserChange[]? changes) =>
        Valid(rows) && ValidChanges(changes) && changes!.All(c => rows!.Any(b =>
        b.Key == c.Key && b.State != "unknown" && b.ClubState is "forced" or "normal" or "disabled"));

    /// <summary>Распознаёт команду переключения режима одного браузера или всей группы.</summary>
    public static bool Command(string? kind) => TryCommand(kind, out _, out _);

    /// <summary>Извлекает из имени команды набор браузеров и значение политики DWORD для записи.</summary>
    public static bool TryCommand(string? kind, out string scope, out int value)
    {
        scope = "";
        value = 0;
        if (kind == null)
            return false;
        foreach (var key in Browsers.Select(b => b.Key).Append("all"))
        {
            if (kind == "browser-" + key + "-force")
            {
                scope = key;
                value = 2;
                return true;
            }

            if (kind == "browser-" + key + "-normal")
            {
                scope = key;
                return true;
            }
        }

        return false;
    }

    /// <summary>Преобразует числовую политику реестра в режим приватности или признак неизвестного значения.</summary>
    public static string State(int? value) => value switch
    {
        null or 0 => "normal",
        1 => "disabled",
        2 => "forced",
        _ => "unknown"
    };
    // A non-DWORD or conflicting legacy Firefox policy is not safe to treat as normal.
    /// <summary>Выявляет ошибочный тип данных и конфликт новой политики Firefox с прежним параметром.</summary>
    public static string ObservedState(object? raw, bool dword, object? legacy = null, bool legacyDword = true)
    {
        if (legacy != null && (!legacyDword || legacy is not int l || l is not (0 or 1)))
            return "unknown";
        if (raw != null && (!dword || raw is not int))
            return "unknown";
        var state = State(raw as int? );
        if (legacy is int n && n == 1)
            return state == "forced" || state == "unknown" ? "unknown" : "disabled";
        return state;
    }

    /// <summary>Проверяет полноту и согласованность переданного списка состояний браузеров.</summary>
    public static bool Valid(BrowserMode[]? rows) => rows is { Length: 4 } && rows.All(r =>
        r != null && (r.Override is null or "forced" or "normal" or "disabled") &&
        (r.ClubState is null or "forced" or "normal" or "disabled" or "unknown") && Browsers.Any(b =>
        b.Key == r.Key) && r.State is "normal" or "disabled" or "forced" or "unknown") && rows.Select(r =>
        r.Key).Distinct().Count() == 4;
    /// <summary>Require known observed policy for the requested scope only.</summary>
    public static bool ReadyForCommand(string? kind, BrowserMode[]? rows) =>
        TryCommand(kind, out var scope, out _) && Valid(rows) && rows!.Where(r => scope == "all" || r.Key == scope).All(r =>
        r.State != "unknown");

    /// <summary>Читает параметры системного реестра. При недоступности браузера возвращает неизвестное состояние его политики.</summary>
    public static BrowserMode[] Read()
    {
        if (!OperatingSystem.IsWindows())
            return Browsers.Select(b => new BrowserMode(b.Key, "unknown")).ToArray();
        try
        {
            using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            var rows = new List<BrowserMode>(Browsers.Length);
            foreach (var b in Browsers)
            {
                try
                {
                    using var key = root.OpenSubKey(b.Path);
                    var raw = key?.GetValue(b.Name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                    var legacy = b.Key == "firefox" ? key?.GetValue("DisablePrivateBrowsing", null,
                        RegistryValueOptions.DoNotExpandEnvironmentNames) : null;
                    rows.Add(new BrowserMode(b.Key, ObservedState(raw, raw == null ||
                        key!.GetValueKind(b.Name) == RegistryValueKind.DWord, legacy, legacy == null ||
                        key!.GetValueKind("DisablePrivateBrowsing") == RegistryValueKind.DWord)));
                }
                catch
                {
                    rows.Add(new BrowserMode(b.Key, "unknown"));
                }
            }

            return rows.ToArray();
        }
        catch
        {
            return Browsers.Select(b => new BrowserMode(b.Key, "unknown")).ToArray();
        }
    }

    /// <summary>Проверяет соответствие команд и значений реестра, а также обработку противоречивых политик Firefox.</summary>
    public static void SelfTest()
    {
        foreach (var b in Browsers.Select(b => b.Key).Append("all"))
        {
            if (!TryCommand("browser-" + b + "-force", out var key, out var mode) || key != b || mode != 2 ||
                !TryCommand("browser-" + b + "-normal", out key, out mode) || key != b || mode != 0)
                throw new Exception("Browser command mapping");
        }

        if (Command("browser-other-force") || Command("browser-all-disabled") || State(1) != "disabled" ||
            State(2) != "forced" || State(null) != "normal" || Valid([]))
            throw new Exception("Browser mode validation");
        if (ObservedState(null, true) != "normal" || ObservedState(2, true) != "forced" ||
            ObservedState("2", false) != "unknown" || ObservedState(0, true, 1, true) != "disabled" ||
            ObservedState(2, true, 1, true) != "unknown" || ObservedState(0, true, "1", false) != "unknown" ||
            ObservedState(0, true, 3, true) != "unknown")
            throw new Exception("Browser observed policy validation");
        var partial = Browsers.Select(b => new BrowserMode(b.Key, b.Key == "firefox" ? "unknown" : "normal")).ToArray();
        if (!ReadyForCommand("browser-edge-force", partial) || ReadyForCommand("browser-firefox-normal", partial) ||
            ReadyForCommand("browser-all-force", partial) || ReadyForCommand("browser-edge-force", null))
            throw new Exception("Browser scope readiness");
        Console.WriteLine("PASS: fixed browser scopes and explicit desired policy");
    }
}
