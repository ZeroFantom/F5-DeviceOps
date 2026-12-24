using F5.Shared;

namespace F5.AgentInternal;

/// <summary>Только отображаемые признаки станции. Токены, PIN и учётная запись гостя сюда не передаются.</summary>
internal readonly record struct StationStatus(
    string? Server, bool Connected, DateTimeOffset? LastHeartbeat, DateTimeOffset LastScan,
    Snapshot? Inventory, string? Activity, bool Unlocked);

/// <summary>Одна строка состояния периферии. Устройства определяются по классам Windows, а не по названиям.</summary>
internal sealed record PeripheralSummary(string Label, string Text, bool Detected);

/// <summary>Готовит данные обзора и публичную сводку без чтения текста из элементов управления.</summary>
internal sealed class StationOverviewViewModel : ObservableObject
{
    string connection = "Ожидание";
    string endpoint = "Сервер ещё не определён";
    string lastSeen = "Последний обмен: —";
    string devices = "—";
    string scanNote = "Ожидание инвентаризации";
    string activity = "Готов к работе";
    string pin = "Заблокирован";
    Snapshot? inventory;
    IReadOnlyList<PeripheralSummary> peripherals = [];

    public string Connection { get => connection; private set => Set(ref connection, value); }
    public string Endpoint { get => endpoint; private set => Set(ref endpoint, value); }
    public string LastSeen { get => lastSeen; private set => Set(ref lastSeen, value); }
    public string Devices { get => devices; private set => Set(ref devices, value); }
    public string ScanNote { get => scanNote; private set => Set(ref scanNote, value); }
    public string Activity { get => activity; private set => Set(ref activity, value); }
    public string Pin { get => pin; private set => Set(ref pin, value); }
    public IReadOnlyList<PeripheralSummary> Peripherals { get => peripherals; private set => Set(ref peripherals, value); }

    /// <summary>Обновляет подписи по последнему обмену. Список периферии пересчитывает при замене снимка.</summary>
    internal void Update(StationStatus status)
    {
        Connection = status.Connected ? "В сети" : status.Server == null ? "Ожидание настройки" : "Переподключение";
        Endpoint = Uri.TryCreate(status.Server, UriKind.Absolute, out var uri) ? uri.Authority : "Сервер ещё не определён";
        LastSeen = "Последний обмен: " + (status.LastHeartbeat?.ToLocalTime().ToString("HH:mm:ss") ?? "—");
        Activity = status.Activity ?? "Готов к работе";
        Pin = status.Unlocked ? "Подтверждён" : "Заблокирован";
        ScanNote = status.Inventory switch
        {
            null => "Ожидание инвентаризации",
            { InventoryError: not null } => "Проверка не завершена",
            _ => "Последняя проверка: " + status.LastScan.ToLocalTime().ToString("HH:mm:ss")
        };

        if (ReferenceEquals(inventory, status.Inventory) && Peripherals.Count != 0) return;
        inventory = status.Inventory;
        Devices = inventory is { InventoryError: null } ? inventory.Devices.Length.ToString() : "—";
        Peripherals = AgentDefaults.Overview.DeviceGroups
            .Select(group => Describe(group.Label, group.Classes))
            .ToArray();
    }

    /// <summary>Различает неудавшуюся инвентаризацию и успешную проверку без найденных устройств.</summary>
    PeripheralSummary Describe(string label, IReadOnlyList<string> classes)
    {
        var devices = inventory?.Devices.Where(d => classes.Contains(d.Class, StringComparer.OrdinalIgnoreCase)).ToArray() ?? [];
        var count = devices.Length;
        if (inventory == null || inventory.InventoryError != null)
            return new(label, "Нет данных", count > 0);
        if (count == 0) return new(label, "Не обнаружено", false);
        const int shown = AgentDefaults.Overview.DevicesShown;
        var text = string.Join(" · ", devices.Take(shown).Select(d => d.Name));
        if (count > shown) text += $" +{count - shown}";
        return new(label, text, true);
    }

    /// <summary>Экспортирует только разрешённые поля, исключая адрес, задание, названия устройств и состояние PIN.</summary>
    internal string Summary(string machine, string version) => string.Join(Environment.NewLine,
        "Станция: " + machine,
        "Agent: " + version,
        "Связь: " + Connection,
        LastSeen,
        "Устройств: " + Devices,
        ScanNote);
}
