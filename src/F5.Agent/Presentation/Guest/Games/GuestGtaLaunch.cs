using F5.Shared;

namespace F5.AgentInternal;

/// <summary>Состояние уже занятого сеанса. Освободить слоты может только владелец после безопасного выхода.</summary>
internal enum GtaSessionPhase
{
    Free, Preparing, WindowConfirmed, GameProcess, RelatedProcesses, Unconfirmed, VerifyingExit, Restoring, SaveDecision, Uploading, Review
}

/// <summary>Причина отказа и доступный гостю следующий шаг. Не выдаёт готовность лаунчера за запуск игры.</summary>
internal static class GuestGtaLaunch
{
    internal static GtaSessionPhase Phase(LocalGameWindow.ExitState state) => state switch
    {
        LocalGameWindow.ExitState.ConfirmedWindow => GtaSessionPhase.WindowConfirmed,
        LocalGameWindow.ExitState.GameProcess => GtaSessionPhase.GameProcess,
        LocalGameWindow.ExitState.OtherRootedProcesses => GtaSessionPhase.RelatedProcesses,
        LocalGameWindow.ExitState.VerifyingExit => GtaSessionPhase.VerifyingExit,
        _ => GtaSessionPhase.Unconfirmed
    };

    internal static string? SessionCode(GtaSessionPhase phase) => phase switch
    {
        GtaSessionPhase.Free => null,
        GtaSessionPhase.Preparing => "slots-preparing",
        GtaSessionPhase.WindowConfirmed => "game-window",
        GtaSessionPhase.GameProcess => "game-process",
        GtaSessionPhase.RelatedProcesses => "game-related",
        GtaSessionPhase.Unconfirmed => "exit-unknown",
        GtaSessionPhase.VerifyingExit => "exit-check",
        GtaSessionPhase.Restoring => "slots-restoring",
        GtaSessionPhase.SaveDecision => "slots-decision",
        GtaSessionPhase.Uploading => "slots-sending",
        _ => "slots-review"
    };

    internal static string? SessionHint(GtaSessionPhase phase) => DesktopApps.GameInterruption(SessionCode(phase));

    internal static (bool Started, string Message) Describe(string result) => result switch
    {
        "plus-first" or "plus-repeat" or "game-first" or "game-repeat" or "game-no-record" =>
            (true, "Запуск GTA 6 подтверждён. F9 — показатели, F10 — графика."),
        "game-active" => (false, "VODKA уже запущена. Если вы вышли из игры, закройте лаунчер, в том числе в трее, и повторите запуск."),
        "game-window-unconfirmed" => (false, "Окно игры не подтверждено. Проверьте GTA 6 и VODKA через Alt+Tab, прежде чем запускать снова."),
        "game-account" => (false, "Гостевой профиль не подтверждён. Войдите в F5 снова."),
        "game-lan" => (false, "Не удалось подготовить Vice Link. Обновите список комнат или обратитесь к администратору."),
        "game-saves" => (false, "Сохранения не подготовлены. Проверьте выбор слота и повторите запуск. Если ошибка повторится, позовите администратора."),
        "declined" => (false, "Условия запуска изменились. Проверьте профиль и открытые окна VODKA, затем повторите запуск."),
        _ => (false, DesktopApps.Explain(result) ?? "Запуск не подтверждён. Обратитесь к администратору.")
    };

    internal static void SelfTest()
    {
        var occupied = Enum.GetValues<GtaSessionPhase>().Where(phase => phase != GtaSessionPhase.Free).ToArray();
        if (SessionHint(GtaSessionPhase.Free) != null || occupied.Any(p => string.IsNullOrWhiteSpace(SessionHint(p))) ||
            occupied.Select(SessionHint).Distinct().Count() != occupied.Length)
            throw new InvalidOperationException("Guest launch must distinguish window, save decision, transfer and recovery");
        foreach (var code in new[] { "game-active", "game-window-unconfirmed", "game-saves", "game-lan", "opened", "vodka-updating", "declined" })
            if (Describe(code) is not { Started: false, Message.Length: > 0 } || Describe(code).Message.Contains("F11"))
                throw new InvalidOperationException("Unconfirmed game start must not offer a connection");
        foreach (var code in new[] { "plus-first", "plus-repeat", "game-first", "game-repeat", "game-no-record" })
            if (!Describe(code).Started || Describe(code).Message.Contains("F11"))
                throw new InvalidOperationException("Room access must be checked separately after window confirmation");
    }
}
