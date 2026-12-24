using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using System.ComponentModel;
using Defaults = F5.Shared.DeviceOpsDefaults.Agent.Timer;

namespace F5.AgentInternal;

/// <summary>Один индикатор на все страницы. Таймеры UI работают только во время отсчёта и показа результата.</summary>
internal sealed class GuestTimerBadge : Border
{
    readonly GuestTimerViewModel model;
    readonly Action<bool> notify;
    readonly DispatcherTimer tick = new() { Interval = Defaults.Tick };
    readonly DispatcherTimer finished = new() { Interval = Defaults.ExpiryNotice };
    readonly TextBlock value = GuestPortalUi.Text("", 13, strong: true);
    readonly Button close = Ui.CaptionButton("×", "Остановить таймер");

    /// <summary>Подключает команды и уведомления к заголовку окна без перехвата фокуса игры.</summary>
    internal GuestTimerBadge(GuestTimerViewModel model, Action<bool> notify)
    {
        this.model = model;
        this.notify = notify;
        DataContext = model;
        var clock = new Avalonia.Controls.Shapes.Path
        {
            Width = 16, Height = 16, Stretch = Stretch.Uniform,
            Stroke = GuestPortalUi.Accent, StrokeThickness = 1.8,
            Data = Geometry.Parse("M12 5 A8 8 0 1 1 12 21 A8 8 0 1 1 12 5 M9 2 H15 M12 9 V13 L15 15"),
            VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false
        };
        value.VerticalAlignment = VerticalAlignment.Center;
        value.TextWrapping = TextWrapping.NoWrap;
        value.Display(TextBlock.TextProperty, model, nameof(model.Text));
        close.Background = Brushes.Transparent;
        close.BorderThickness = new(0);
        close.Width = 27;
        close.Height = 28;
        close.Command = model.StopCommand;
        CornerRadius = new(10);
        Background = GuestPortalUi.Field;
        Padding = new(9, 2, 2, 2);
        Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { clock, value, close } };
        this.Display(IsVisibleProperty, model, nameof(model.IsVisible));
        tick.Tick += (_, _) => model.Refresh();
        finished.Tick += (_, _) => model.Stop();
        model.PropertyChanged += ModelChanged;
        SyncDisplay();
        if (model.ShowNotice) SyncNotice();
    }

    /// <summary>Раздельно обновляет подпись, оформление и оповещение, чтобы не продлевать его при каждом тике.</summary>
    void ModelChanged(object? sender, PropertyChangedEventArgs args)
    {
        switch (args.PropertyName)
        {
            case nameof(model.Text):
                AutomationProperties.SetName(value, "Таймер · " + model.Text);
                break;
            case nameof(model.IsVisible):
            case nameof(model.Completed):
                SyncDisplay();
                break;
            case nameof(model.ShowNotice):
                SyncNotice();
                break;
        }
    }

    /// <summary>Обновляет доступную подпись и останавливает тики после завершения или отмены.</summary>
    void SyncDisplay()
    {
        tick.IsEnabled = model.IsVisible && !model.Completed;
        value.Foreground = model.Completed ? Brush.Parse("#FF9A82") : GuestPortalUi.Ink;
        var label = model.Completed ? "Закрыть таймер" : "Остановить таймер";
        ToolTip.SetTip(close, label);
        AutomationProperties.SetName(close, label);
    }

    /// <summary>Связывает время показа отдельного окна с видимостью уведомления.</summary>
    void SyncNotice()
    {
        finished.IsEnabled = model.ShowNotice;
        notify(model.ShowNotice);
    }
}
