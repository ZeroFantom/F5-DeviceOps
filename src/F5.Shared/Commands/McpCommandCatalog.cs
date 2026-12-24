using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace F5.Shared;

/// <summary>Метаданные MCP. Не предоставляют полномочий на исполнение.</summary>
[AttributeUsage(AttributeTargets.Field, AllowMultiple = false)]
public sealed class McpCommandAttribute(string name, string description) : Attribute
{
    /// <summary>Уникальное имя инструмента для обращения из клиента MCP.</summary>
    public string Name { get; } = name;
    /// <summary>Описание назначения инструмента, передаваемое клиенту вместе со схемой.</summary>
    public string Description { get; } = description;
    /// <summary>Имя единственного строкового параметра для простых запросов.</summary>
    public string? Argument { get; init; }
    /// <summary>Признак зависимости инструмента от сетевого подключения.</summary>
    public bool NetworkRequired { get; init; }
    /// <summary>Формат аргумента, определяющий правила проверки входных данных.</summary>
    public McpArgumentKind ArgumentKind { get; init; }
    /// <summary>Категория воздействия, которую клиент показывает перед использованием инструмента.</summary>
    public McpRisk Risk { get; init; } = McpRisk.ChangesState;
}

/// <summary>Форма аргумента инструмента, по которой строится схема входного JSON.</summary>
public enum McpArgumentKind
{
    /// <summary>Инструмент не принимает аргументов.</summary>
    None,
    /// <summary>Параметр содержит текст.</summary>
    Text,
    /// <summary>Параметр содержит адрес с протоколом HTTPS.</summary>
    HttpsUrl,
    /// <summary>Параметр задаёт цвет в формате RGB.</summary>
    RgbColor,
    /// <summary>Запрос проверяется по отдельной схеме со структурированными данными.</summary>
    Structured
}

/// <summary>Характер воздействия инструмента для подсказок клиенту MCP.</summary>
public enum McpRisk
{
    /// <summary>Инструмент может изменить состояние приложения или станции.</summary>
    ChangesState,
    /// <summary>Инструмент может изменить сетевое подключение.</summary>
    NetworkChange,
    /// <summary>Инструмент предназначен для чтения данных без изменений.</summary>
    ReadOnly
}

/// <summary>Каталог только явно перечисленных команд; не сканирует сборки и не вызывает методы.</summary>
public static class McpCommandCatalog
{
    /// <summary>Описание одного инструмента с именем, ограничениями аргумента и признаками воздействия.</summary>
    public sealed record Descriptor(
        string Name,
        string Description,
        string? Argument,
        bool NetworkRequired,
        McpArgumentKind ArgumentKind,
        McpRisk Risk)
    {
        /// <summary>Сверяет число, имя и строковое значение аргументов с подтверждённым запросом. Структурные данные проверяются отдельно.</summary>
        public bool Matches(JsonElement values, string? approved) =>
            ArgumentKind != McpArgumentKind.Structured && values.ValueKind == JsonValueKind.Object &&
            (Argument is null ? approved is null &&
            !values.EnumerateObject().Any() : values.EnumerateObject().Count() == 1 &&
            values.TryGetProperty(Argument, out var value) && value.ValueKind == JsonValueKind.String && approved != null &&
            value.GetString() == approved);

        /// <summary>Выбирает схему строки, HTTPS-адреса или цвета RGB для простого аргумента.</summary>
        object ArgumentSchema() => ArgumentKind switch
        {
            McpArgumentKind.HttpsUrl => new
            {
                type = "string",
                format = "uri",
                description = "Публичный HTTPS URL"
            },
            McpArgumentKind.RgbColor => new
            {
                type = "string",
                pattern = "^#[0-9A-Fa-f]{6}$"
            },
            _ => new
            {
                type = "string"
            }
        };

        /// <summary>Строит описание инструмента для клиента MCP с проверкой соответствия схемы типу аргумента.</summary>
        public object Tool() =>
            ArgumentKind == McpArgumentKind.Structured ? throw new InvalidOperationException("Explicit structured schema required") : Describe(new { type = "object", properties = Argument is { } arg ? new Dictionary<string, object> { { arg, ArgumentSchema() } } : new Dictionary<string, object>(), required = Argument is { } required ? new[] { required } : Array.Empty<string>(), additionalProperties = false });

        /// <summary>Строит описание инструмента для клиента MCP с проверкой соответствия схемы типу аргумента.</summary>
        public object Tool(object structuredSchema) =>
            ArgumentKind == McpArgumentKind.Structured &&
            structuredSchema != null ? Describe(structuredSchema) : throw new InvalidOperationException("Unexpected structured schema");

        /// <summary>Дополняет схему именем инструмента, пояснением и подсказками о возможных изменениях.</summary>
        object Describe(object inputSchema) => new
        {
            name = Name,
            description = Description,
            inputSchema,
            annotations = new
            {
                readOnlyHint = Risk == McpRisk.ReadOnly,
                destructiveHint = Risk != McpRisk.ReadOnly,
                idempotentHint = false,
                openWorldHint = true
            }
        };
    }

    /// <summary>Читает атрибуты указанного перечисления и отклоняет пропуски, дубли имён и противоречивые описания.</summary>
    public static Descriptor[] Read<T>()
        where T : struct, Enum
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return typeof(T).GetFields(BindingFlags.Public | BindingFlags.Static).Select(field =>
        {
            var a = field.GetCustomAttribute<McpCommandAttribute>() ?? throw new InvalidOperationException("Missing MCP metadata");
            if (!Regex.IsMatch(a.Name, @"\A[a-z][a-z0-9_]{0,63}\z") || !seen.Add(a.Name) ||
                string.IsNullOrWhiteSpace(a.Description) || !Enum.IsDefined(a.ArgumentKind) || !Enum.IsDefined(a.Risk) ||
                (a.Argument == null) != (a.ArgumentKind is McpArgumentKind.None or McpArgumentKind.Structured) ||
                (a.Argument != null && !Regex.IsMatch(a.Argument, @"\A[a-z][a-z0-9_]{0,63}\z")))
                throw new InvalidOperationException("Invalid or duplicate MCP metadata");
            return new Descriptor(a.Name, a.Description, a.Argument, a.NetworkRequired, a.ArgumentKind, a.Risk);
        }).ToArray();
    }
}
