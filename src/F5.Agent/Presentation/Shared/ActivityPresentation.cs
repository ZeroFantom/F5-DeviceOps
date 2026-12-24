using System.Text.RegularExpressions;
using Labels = F5.Shared.DeviceOpsDefaults.Agent.Activity;

namespace F5.AgentInternal;

/// <summary>Определяет представление фоновой работы, не влияя на выдачу заданий или доступ к рабочему столу.</summary>
internal static partial class ActivityPresentation
{
    /// <summary>Совмещает ход обслуживания с обязательными уведомлениями о передаче файла и статуса звука.</summary>
    internal static string TrayTooltip(bool running, bool transfer, bool audio) =>
        (running ? Labels.BusyTooltip : Labels.IdleTooltip) +
        (transfer ? Labels.TransferSuffix : string.Empty) +
        (audio ? Labels.AudioSuffix : string.Empty);

    /// <summary>Панель прогресса не должна открывать скрытый агент или активировать его поверх игры.</summary>
    internal static bool CanShowProgress(bool visible, bool active, bool minimized) =>
        visible && active && !minimized;

    /// <summary>Обслуживание отключает всплывающий индикатор, даже если одновременно загружается модель.</summary>
    internal static bool CanShowAssistant(bool available, bool busy, bool maintenance) =>
        available && busy && !maintenance;

    /// <summary>Оставляет 100 % для подтверждённого завершения. При отсутствии числа используется анимация.</summary>
    internal static int? Progress(string? status)
    {
        if (string.IsNullOrEmpty(status)) return null;
        var match = Percentage().Match(status);
        return match.Success && int.TryParse(match.Groups[1].Value, out int value)
            ? Math.Clamp(value, 0, 99)
            : null;
    }

    /// <summary>Находит целое значение процентов в сообщении службы.</summary>
    [GeneratedRegex(@"(\d{1,3})\s*%")]
    private static partial Regex Percentage();
}
