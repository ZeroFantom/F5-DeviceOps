using Defaults = F5.Shared.DeviceOpsDefaults.Agent.Inspector;

namespace F5.AgentInternal;

/// <summary>
/// Хранит фильтр и выбор одного списка. При любом обновлении результатов прежняя строка
/// становится недействительной, даже если на её месте появился процесс с тем же именем.
/// </summary>
internal sealed class InspectorViewModel<T> : ObservableObject where T : class
{
    readonly Func<T, string> name;
    readonly Func<T, string> description;
    readonly Func<T, string> group;
    readonly Func<T, string> searchable;
    readonly Func<T, long>? metric;
    T[] source = [];
    InspectorQuery.Page<T> page = new([], 0, 0, 1);
    string query = "";
    string? category;
    InspectorOrder order;
    int pageSize = Defaults.DefaultPageSize;
    string info = "";
    T? selected;

    public string Info { get => info; private set => Set(ref info, value); }
    public T? Selected { get => selected; private set => Set(ref selected, value); }
    public DelegateCommand Previous { get; }
    public DelegateCommand Next { get; }
    public string[] Categories { get; private set; } = [Defaults.AllCategories];
    public int CategoryIndex => category == null ? 0 : Array.IndexOf(Categories, category, 1);
    public string[] Rows { get; private set; } = [];

    /// <summary>Сообщает о замене строк, в том числе при обновлении снимка без изменения их количества.</summary>
    internal event Action? PageChanged;

    /// <summary>Принимает правила отображения конкретного типа записи и создаёт команды навигации.</summary>
    internal InspectorViewModel(Func<T, string> name, Func<T, string> description, Func<T, string> group,
        Func<T, string>? searchable = null, Func<T, long>? metric = null)
    {
        this.name = name;
        this.description = description;
        this.group = group;
        this.searchable = searchable ?? description;
        this.metric = metric;
        Previous = new(() => Refresh(page.Index - 1), () => page.Index > 0);
        Next = new(() => Refresh(page.Index + 1), () => page.Index + 1 < page.Pages);
        Refresh(0);
    }

    /// <summary>Пересобирает категории, сохраняя текущую только пока в ней есть записи.</summary>
    internal void SetItems(IEnumerable<T> items)
    {
        source = items.ToArray();
        var names = source.Select(group)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase);
        Categories = [Defaults.AllCategories, .. names];
        if (category != null)
            category = Categories.Skip(1).FirstOrDefault(x => string.Equals(x, category, StringComparison.OrdinalIgnoreCase));
        Refresh(page.Index);
    }

    /// <summary>Забывает данные и текст поиска при блокировке административного сеанса.</summary>
    internal void Clear()
    {
        query = "";
        category = null;
        order = InspectorOrder.Original;
        SetItems([]);
    }

    /// <summary>Изменение поиска, категории, размера или сортировки всегда возвращает на первую страницу.</summary>
    internal void Filter(string? search, int groupIndex, InspectorOrder sort, int size)
    {
        query = search ?? "";
        category = groupIndex > 0 && groupIndex < Categories.Length ? Categories[groupIndex] : null;
        order = sort;
        pageSize = Defaults.PageSizes.Contains(size) ? size : Defaults.DefaultPageSize;
        Refresh(0);
    }

    /// <summary>Разрешает ссылку на элемент только по индексу в текущей видимой странице.</summary>
    internal void Select(int index) =>
        Selected = index >= 0 && index < page.Items.Length ? page.Items[index] : null;

    /// <summary>Сбрасывает подтверждение действия до публикации результатов нового запроса.</summary>
    void Refresh(int index)
    {
        Selected = null;
        bool Include(T item) => category == null || string.Equals(group(item), category, StringComparison.OrdinalIgnoreCase);
        page = InspectorQuery.Read(source, searchable, name, Include, query, order, metric, index, pageSize);
        Rows = page.Items.Select(description).ToArray();
        var offset = page.Index * pageSize;
        var range = page.Total == 0
            ? source.Length == 0 ? "Нет данных" : "Нет совпадений"
            : $"{offset + 1}–{offset + Rows.Length} из {page.Total} · страница {page.Index + 1}/{page.Pages}";
        Info = $"{range} · всего {source.Length}";
        Previous.Refresh();
        Next.Refresh();
        PageChanged?.Invoke();
    }
}
