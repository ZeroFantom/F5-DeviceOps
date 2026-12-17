using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;

namespace F5.LinuxAgent;

// The default theme animates from our opaque surface to a translucent white overlay.
// Keep the template and all its visual states on one opaque palette instead.
internal static class StationButtons {
    static readonly ControlTheme Card = Theme("#1D202C", "#282C3D", "#181B27", "#333749");
    static readonly ControlTheme Featured = Theme("#29253F", "#363051", "#231F37", "#7965BA");
    static readonly ControlTheme Standard = Theme("#2B3041", "#394058", "#212638", "#454C62");
    static readonly ControlTheme Accent = Theme("#C3B5FF", "#D5CAFF", "#AD97F5", "#C3B5FF", "#1C1732");

    static ControlTheme Theme(string fill, string over, string down, string line, string ink = "#F5F5FA") {
        var template = new FuncControlTemplate<Button>((button, scope) => {
            var presenter = new ContentPresenter {
                Name = "PART_ContentPresenter",
                [!ContentPresenter.ContentProperty] = button[!ContentControl.ContentProperty],
                [!ContentPresenter.BackgroundProperty] = button[!Button.BackgroundProperty],
                [!ContentPresenter.BorderBrushProperty] = button[!Button.BorderBrushProperty],
                [!ContentPresenter.BorderThicknessProperty] = button[!Button.BorderThicknessProperty],
                [!ContentPresenter.CornerRadiusProperty] = button[!Button.CornerRadiusProperty],
                [!ContentPresenter.PaddingProperty] = button[!Button.PaddingProperty],
                [!ContentPresenter.HorizontalContentAlignmentProperty] = button[!Button.HorizontalContentAlignmentProperty],
                VerticalContentAlignment = VerticalAlignment.Center
            };
            scope.Register(presenter.Name, presenter);
            return presenter;
        });
        return new ControlTheme(typeof(Button)) {
            Setters = {
                new Setter(Button.TemplateProperty, template),
                new Setter(Button.ForegroundProperty, Brush.Parse(ink)),
                new Setter(Button.BackgroundProperty, Brush.Parse(fill)),
                new Setter(Button.BorderBrushProperty, Brush.Parse(line)),
                new Setter(Button.BorderThicknessProperty, new Thickness(1))
            },
            Children = {
                new Style(s => s.Nesting().Class(":pointerover")) {
                    Setters = { new Setter(Button.BackgroundProperty, Brush.Parse(over)),
                        new Setter(Button.BorderBrushProperty, Brush.Parse("#9382CF")) }
                },
                new Style(s => s.Nesting().Class(":pressed")) {
                    Setters = { new Setter(Button.BackgroundProperty, Brush.Parse(down)) }
                },
                new Style(s => s.Nesting().Class(":disabled")) {
                    Setters = { new Setter(Button.OpacityProperty, 0.6) }
                }
            }
        };
    }

    static Button Create(ControlTheme theme, object content, Thickness padding, double radius) => new() {
        Content = content, Theme = theme, Padding = padding, CornerRadius = new(radius),
        FocusAdorner = new FuncTemplate<Control>(() => new Border {
            BorderBrush = Brush.Parse("#E1D9FF"), BorderThickness = new(2), IsHitTestVisible = false,
            CornerRadius = new(radius)
        }),
        HorizontalContentAlignment = HorizontalAlignment.Center,
        Transitions = new Transitions {
            new BrushTransition { Property = Button.BackgroundProperty, Duration = TimeSpan.FromMilliseconds(95) },
            new BrushTransition { Property = Button.BorderBrushProperty, Duration = TimeSpan.FromMilliseconds(95) }
        }
    };
    internal static Button Action(string label, bool primary = false) =>
        Create(primary ? Accent : Standard, label, new(14, 9), 8);
    internal static Button Mode(Control content, bool primary) {
        var button = Create(primary ? Featured : Card, content, new(20, 14), 14);
        button.HorizontalAlignment = button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        button.MinHeight = 91;
        return button;
    }
}
