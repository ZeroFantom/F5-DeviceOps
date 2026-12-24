using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
namespace F5.Shared;

// Share only validated game settings. No host, port, password, account, filesystem or executable command fields.
/// <summary>Переносит проверенные настройки комнаты без учётных данных, адресов и команд запуска.</summary>
public static class GuestPresetExchange {
    /// <summary>Верхняя граница размера переносимого JSON в байтах UTF-8.</summary>
    public const int Limit=4096;
    /// <summary>Версия формата, идентификатор игры и переносимые параметры матча.</summary>
    public sealed record Portable(int Schema,string Game,GuestGamePreset Preset);
    static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web){UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,PropertyNameCaseInsensitive=false,MaxDepth=12,WriteIndented=true};
    /// <summary>Сериализует проверенный набор настроек и ограничивает размер результата в UTF-8.</summary>
    public static string Export(string game,GuestGamePreset preset){
        if(!GuestGamePresets.Valid(game,preset))throw new InvalidDataException("Недопустимый пресет.");
        var text=JsonSerializer.Serialize(new Portable(1,game,preset),Json);
        if(Encoding.UTF8.GetByteCount(text)>Limit)throw new InvalidDataException("Пресет слишком большой.");
        return text;
    }
    /// <summary>Обходит вложенные объекты и массивы, отклоняя повторяющиеся имена полей в каждом объекте.</summary>
    static void Check(JsonElement e){
        if(e.ValueKind==JsonValueKind.Object){var names=new HashSet<string>(StringComparer.Ordinal);foreach(var p in e.EnumerateObject()){if(!names.Add(p.Name))throw new InvalidDataException("Повторяющееся поле.");Check(p.Value);}}
        if(e.ValueKind==JsonValueKind.Array)foreach(var x in e.EnumerateArray())Check(x);
    }
    /// <summary>Загружает набор только при допустимых размере, структуре JSON, версии и параметрах игры.</summary>
    public static Portable Import(string? text){
        if(string.IsNullOrWhiteSpace(text)||text.Length>Limit||Encoding.UTF8.GetByteCount(text)>Limit)throw new InvalidDataException("Недопустимый размер.");
        using var doc=JsonDocument.Parse(text,new JsonDocumentOptions{MaxDepth=12});Check(doc.RootElement);
        var p=JsonSerializer.Deserialize<Portable>(text,Json);
        if(p==null||p.Schema!=1||!GuestGamePresets.Valid(p.Game,p.Preset))throw new InvalidDataException("Недопустимый пресет.");
        return p;
    }
    /// <summary>Проверяет перенос настроек поддерживаемых игр и отказ при нарушении формата.</summary>
    public static void SelfTest(){
        foreach(var game in new[]{"cs2","minecraft","dota2","gta6"}){
            var original=Export(game,GuestGamePresets.Default(game));var result=Import(original);
            if(result.Game!=game||Export(result.Game,result.Preset)!=original)throw new InvalidOperationException("Preset roundtrip failed");
            foreach(var bad in new[]{original.Replace("\"schema\": 1","\"schema\": 2"),original.Replace("\"schema\": 1","\"schema\": 1, \"password\": \"abc\""),original.Replace("\"schema\": 1","\"schema\": 1, \"schema\": 1"),new string('x',Limit+1)}){
                bool rejected=false;try{Import(bad);}catch(Exception ex) when(ex is JsonException or InvalidDataException){rejected=true;}if(!rejected)throw new InvalidOperationException("Invalid preset accepted");
            }
        }
        Console.WriteLine("PASS: portable game settings roundtrip, strict schema, secret fields rejected");
    }
}
