using static F5.AgentInternal.GuestTimer;

namespace F5.AgentInternal;

/// <summary>Проверки разбора команд и управления местным таймером без системных задержек.</summary>
internal static class GuestTimerTests
{
    /// <summary>Заменяет системный монотонный счётчик с точностью до миллисекунды.</summary>
    sealed class Clock : TimeProvider
    {
        public long Now { get; set; }
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => Now;
    }

    /// <summary>Проверяет границы времени, отсутствие повторных уведомлений и отмену во время объявления.</summary>
    internal static void Run()
    {
        static void Assert(bool ok)
        {
            if (!ok) throw new InvalidOperationException("Guest timer contract failed");
        }
        Assert(Parse("Поставь таймер на 15 минут") == new Command(Intent.Start, 900));
        Assert(Parse("Таймер на 1 час 30 минут") == new Command(Intent.Start, 5400));
        Assert(Parse("Установи таймер на 30 сек.") == new Command(Intent.Start, 30));
        Assert(Parse("Отмени таймер") == new Command(Intent.Cancel) && Parse("Покажи таймер") == new Command(Intent.Status));
        Assert(Parse("таймер на 0 минут")?.Kind == Intent.Invalid && Parse("таймер на 25 часов")?.Kind == Intent.Invalid);
        Assert(Parse("таймер на 1 час 2 часа")?.Kind == Intent.Invalid);
        Assert(Parse("таймер на 24 часа") == new Command(Intent.Start, 86400) && Parse("Не ставь таймер на 5 минут") == null);
        Assert(Remaining(1000, 0, 100) == 10 && Remaining(1000, 901, 100) == 1 && Remaining(1000, 1001, 100) == 0);
        Assert(Format(5400) == "01:30:00" && Format(65) == "01:05" && Format(86400) == "24:00:00");

        var clock = new Clock();
        var timer = new GuestTimerViewModel(clock);
        int notifications = 0;
        timer.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(timer.ShowNotice) && timer.ShowNotice) notifications++;
        };
        timer.Handle(new(Intent.Start, 2));
        Assert(timer.IsVisible && timer.Text == "00:02");
        clock.Now = 1999;
        timer.Refresh();
        Assert(!timer.Completed && timer.Text == "00:01");
        timer.Obscure(true);
        clock.Now++;
        timer.Refresh();
        Assert(timer.Completed && !timer.ShowNotice);
        timer.Obscure(false);
        timer.Refresh();
        Assert(timer.ShowNotice && notifications == 1);
        timer.StopCommand.Execute(null);
        Assert(!timer.IsVisible && !timer.ShowNotice);
        timer.Handle(new(Intent.Start, 1));
        timer.Obscure(true);
        clock.Now += 1000;
        timer.Refresh();
        timer.Stop();
        timer.Obscure(false);
        Assert(!timer.IsVisible && !timer.ShowNotice && notifications == 1);
        Console.WriteLine("PASS: local timer parsing, bounds, monotonic countdown, deferral and cancellation");
    }
}
