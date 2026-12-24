using Avalonia;
using Avalonia.Data;

namespace F5.AgentInternal;

/// <summary>Односторонние привязки для представлений, создаваемых в коде Avalonia.</summary>
internal static class ViewBindings
{
    /// <summary>Задаёт явный источник, чтобы перенос виджета между страницами не менял его модель.</summary>
    internal static void Display(this AvaloniaObject target, AvaloniaProperty property,
        ObservableObject model, string member)
    {
        target.Bind(property, new Binding(member, BindingMode.OneWay) { Source = model });
    }
}
