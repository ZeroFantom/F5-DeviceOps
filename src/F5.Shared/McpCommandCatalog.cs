using System.Reflection;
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
}

/// <summary>Каталог только явно перечисленных команд; не сканирует сборки и не вызывает методы.</summary>
public static class McpCommandCatalog
{
    public sealed record Descriptor(string Name,string Description,string? Argument,bool NetworkRequired)
    {
        public object Tool() => new { name=Name, description=Description,
            inputSchema=new { type="object",
                properties=Argument is {} arg ? new Dictionary<string,object>{{arg,new{type="string"}}} : new Dictionary<string,object>(),
                required=Argument is {} required ? new[]{required} : Array.Empty<string>(), additionalProperties=false },
            annotations=new { readOnlyHint=false, destructiveHint=true, idempotentHint=false, openWorldHint=true } };
    }

    public static Descriptor[] Read<T>() where T:struct,Enum
    {
        var seen=new HashSet<string>(StringComparer.Ordinal);
        return typeof(T).GetFields(BindingFlags.Public|BindingFlags.Static).Select(field =>
        {
            var a=field.GetCustomAttribute<McpCommandAttribute>() ?? throw new InvalidOperationException("Missing MCP metadata");
            if(!Regex.IsMatch(a.Name,@"\A[a-z][a-z0-9_]{0,63}\z") || !seen.Add(a.Name) ||
                string.IsNullOrWhiteSpace(a.Description) ||
                (a.Argument!=null&&!Regex.IsMatch(a.Argument,@"\A[a-z][a-z0-9_]{0,63}\z")))
                throw new InvalidOperationException("Invalid or duplicate MCP metadata");
            return new Descriptor(a.Name,a.Description,a.Argument,a.NetworkRequired);
        }).ToArray();
    }
}
