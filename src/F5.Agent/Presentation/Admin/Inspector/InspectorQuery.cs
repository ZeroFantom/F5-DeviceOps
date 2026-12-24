using F5.Shared;
using System.Globalization;
using Defaults = F5.Shared.DeviceOpsDefaults.Agent.Inspector;

namespace F5.AgentInternal;

/// <summary>Строка для локальных списков ПО, игр, устройств и журнала.</summary>
internal sealed record InspectorItem(string Name, string Group, string State, string Description);

/// <summary>Порядок элементов соответствует вариантам списка сортировки.</summary>
internal enum InspectorOrder { Original, NameAscending, NameDescending, MetricDescending, MetricAscending }

/// <summary>Вычисляет страницу поверх снимка без изменения исходного порядка элементов.</summary>
internal static class InspectorQuery
{
    static readonly StringComparer Names = StringComparer.Create(CultureInfo.GetCultureInfo("ru-RU"), true);

    /// <summary>Видимая часть результата, число совпадений, индекс с нуля и общее число страниц.</summary>
    internal sealed record Page<T>(T[] Items, int Total, int Index, int Pages);

    /// <summary>Применяет категорию и поиск до сортировки. При сокращении списка выбирает последнюю доступную страницу.</summary>
    internal static Page<T> Read<T>(IEnumerable<T> source, Func<T, string> searchable, Func<T, string> name,
        Func<T, bool> filter, string? query, InspectorOrder order, Func<T, long>? metric, int index, int size)
    {
        size = Math.Clamp(size, 1, Defaults.MaxPageSize);
        var term = query?.Trim() ?? "";
        var rows = source.Where(x => filter(x) && (term.Length == 0 ||
            searchable(x).Contains(term, StringComparison.OrdinalIgnoreCase)));

        rows = order switch
        {
            InspectorOrder.NameAscending => rows.OrderBy(name, Names),
            InspectorOrder.NameDescending => rows.OrderByDescending(name, Names),
            InspectorOrder.MetricDescending when metric != null => rows.OrderByDescending(metric).ThenBy(name, Names),
            InspectorOrder.MetricAscending when metric != null => rows.OrderBy(metric).ThenBy(name, Names),
            _ => rows
        };
        var all = rows.ToArray();
        var pages = Math.Max(1, (all.Length + size - 1) / size);
        index = Math.Clamp(index, 0, pages - 1);
        return new(all.Skip(index * size).Take(size).ToArray(), all.Length, index, pages);
    }

    /// <summary>Проверяет контракт запроса и его использование в окне без запуска графической оболочки.</summary>
    internal static void SelfTest() => InspectorTests.Run();
}
