using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace F5.AgentInternal;

/// <summary>Извещает представление о смене значения, пропуская повторные снимки состояния.</summary>
internal abstract class ObservableObject : INotifyPropertyChanging, INotifyPropertyChanged
{
    public event PropertyChangingEventHandler? PropertyChanging;
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>При реальном изменении публикует старое и новое состояния в порядке Changing, Changed.</summary>
    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? property = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return false;

        PropertyChanging?.Invoke(this, new PropertyChangingEventArgs(property));
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
        return true;
    }
}
