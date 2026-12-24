using Avalonia.Controls;

namespace F5.AgentInternal;

/// <summary>Проверяет настоящие привязки Avalonia без запуска главного окна и сетевых служб.</summary>
internal static class ViewBindingTests
{
    /// <summary>Проверяет начальное значение и обновление свойства без замены источника данных.</summary>
    internal static void Run()
    {
        var overview = new StationOverviewViewModel();
        var label = new TextBlock();
        label.Display(TextBlock.TextProperty, overview, nameof(overview.Connection));
        if (label.Text != overview.Connection) throw new InvalidOperationException("Initial overview binding");
        overview.Update(new(null, true, null, default, null, null, true));
        if (label.Text != "В сети") throw new InvalidOperationException("Station overview binding");

        var timer = new GuestTimerViewModel(TimeProvider.System);
        var indicator = new Border();
        indicator.Display(Border.IsVisibleProperty, timer, nameof(timer.IsVisible));
        if (indicator.IsVisible) throw new InvalidOperationException("Initial timer visibility");
        timer.Handle(new(GuestTimer.Intent.Start, 60));
        if (!indicator.IsVisible) throw new InvalidOperationException("Visible timer");
        timer.StopCommand.Execute(null);
        if (indicator.IsVisible) throw new InvalidOperationException("Cancelled timer");
        Console.WriteLine("PASS: Avalonia text and visibility bindings without a window");
    }
}
