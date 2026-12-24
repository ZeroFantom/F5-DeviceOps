using Defaults = F5.Shared.DeviceOpsDefaults.Agent.Timer;

namespace F5.AgentInternal;

/// <summary>
/// Отсчитывает время по монотонным меткам. Оповещение администратора может временно скрыть
/// результат, но не останавливает отсчёт. Модель живёт дольше любой открытой страницы.
/// </summary>
internal sealed class GuestTimerViewModel : ObservableObject
{
    readonly TimeProvider clock;
    long? deadline;
    int displayedSeconds = -1;
    bool obscured;
    bool visible;
    bool completed;
    bool showNotice;
    string text = "";

    public DelegateCommand StopCommand { get; }
    public bool IsVisible { get => visible; private set => Set(ref visible, value); }
    public bool Completed { get => completed; private set => Set(ref completed, value); }
    public bool ShowNotice { get => showNotice; private set => Set(ref showNotice, value); }
    public string Text { get => text; private set => Set(ref text, value); }

    int Seconds => deadline is long end ? GuestTimer.Remaining(end, clock.GetTimestamp(), clock.TimestampFrequency) : 0;

    /// <summary>Использует системный источник времени на ПК или управляемый источник в тесте.</summary>
    internal GuestTimerViewModel(TimeProvider clock)
    {
        this.clock = clock;
        StopCommand = new(Stop);
    }

    /// <summary>Возвращает ответ в чат и запускает, останавливает или проверяет текущий отсчёт.</summary>
    internal string Handle(GuestTimer.Command command)
    {
        const string inactive = "Активного таймера нет.";
        switch (command.Kind)
        {
            case GuestTimer.Intent.Start when command.Seconds is >= 1 and <= Defaults.MaxSeconds:
                Stop();
                deadline = clock.GetTimestamp() + (long)command.Seconds * clock.TimestampFrequency;
                Refresh();
                IsVisible = true;
                return $"Таймер на {GuestTimer.Format(command.Seconds)} запущен. Отсчёт виден вверху окна F5. Кнопка × останавливает таймер.";
            case GuestTimer.Intent.Cancel:
                if (!IsVisible) return inactive;
                Stop();
                return "Таймер остановлен.";
            case GuestTimer.Intent.Status:
                if (!IsVisible) return inactive;
                var remaining = Seconds;
                return remaining == 0 ? "Время вышло." : $"Осталось {GuestTimer.Format(remaining)}.";
            default:
                return "Укажите время от 1 секунды до 24 часов, например «Поставь таймер на 15 минут» или «Таймер на 1 час 30 минут».";
        }
    }

    /// <summary>Обновляет подпись не чаще раза в секунду и запрашивает одно уведомление по истечении времени.</summary>
    internal void Refresh()
    {
        if (deadline == null || Completed) return;
        var seconds = Seconds;
        if (displayedSeconds == seconds) return;
        displayedSeconds = seconds;
        Text = seconds > 0 ? GuestTimer.Format(seconds) : "Время вышло";
        if (seconds == 0)
        {
            Completed = true;
            ShowNotice = !obscured;
        }
    }

    /// <summary>После объявления администратора снова показывает отложенное уведомление о завершении.</summary>
    internal void Obscure(bool hide)
    {
        obscured = hide;
        ShowNotice = Completed && !obscured;
    }

    /// <summary>Сбрасывает отсчёт и любое отложенное уведомление при отмене или выходе гостя.</summary>
    internal void Stop()
    {
        deadline = null;
        displayedSeconds = -1;
        ShowNotice = false;
        IsVisible = false;
        Completed = false;
        Text = "";
    }
}
