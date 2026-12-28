namespace F5.Shared;

/// <summary>Пакетное задание администратора для выбранных станций с отдельными подтверждениями для разных видов операций.</summary>
public record BatchJob(
    string[] AgentIds,
    string Kind,
    string? Color = null,
    bool ConfirmRestart = false,
    bool ConfirmInstallation = false,
    bool ConfirmNetwork = false,
    bool ConfirmServicing = false,
    bool UrgentRestart = false,
    string? RestartReason = null,
    bool SilentRestart = false,
    BrowserChange[]? BrowserChanges = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        bool ConfirmNvidiaBundle = false,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        bool ConfirmGHubBeforeMouse = false,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        bool ConfirmNvidiaAppTerms = false,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        bool WaitForDesktop = false,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        Dictionary<string,string>? ElfStations = null)
{
    // For USB, reject even unrecognized arguments such as a caller-supplied device path.
    /// <summary>Сохраняет неизвестные поля JSON, чтобы проверка строгих команд могла отклонить лишние параметры.</summary>
    [System.Text.Json.Serialization.JsonExtensionData]
    public Dictionary<string, System.Text.Json.JsonElement>? Extra { get; init; }
}
