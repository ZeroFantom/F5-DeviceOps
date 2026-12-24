using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Defaults = F5.Shared.DeviceOpsDefaults.Agent.Inspector;

namespace F5.AgentInternal;

/// <summary>Единая панель фильтров, навигации и выбора строки для локальных списков администратора.</summary>
internal sealed class PagedInspector<T> where T : class
{
    readonly InspectorViewModel<T> model;
    readonly TextBox query = new() { Watermark = "Поиск по списку", MinWidth = 150, MinHeight = 38 };
    readonly ComboBox filter = new() { MinWidth = 130, MinHeight = 38 };
    readonly ComboBox sort = new() { MinWidth = 130, MinHeight = 38 };
    readonly ComboBox size = new() { MinWidth = 80, MinHeight = 38 };
    readonly ListBox list = new() { MinHeight = 95, MaxHeight = 310 };
    bool updating;

    internal Control View { get; }
    internal T? Selected => model.Selected;
    internal event Action? SelectionChanged;

    /// <summary>Добавляет сортировку по метрике только для списков, у которых она определена.</summary>
    internal PagedInspector(Func<T, string> name, Func<T, string> description, Func<T, string> group,
        Func<T, string>? searchable = null, Func<T, long>? metric = null, string metricLabel = "Значение")
    {
        model = new(name, description, group, searchable, metric);
        var order = new List<string> { "Исходный порядок", "Название А–Я", "Название Я–А" };
        if (metric != null)
        {
            order.Add(metricLabel + " ↓");
            order.Add(metricLabel + " ↑");
        }
        sort.ItemsSource = order;
        sort.SelectedIndex = 0;
        size.ItemsSource = Defaults.PageSizes;
        size.SelectedItem = Defaults.DefaultPageSize;
        size.Margin = new(0, 0, 6, 6);

        var info = new TextBlock { Foreground = Brush.Parse("#A9A4BA"), TextWrapping = TextWrapping.Wrap };
        info.Display(TextBlock.TextProperty, model, nameof(model.Info));
        var prev = Ui.Button("Назад");
        var next = Ui.Button("Далее");
        prev.Command = model.Previous;
        next.Command = model.Next;

        var controls = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var control in new Control[] { query, filter, sort })
        {
            control.Margin = new Thickness(0, 0, 6, 6);
            controls.Children.Add(control);
        }
        var paging = new WrapPanel { Orientation = Orientation.Horizontal, Children = { prev, next, size } };
        View = new Border
        {
            DataContext = model,
            Background = Brush.Parse("#1B1A2A"),
            BorderBrush = Brush.Parse("#38334B"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(12),
            Child = new StackPanel { Spacing = 8, Children = { controls, list, info, paging } }
        };

        model.PageChanged += Render;
        query.TextChanged += (_, _) => Changed();
        filter.SelectionChanged += (_, _) => Changed();
        sort.SelectionChanged += (_, _) => Changed();
        size.SelectionChanged += (_, _) => Changed();
        list.SelectionChanged += (_, _) =>
        {
            if (updating) return;
            model.Select(list.SelectedIndex);
            SelectionChanged?.Invoke();
        };
        Render();
    }

    /// <summary>Передаёт модели снимок новых данных.</summary>
    internal void SetItems(IEnumerable<T> items) => model.SetItems(items);

    /// <summary>Очищает поисковый запрос и скрывает сведения предыдущего сеанса.</summary>
    internal void Clear()
    {
        updating = true;
        try
        {
            query.Text = "";
            sort.SelectedIndex = 0;
        }
        finally { updating = false; }
        model.Clear();
    }

    /// <summary>Отделяет пользовательский ввод от событий программной замены данных.</summary>
    void Changed()
    {
        if (updating) return;
        model.Filter(query.Text, filter.SelectedIndex, (InspectorOrder)sort.SelectedIndex,
            size.SelectedItem is int n ? n : Defaults.DefaultPageSize);
    }

    /// <summary>Снимает выбор при переходе страницы и уведомляет владельца о сбросе подтверждения.</summary>
    void Render()
    {
        updating = true;
        try
        {
            filter.ItemsSource = model.Categories;
            filter.SelectedIndex = model.CategoryIndex;
            list.SelectedIndex = -1;
            list.ItemsSource = model.Rows;
        }
        finally { updating = false; }
        SelectionChanged?.Invoke();
    }
}
