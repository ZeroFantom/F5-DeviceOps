namespace F5.Shared;

/// <summary>Только программное состояние стандартных аудиоэндпоинтов; без уровня сигнала, PCM и идентификаторов пользователей.</summary>
public record AudioEndpointState(bool Muted, int Volume);

/// <summary>Состояние стандартных устройств воспроизведения и записи в момент опроса. Отсутствующий канал не измерен.</summary>
public record AudioEndpointReport(DateTimeOffset At, AudioEndpointState? Output, AudioEndpointState? Microphone);

/// <summary>Представление звука для панели с признаком включённого наблюдения и временем последнего отчёта.</summary>
public record AudioStatusView(
    bool Enabled,
    string State,
    DateTimeOffset? At,
    AudioEndpointState? Output,
    AudioEndpointState? Microphone);

/// <summary>Запрашивает изменение наблюдения за звуком с явным подтверждением оператора.</summary>
public record AudioStatusRequest(bool Enabled, bool Confirmed);

/// <summary>Ограничивает возраст и числовые значения отчёта о звуке.</summary>
public static class AudioStatusPolicy
{
    /// <summary>Проверяет допустимое расхождение времени и диапазон громкости каждого доступного устройства.</summary>
    public static bool Valid(AudioEndpointReport? r, DateTimeOffset now) =>
        r != null && r.At != default && r.At >= now.AddMinutes(-2) && r.At <= now.AddMinutes(2) && (r.Output == null ||
        r.Output.Volume is >= 0 and <= 100) && (r.Microphone == null || r.Microphone.Volume is >= 0 and <= 100);
}
