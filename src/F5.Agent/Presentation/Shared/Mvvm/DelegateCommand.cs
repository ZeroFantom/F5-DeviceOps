using System.Windows.Input;

namespace F5.AgentInternal;

/// <summary>Синхронная команда для локальных действий, доступность которых определяет модель представления.</summary>
internal sealed class DelegateCommand(Action execute, Func<bool>? available = null) : ICommand
{
    public event EventHandler? CanExecuteChanged;

    /// <summary>Возвращает актуальную доступность действия независимо от состояния кнопки.</summary>
    public bool CanExecute(object? parameter) => available?.Invoke() ?? true;

    /// <summary>Повторно проверяет условие, в том числе при вызове с клавиатуры.</summary>
    public void Execute(object? parameter)
    {
        if (CanExecute(parameter))
            execute();
    }

    /// <summary>Просит подписанные элементы управления повторно проверить доступность команды.</summary>
    internal void Refresh() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}
