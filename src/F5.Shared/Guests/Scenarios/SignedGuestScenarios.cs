using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace F5.Shared;

// Guest navigation only. No package installers, filesystem paths, commands or arbitrary selectors.
/// <summary>Определяет формат линейных гостевых сценариев и проверку их происхождения.</summary>
public static class SignedGuestScenarios {
    /// <summary>Версия формата линейного гостевого сценария.</summary>
    public const int Schema=1;
    /// <summary>Ограничение размера сериализованного сценария в байтах.</summary>
    public const int MaxBytes=16*1024;
    /// <summary>Одно разрешённое действие в диалоге из каталога.</summary>
    public sealed record Step(string Kind,string Name);
    /// <summary>Неподписанная последовательность шагов для проверки редактором.</summary>
    public sealed record Draft(int Schema,string Id,string Name,string Dialog,DateTimeOffset IssuedAt,DateTimeOffset ExpiresAt,Step[] Steps);
    /// <summary>Пакет шагов с подписью издателя.</summary>
    public sealed record Envelope(Draft Scenario,string KeyId,string Signature);
    static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web){PropertyNameCaseInsensitive=false,UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,MaxDepth=12};
    static readonly Regex IdPattern=new(@"\A[a-z0-9][a-z0-9-]{2,47}\z",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
    static bool NameValid(string? name)=>name is {Length:>=1 and <=80}&&name.Trim()==name&&!name.Any(c=>char.IsControl(c)||char.IsSurrogate(c)||char.GetUnicodeCategory(c)==UnicodeCategory.Format);
    /// <summary>Проверяет структуру сценария, допустимые диалоги и параметры шагов.</summary>
    public static bool Valid(Draft? scenario){
        if(scenario==null||scenario.Schema!=Schema||scenario.Id==null||!IdPattern.IsMatch(scenario.Id)||!NameValid(scenario.Name)||GuestScenarioCatalog.Find(scenario.Dialog)==null||scenario.IssuedAt==default||scenario.ExpiresAt<=scenario.IssuedAt||scenario.ExpiresAt-scenario.IssuedAt>TimeSpan.FromDays(90)||scenario.Steps is not {Length:>=1 and <=GuestScenarioCatalog.MaxSteps})return false;
        var seen=new HashSet<string>(StringComparer.Ordinal);
        for(int i=0;i<scenario.Steps.Length;i++){
            var step=scenario.Steps[i];
            if(step==null||step.Name==null||GuestScenarioCatalog.Canonical(scenario.Dialog,step.Kind,step.Name)!=step.Name||!seen.Add(step.Kind+":"+step.Name)||step.Kind=="button"&&i!=scenario.Steps.Length-1)return false;
        }
        return true;
    }
    static bool Fresh(Draft scenario,DateTimeOffset now)=>scenario.IssuedAt<=now.AddMinutes(2)&&scenario.ExpiresAt>now;
    // Explicit, versioned byte representation. The signature never covers arbitrary serialized JSON.
    static byte[] Canonical(Draft s,string keyId){
        using var buffer=new MemoryStream();
        using(var w=new Utf8JsonWriter(buffer)){
            w.WriteStartObject();w.WriteString("domain","F5.GuestScenario.v1");w.WriteString("keyId",keyId);
            w.WriteNumber("schema",s.Schema);w.WriteString("id",s.Id);w.WriteString("name",s.Name);w.WriteString("dialog",s.Dialog);
            w.WriteString("issuedAt",s.IssuedAt.UtcDateTime.ToString("O",CultureInfo.InvariantCulture));w.WriteString("expiresAt",s.ExpiresAt.UtcDateTime.ToString("O",CultureInfo.InvariantCulture));
            w.WriteStartArray("steps");foreach(var step in s.Steps){w.WriteStartObject();w.WriteString("kind",step.Kind);w.WriteString("name",step.Name);w.WriteEndObject();}w.WriteEndArray();w.WriteEndObject();
        }
        return buffer.ToArray();
    }
    static Draft Copy(Draft s)=>s with{Steps=s.Steps.ToArray()};
    /// <summary>Подписывает подготовленную последовательность действий.</summary>
    public static Envelope Sign(Draft scenario,RSA privateKey,DateTimeOffset now){
        if(!Valid(scenario)||!Fresh(scenario,now))throw new InvalidDataException("Invalid guest scenario or validity period");
        var copy=Copy(scenario);var id=ReleaseTrust.Fingerprint(privateKey.ToXmlString(false));
        return new(copy,id,Convert.ToBase64String(privateKey.SignData(Canonical(copy,id),HashAlgorithmName.SHA256,RSASignaturePadding.Pss)));
    }
    // Only the independently provisioned public key is trusted; keyId is never a trust anchor.
    /// <summary>Проверяет доверие к подписи и допустимость сценария перед выполнением.</summary>
    public static bool Verify(Envelope? envelope,string trustedPublicKey,DateTimeOffset now){
        try{
            if(envelope==null||!Valid(envelope.Scenario)||!Fresh(envelope.Scenario,now)||envelope.KeyId is not {Length:64}||envelope.Signature is not {Length:>=512 and <=684})return false;
            var canonicalKey=ReleaseTrust.PublicKey(trustedPublicKey);var id=ReleaseTrust.Fingerprint(canonicalKey);
            if(!string.Equals(id,envelope.KeyId,StringComparison.Ordinal))return false;
            using var rsa=RSA.Create();rsa.FromXmlString(canonicalKey);var signature=Convert.FromBase64String(envelope.Signature);
            return signature.Length==rsa.KeySize/8&&rsa.VerifyData(Canonical(envelope.Scenario,id),signature,HashAlgorithmName.SHA256,RSASignaturePadding.Pss);
        }catch(Exception e) when(e is CryptographicException or FormatException or ArgumentException or IOException or InvalidDataException or System.Xml.XmlException){return false;}
    }
    static void Unique(JsonElement e){
        if(e.ValueKind==JsonValueKind.Object){var names=new HashSet<string>(StringComparer.Ordinal);foreach(var p in e.EnumerateObject()){if(!names.Add(p.Name))throw new InvalidDataException("Duplicate JSON property");Unique(p.Value);}}
        else if(e.ValueKind==JsonValueKind.Array)foreach(var x in e.EnumerateArray())Unique(x);
    }
    static T Read<T>(byte[] bytes){
        if(bytes.Length is <1 or >MaxBytes)throw new InvalidDataException("Invalid scenario size");
        using var doc=JsonDocument.Parse(bytes,new JsonDocumentOptions{MaxDepth=12});Unique(doc.RootElement);
        return JsonSerializer.Deserialize<T>(bytes,Json)??throw new InvalidDataException("Empty scenario");
    }
    /// <summary>Разбирает входные данные редактора как неподписанный сценарий.</summary>
    public static Draft ReadDraft(byte[] bytes){var draft=Read<Draft>(bytes);if(!Valid(draft))throw new InvalidDataException("Invalid guest scenario");return draft;}
    /// <summary>Разбирает пакет сценария до проверки подписи.</summary>
    public static Envelope ReadEnvelope(byte[] bytes)=>Read<Envelope>(bytes);
    /// <summary>Сериализует сценарий для передачи или сохранения.</summary>
    public static byte[] Write(Envelope envelope)=>JsonSerializer.SerializeToUtf8Bytes(envelope,Json);
    /// <summary>Проверяет обработку подписанных сценариев, включая изменённые данные.</summary>
    public static void SelfTest(){
        var now=DateTimeOffset.UtcNow;
        using var rsa=RSA.Create(3072);using var other=RSA.Create(3072);var pub=rsa.ToXmlString(false);
        var draft=new Draft(1,"sound-recording","Проверка записи","sound",now.AddMinutes(-1),now.AddDays(1),[new("tab","Запись"),new("button","Свойства")]);
        void Assert(bool ok){if(!ok)throw new InvalidOperationException("Signed guest scenario contract failed");}
        var signed=Sign(draft,rsa,now);Assert(Verify(ReadEnvelope(Write(signed)),pub,now));
        Assert(!Verify(signed,other.ToXmlString(false),now)&&!Verify(signed,pub,now.AddDays(2))&&!Verify(signed,rsa.ToXmlString(true),now));
        Assert(!Verify(signed with{Scenario=draft with{Name="Изменённый сценарий"}},pub,now));
        Assert(!Verify(signed with{Scenario=draft with{Steps=[new("tab","Воспроизведение"),new("button","Свойства")]}},pub,now));
        Assert(!Valid(draft with{Dialog="browser"})&&!Valid(draft with{Steps=[new("button","Применить")]}));
        Assert(!Valid(draft with{Steps=[new("button","Свойства"),new("tab","Запись")]}));
        Assert(!Valid(draft with{Steps=[new("tab","Запись"),new("tab","Запись")]}));
        Assert(!Valid(draft with{ExpiresAt=now.AddDays(91)}));
        var serialized=JsonSerializer.SerializeToUtf8Bytes(draft,Json);Assert(ReadDraft(serialized).Id==draft.Id);
        foreach(var bad in new[]{"{\"schema\":1,\"schema\":1}","{\"schema\":1,\"command\":\"cmd\"}"}){
            bool rejected=false;try{ReadDraft(Encoding.UTF8.GetBytes(bad));}catch(Exception e) when(e is InvalidDataException or JsonException){rejected=true;}Assert(rejected);
        }
        Console.WriteLine("PASS: signed guest scenario schema, RSA-PSS, independent trust, tamper, expiry and forbidden UI rejection");
    }
}
