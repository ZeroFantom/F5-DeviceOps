using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Portal = F5.AgentInternal.GuestPortalUi;

namespace F5.AgentInternal;

internal sealed partial class GuestExperience
{
    /// <summary>Limits a guest window in logical units and keeps all actions reachable on short displays.</summary>
    static void FitGameWindow(Window window, Control content)
    {
        if (window.Screens.Primary is { Scaling: > 0 } screen)
        {
            window.Width = Math.Min(window.Width, Math.Max(1, screen.WorkingArea.Width / screen.Scaling - 32));
            window.MaxHeight = Math.Max(1, screen.WorkingArea.Height / screen.Scaling - 32);
        }

        window.Height = double.NaN;
        window.SizeToContent = SizeToContent.Height;
        window.Content = new Border
        {
            Background = Portal.Panel,
            BorderBrush = NeonUi.Line,
            BorderThickness = new(1),
            CornerRadius = new(18),
            Padding = new(20, 16),
            Child = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = content
            }
        };
    }

    /// <summary>Creates a non-activating prompt. The caller owns consent, session checks and expiry.</summary>
    static Window GtaDialog(string section, params Control[] children)
    {
        var window = WindowBase(508, 300, true);
        window.Title = "F5 · GTA 6";
        window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var body = new StackPanel { Spacing = 12 };
        body.Children.Add(Portal.Text("GTA 6   /   " + section, 13, Brush.Parse("#71E0C4"), true));
        foreach (var child in children)
            body.Children.Add(child);
        FitGameWindow(window, body);
        window.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || e.Handled) return;
            e.Handled = true;
            window.Close();
        };
        return window;
    }
}
