using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;

namespace F5.AgentInternal;

// Fluent's pointer/focus styles replace the entire presenter brush and text color.
// Keep the assigned surface (including gradients and the selected menu item) under
// a single, non-interactive feedback layer. Keyboard focus stays with Avalonia.
internal static class AgentButtonTheme {
    internal static readonly ControlTheme Shared=Create();

    static ControlTheme Create(){
        var theme=new ControlTheme(typeof(Button));
        theme.Setters.Add(new Setter(Button.TemplateProperty,new FuncControlTemplate<Button>(Template)));
        theme.Children.Add(new Style(s=>s.Nesting().Template().Name("Feedback")){
            Setters={new Setter(Border.BackgroundProperty,Brushes.Transparent)}});
        void Overlay(string state,string color)=>theme.Children.Add(
            new Style(s=>s.Nesting().Class(state).Template().Name("Feedback")){
                Setters={new Setter(Border.BackgroundProperty,Brush.Parse(color))}});
        Overlay(":pointerover","#1AF2EEFF");
        Overlay(":pressed","#3604050E");
        Overlay(":disabled","#0004050E");
        theme.Children.Add(new Style(s=>s.Nesting().Class(":disabled").Template().Name("Surface")){
            Setters={new Setter(Visual.OpacityProperty,.65)}});
        return theme;
    }

    static Control Template(Button _,INameScope scope){
        var presenter=new ContentPresenter{
            Name="PART_ContentPresenter",RecognizesAccessKey=true,
            [!ContentPresenter.ContentProperty]=new TemplateBinding(Button.ContentProperty),
            [!ContentPresenter.ContentTemplateProperty]=new TemplateBinding(Button.ContentTemplateProperty),
            [!ContentPresenter.HorizontalContentAlignmentProperty]=new TemplateBinding(Button.HorizontalContentAlignmentProperty),
            [!ContentPresenter.VerticalContentAlignmentProperty]=new TemplateBinding(Button.VerticalContentAlignmentProperty),
            [!ContentPresenter.PaddingProperty]=new TemplateBinding(Button.PaddingProperty),
            [!ContentPresenter.BorderThicknessProperty]=new TemplateBinding(Button.BorderThicknessProperty),
            [!ContentPresenter.BorderBrushProperty]=new TemplateBinding(Button.BorderBrushProperty),
            [!ContentPresenter.CornerRadiusProperty]=new TemplateBinding(Button.CornerRadiusProperty)
        };
        scope.Register(presenter.Name,presenter);
        var fill=new Border{Name="Fill",
            [!Border.BackgroundProperty]=new TemplateBinding(Button.BackgroundProperty),
            [!Border.CornerRadiusProperty]=new TemplateBinding(Button.CornerRadiusProperty)
        };
        var overlay=new Border{
            Name="Feedback",IsHitTestVisible=false,
            [!Border.CornerRadiusProperty]=new TemplateBinding(Button.CornerRadiusProperty),
            Transitions=new Transitions{new BrushTransition{Property=Border.BackgroundProperty,Duration=TimeSpan.FromMilliseconds(85)}}
        };
        return new Grid{Name="Surface",Children={fill,overlay,presenter}};
    }

    // Exercise the real template and selectors without opening an Agent window.
    internal static void SelfTest(){
        foreach(var button in new[]{GuestPortalUi.Button("Login",true),GuestPortalUi.Button("Back",quiet:true),
                                    Ui.ActionButton("Setup",true,true),Ui.Button("Send")}){
            button.ApplyStyling();button.ApplyTemplate();
            var parts=button.GetVisualDescendants().OfType<Control>().ToArray();
            foreach(var part in parts)part.ApplyStyling();
            var fill=parts.OfType<Border>().Single(x=>x.Name=="Fill");
            var feedback=parts.OfType<Border>().Single(x=>x.Name=="Feedback");
            var presenter=parts.OfType<ContentPresenter>().Single();
            void State(string state,bool active,bool tinted){
                ((IPseudoClasses)button.Classes).Set(state,active);
                if(fill.Background!=button.Background||presenter.Foreground!=button.Foreground||
                   presenter.Background!=null||feedback.IsHitTestVisible||feedback.Background is not ISolidColorBrush brush||
                   brush.Color.A>64||(brush.Color.A>0)!=tinted)
                    throw new InvalidOperationException("Agent button palette changed in "+state);
            }
            State(":pointerover",true,true);State(":pressed",true,true);
            State(":pressed",false,true);State(":pointerover",false,false);
            button.Background=NeonUi.Violet;button.Foreground=NeonUi.Canvas;
            State(":focus-visible",true,false);State(":disabled",true,false);
        }
        Console.WriteLine("PASS: button hover, press, focus, disabled and dynamic palettes");
    }
}
