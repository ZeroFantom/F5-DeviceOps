namespace F5.AgentInternal;

/// <summary>Проверяет тихий режим без создания окон, запуска игр и отправки команд на станцию.</summary>
internal static class ActivityPresentationTests
{
    /// <summary>Проверяет все сочетания видимости окна и приоритет обслуживания над индикатором помощника.</summary>
    internal static void Run()
    {
        for (int flags = 0; flags < 8; flags++)
        {
            bool visible = (flags & 1) != 0;
            bool active = (flags & 2) != 0;
            bool minimized = (flags & 4) != 0;
            if (ActivityPresentation.CanShowProgress(visible, active, minimized) != (flags == 3))
                throw new InvalidOperationException("Progress requires a visible, active window.");
            if (ActivityPresentation.CanShowAssistant(visible, active, maintenance: true) ||
                ActivityPresentation.CanShowAssistant(visible, active, maintenance: false) != (visible && active))
                throw new InvalidOperationException("Maintenance must never show an assistant popup.");
        }

        string tooltip = ActivityPresentation.TrayTooltip(true, true, true);
        if (!tooltip.Contains(AgentDefaults.Activity.AudioSuffix, StringComparison.Ordinal) ||
            !tooltip.Contains(AgentDefaults.Activity.TransferSuffix, StringComparison.Ordinal) ||
            !tooltip.Contains(AgentDefaults.Activity.BusyTooltip, StringComparison.Ordinal) || tooltip.Length > 127 ||
            ActivityPresentation.TrayTooltip(false, false, false) != AgentDefaults.Activity.IdleTooltip)
            throw new InvalidOperationException("Tray status must preserve the transfer and audio disclosures.");

        if (ActivityPresentation.Progress("Проверка") != null || ActivityPresentation.Progress("Шаг 2 · 54 %") != 54 ||
            ActivityPresentation.Progress("100%") != 99)
            throw new InvalidOperationException("Incorrect station progress.");
    }
}
