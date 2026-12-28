namespace F5.Shared;

/// <summary>Публичная часть сведений об устройстве Windows без локальных идентификаторов PnP.</summary>
public record Device(string Class, string Name, string Status);

/// <summary>Последняя инвентаризация станции, включая результат чтения устройств и доступные возможности клиента.</summary>
public record Snapshot(
    string Machine,
    string Os,
    Device[] Devices,
    string? InventoryError,
    string? AgentVersion = null,
    bool MaintenanceAllowed = false,
    bool Elevated = false,
    DisplayMode[]? Displays = null,
    DateTimeOffset? InventoryAt = null,
    bool GameRecoveryReady = false,
    RgbWatch? Rgb = null,
    AiRuntime? Ai = null,
    bool PeripheralHealthReady = false,
    bool TargetGameUpdateReady = false,
    bool LinuxLightingCommands = false,
    string[]? MinecraftVersions = null,
    string? ElfInstance = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        ViceLinkMenuReport? ViceLinkMenu = null);

/// <summary>Сообщение агента интерактивного сеанса со снимком при изменениях и дополнительными измерениями.</summary>
public record Heartbeat(
    Snapshot? Snapshot,
    string? AdminSession = null,
    bool PinProtection = false,
    bool StationTools = false,
    UsageSample? Usage = null,
    AudioEndpointReport? AudioStatus = null,
    bool RemoteCommands = false,
    string? RecordingDeclined = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        string? GameBuild = null,
    string? ServiceScmState = null);

/// <summary>Назначение единого PIN для выбранных станций. Значение PIN не следует журналировать.</summary>
public record AdminPinSet(string[] AgentIds, string Pin);

/// <summary>Попытка разблокировать локальный интерфейс администратора введённым PIN.</summary>
public record AdminPinAttempt(string Pin);

/// <summary>Ссылка на административный сеанс для повторной проверки авторизации.</summary>
public record AdminPinSession(string Session);

/// <summary>Сообщает агенту, настроен ли PIN и сохраняет ли силу текущий сеанс.</summary>
public record AdminPinStatus(bool Configured, bool SessionValid);

/// <summary>Ограниченный по времени административный сеанс, выданный после проверки PIN.</summary>
public record AdminPinGrant(string Session, DateTimeOffset ExpiresAt);

/// <summary>Задание конкретной станции с параметрами, источником, ходом исполнения и сохранённым результатом.</summary>
public record Job(
    string Id,
    string Kind,
    DateTimeOffset Created,
    string State = "queued",
    string? Result = null,
    DateTimeOffset? Updated = null,
    string? Color = null,
    string? Progress = null,
    DiagnosticFinding[]? Findings = null,
    string? Origin = null,
    string? Actor = null,
    string? RestartConsent = null,
    string? RestartReason = null,
    string? GameMaintenanceWindowId = null,
    DateTimeOffset? GameDeliveredAt = null,
    GameRecoveryReview? GameReview = null,
    DateTimeOffset? GameUpdatePermitAt = null,
    string? OperatorNote = null,
    string? CancelledBy = null,
    BrowserChange[]? BrowserChanges = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        bool CancelRequested = false,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        bool ConfirmNvidiaBundle = false,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        MouseContinuation? MouseAfterGHub = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        bool ConfirmNvidiaAppTerms = false,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        bool WaitForDesktop = false,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        string? KeyboardModel = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        string? KeyboardInstance = null);

/// <summary>Отложенная смена цвета мыши, связанная с отдельным заданием обновления G HUB.</summary>
public record MouseContinuation(string JobId, string Color)
{
    /// <summary>Проверяет происхождение задания G HUB, отдельный идентификатор продолжения и допустимость цвета мыши.</summary>
    public static bool Authorized(Job job) =>
        job is { Kind: "update-ghub", Origin: F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin, Color: null, ConfirmNvidiaBundle: false,
        ConfirmNvidiaAppTerms: false, MouseAfterGHub: { } next } && next.JobId != job.Id &&
        Guid.TryParseExact(next.JobId, "N", out _) && MaintenanceJobs.Valid("rgb-mouse", next.Color);
}

/// <summary>Целевые цвета платы, мыши, памяти и клавиатуры. Незаданные зоны не требуют собственного цвета.</summary>
public record RgbTargets(
    string? Pc = null,
    string? Mouse = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        string? Dram = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        string? Keyboard = null);

/// <summary>Ответ сервера на опрос станции с заданиями агенту и службе, политиками и дополнительными параметрами сеанса.</summary>
public record PollResponse(
    Job? Job,
    ProcessLease? Inspection = null,
    bool? SnapshotStored = null,
    Job? ServiceJob = null,
    GuestState? Guest = null,
    AdminPinStatus? AdminPin = null,
    bool TransferPending = false,
    WebsitePolicy? WebsitePolicy = null,
    bool AudioStatusEnabled = false,
    bool DeviceUseEnabled = false,
    RgbTargets? DesiredRgb = null,
    RecordingOrder? Recording = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        string? CancelJobId = null,
    bool ZapretAllowed = false,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        NetworkBadges? NetworkBadges = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        string? RgbRefresh = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        string[]? CabinetRelays = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        AltHints? AltHints = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        string? ClubGameDigest = null,
    bool DeviceTransitionEnabled = false,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        bool? GuestInternet = null);

/// <summary>Итог выполнения команды с кратким описанием, диагностикой и отдельной заметкой для оператора.</summary>
public record JobResult(
    string State,
    string Summary,
    DiagnosticFinding[]? Findings = null,
    string? OperatorNote = null);

/// <summary>Результат локальной проверки периферии, привязанный к заданию и административному сеансу.</summary>
public record LocalPeripheralReport(string Id, string Session, JobResult Result);
