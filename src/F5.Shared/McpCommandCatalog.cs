using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace F5.Shared;

/// <summary>Метаданные MCP. Не предоставляют полномочий на исполнение.</summary>
[AttributeUsage(AttributeTargets.Field, AllowMultiple=false)]
public sealed class McpCommandAttribute(string name, string description) : Attribute
{
    public string Name { get; } = name;
    public string Description { get; } = description;
    public string? Argument { get; init; }
    public bool NetworkRequired { get; init; }
    public McpArgumentKind ArgumentKind { get; init; }
    public McpRisk Risk { get; init; } = McpRisk.ChangesState;
}

public enum McpArgumentKind { None, Text, HttpsUrl, RgbColor, Structured }
public enum McpRisk { ChangesState, NetworkChange, ReadOnly }

/// <summary>Каталог только явно перечисленных команд; не сканирует сборки и не вызывает методы.</summary>
public static class McpCommandCatalog
{
    public sealed record Descriptor(string Name,string Description,string? Argument,bool NetworkRequired,McpArgumentKind ArgumentKind,McpRisk Risk)
    {
        public bool Matches(JsonElement values,string? approved) =>
            ArgumentKind!=McpArgumentKind.Structured && values.ValueKind==JsonValueKind.Object &&
            (Argument is null ? approved is null && !values.EnumerateObject().Any() :
                values.EnumerateObject().Count()==1 && values.TryGetProperty(Argument,out var value) &&
                value.ValueKind==JsonValueKind.String && approved!=null && value.GetString()==approved);
        object ArgumentSchema()=>ArgumentKind switch {
            McpArgumentKind.HttpsUrl=>new {type="string",format="uri",description="Публичный HTTPS URL"},
            McpArgumentKind.RgbColor=>new {type="string",pattern="^#[0-9A-Fa-f]{6}$"},
            _=>new {type="string"}
        };
        public object Tool() => ArgumentKind==McpArgumentKind.Structured ? throw new InvalidOperationException("Explicit structured schema required") : Describe(new { type="object",
                properties=Argument is {} arg ? new Dictionary<string,object>{{arg,ArgumentSchema()}} : new Dictionary<string,object>(),
                required=Argument is {} required ? new[]{required} : Array.Empty<string>(), additionalProperties=false });
        public object Tool(object structuredSchema) => ArgumentKind==McpArgumentKind.Structured && structuredSchema!=null
            ? Describe(structuredSchema) : throw new InvalidOperationException("Unexpected structured schema");
        object Describe(object inputSchema)=>new { name=Name, description=Description,inputSchema,
            annotations=new { readOnlyHint=Risk==McpRisk.ReadOnly, destructiveHint=Risk!=McpRisk.ReadOnly, idempotentHint=false, openWorldHint=true } };
    }

    public static Descriptor[] Read<T>() where T:struct,Enum
    {
        var seen=new HashSet<string>(StringComparer.Ordinal);
        return typeof(T).GetFields(BindingFlags.Public|BindingFlags.Static).Select(field =>
        {
            var a=field.GetCustomAttribute<McpCommandAttribute>() ?? throw new InvalidOperationException("Missing MCP metadata");
            if(!Regex.IsMatch(a.Name,@"\A[a-z][a-z0-9_]{0,63}\z") || !seen.Add(a.Name) ||
                string.IsNullOrWhiteSpace(a.Description) ||
                !Enum.IsDefined(a.ArgumentKind) || !Enum.IsDefined(a.Risk) ||
                (a.Argument==null)!=(a.ArgumentKind is McpArgumentKind.None or McpArgumentKind.Structured) ||
                (a.Argument!=null&&!Regex.IsMatch(a.Argument,@"\A[a-z][a-z0-9_]{0,63}\z")))
                throw new InvalidOperationException("Invalid or duplicate MCP metadata");
            return new Descriptor(a.Name,a.Description,a.Argument,a.NetworkRequired,a.ArgumentKind,a.Risk);
        }).ToArray();
    }
}
