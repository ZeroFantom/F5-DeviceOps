using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

namespace F5.Shared;

// Signed v2 graph envelope. Separate domain and shape from v1, not accepted by its library.
/// <summary>Сериализация и проверка подписанных графов гостевых сценариев.</summary>
public static class SignedGuestScenarioGraphs {
    /// <summary>Подписанный граф со сведениями, необходимыми для проверки его происхождения.</summary>
    public sealed record Envelope(GuestScenarioGraph.Draft Graph,DateTimeOffset IssuedAt,DateTimeOffset ExpiresAt,string KeyId,string Signature);
    static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    static bool Fresh(DateTimeOffset issued,DateTimeOffset expires,DateTimeOffset now)=>issued!=default&&issued<=now.AddMinutes(2)&&expires>now&&expires>issued&&expires-issued<=TimeSpan.FromDays(90);
    // Canonical representation is explicit; JSON property order and whitespace on disk are immaterial.
    static byte[] Canonical(Envelope e){
        using var buffer=new MemoryStream();
        using(var w=new Utf8JsonWriter(buffer)){
            w.WriteStartObject();w.WriteString("domain","F5.GuestScenarioGraph.v2");w.WriteString("keyId",e.KeyId);
            w.WriteString("issuedAt",e.IssuedAt.UtcDateTime.ToString("O",CultureInfo.InvariantCulture));w.WriteString("expiresAt",e.ExpiresAt.UtcDateTime.ToString("O",CultureInfo.InvariantCulture));
            var g=e.Graph;w.WriteNumber("schema",g.Schema);w.WriteString("id",g.Id);w.WriteString("name",g.Name);w.WriteString("dialog",g.Dialog);w.WriteString("entry",g.Entry);
            w.WriteStartArray("nodes");
            foreach(var n in g.Nodes){
                w.WriteStartObject();w.WriteString("id",n.Id);w.WriteString("kind",n.Kind);
                if(n.Element==null)w.WriteNull("element");else{w.WriteStartObject("element");w.WriteString("kind",n.Element.Kind);w.WriteString("name",n.Element.Name);w.WriteEndObject();}
                if(n.TimeoutMs is int ms)w.WriteNumber("timeoutMs",ms);else w.WriteNull("timeoutMs");
                w.WriteString("next",n.Next);w.WriteString("onFailure",n.OnFailure);w.WriteString("onTimeout",n.OnTimeout);w.WriteString("whenTrue",n.WhenTrue);w.WriteString("whenFalse",n.WhenFalse);w.WriteString("result",n.Result);
                w.WriteEndObject();
            }
            w.WriteEndArray();w.WriteEndObject();
        }
        return buffer.ToArray();
    }
    /// <summary>Читает неподписанный граф для редактирования.</summary>
    public static GuestScenarioGraph.Draft ReadDraft(byte[] bytes){
        var graph=GuestScenarioGraph.Read<GuestScenarioGraph.Draft>(bytes);
        if(!GuestScenarioGraph.Validate(graph).Valid)throw new InvalidDataException("Invalid graph");
        return graph;
    }
    /// <summary>Разбирает подписанный пакет до проверки доверия.</summary>
    public static Envelope ReadEnvelope(byte[] bytes)=>GuestScenarioGraph.Read<Envelope>(bytes);
    /// <summary>Формирует представление пакета для хранения или передачи.</summary>
    public static byte[] Write(Envelope e){
        var bytes=JsonSerializer.SerializeToUtf8Bytes(e,Json);
        if(bytes.Length>GuestScenarioGraph.MaxBytes)throw new InvalidDataException("Signed graph exceeds size limit");
        return bytes;
    }
    /// <summary>Подписывает проверенный граф ключом издателя сценариев.</summary>
    public static Envelope Sign(GuestScenarioGraph.Draft graph,RSA key,DateTimeOffset now,int days){
        if(days is <1 or >90||!GuestScenarioGraph.Validate(graph).Valid)throw new InvalidDataException("Invalid graph or validity period");
        var copy=graph with{Nodes=graph.Nodes.ToArray()};
        var keyId=ReleaseTrust.Fingerprint(key.ToXmlString(false));
        var envelope=new Envelope(copy,now,now.AddDays(days),keyId,"");
        var signed=envelope with{Signature=Convert.ToBase64String(key.SignData(Canonical(envelope),HashAlgorithmName.SHA256,RSASignaturePadding.Pss))};
        Write(signed);return signed;
    }
    /// <summary>Проверяет подпись и ограничения сценария перед использованием графа.</summary>
    public static bool Verify(Envelope? e,string trustedKey,DateTimeOffset now){
        try{
            if(e==null||!GuestScenarioGraph.Validate(e.Graph).Valid||!Fresh(e.IssuedAt,e.ExpiresAt,now)||e.KeyId is not {Length:64}||e.Signature is not {Length:>=512 and <=684})return false;
            var pub=ReleaseTrust.PublicKey(trustedKey);
            if(!string.Equals(ReleaseTrust.Fingerprint(pub),e.KeyId,StringComparison.Ordinal))return false;
            using var rsa=RSA.Create();rsa.FromXmlString(pub);var bytes=Convert.FromBase64String(e.Signature);
            return bytes.Length==rsa.KeySize/8&&rsa.VerifyData(Canonical(e),bytes,HashAlgorithmName.SHA256,RSASignaturePadding.Pss);
        }catch(Exception ex) when(ex is CryptographicException or FormatException or ArgumentException or IOException or InvalidDataException or System.Xml.XmlException){return false;}
    }
    /// <summary>Проверяет обработку подписанного пакета и отказ при нарушении целостности.</summary>
    public static void SelfTest(){
        var now=DateTimeOffset.UtcNow;
        using var rsa=RSA.Create(3072);using var wrong=RSA.Create(3072);var pub=rsa.ToXmlString(false);
        var graph=new GuestScenarioGraph.Draft(2,"sound-graph","Проверка","sound","check",[
            new("check","condition",new("tab","Запись"),WhenTrue:"recording",WhenFalse:"failed"),
            new("recording","action",new("tab","Запись"),5000,Next:"done",OnFailure:"failed",OnTimeout:"failed"),
            new("done","end",Result:"success"),new("failed","end",Result:"failure")]);
        void Assert(bool ok){if(!ok)throw new InvalidOperationException("Signed graph contract failed");}
        var signed=Sign(graph,rsa,now,7);
        Assert(Verify(ReadEnvelope(Write(signed)),pub,now));
        Assert(Verify(signed,pub,now.AddDays(6))&&!Verify(signed,pub,now.AddDays(7))&&!Verify(signed,pub,now.AddMinutes(-3)));
        Assert(!Verify(signed,wrong.ToXmlString(false),now)&&!Verify(signed,rsa.ToXmlString(true),now));
        Assert(!Verify(signed with{ExpiresAt=now.AddDays(8)},pub,now));
        Assert(!Verify(signed with{Graph=graph with{Name="Другое имя"}},pub,now));
        GuestScenarioGraph.Draft Change(int index,GuestScenarioGraph.Node value){var nodes=graph.Nodes.ToArray();nodes[index]=value;return graph with{Nodes=nodes};}
        foreach(var changed in new[]{Change(0,graph.Nodes[0] with{WhenTrue="failed",WhenFalse="recording"}),Change(1,graph.Nodes[1] with{TimeoutMs=6000}),Change(1,graph.Nodes[1] with{OnTimeout="done"}),Change(1,graph.Nodes[1] with{Element=new("tab","Воспроизведение")}),Change(3,graph.Nodes[3] with{Result="success"})}){
            Assert(GuestScenarioGraph.Validate(changed).Valid&&!Verify(signed with{Graph=changed},pub,now));
        }
        graph.Nodes[1]=graph.Nodes[1] with{TimeoutMs=7000};Assert(Verify(signed,pub,now));
        var rejected=false;try{SignedGuestScenarios.ReadEnvelope(Write(signed));}catch(Exception e) when(e is InvalidDataException or JsonException){rejected=true;}Assert(rejected);
        rejected=false;try{ReadEnvelope(System.Text.Encoding.UTF8.GetBytes("{\"graph\":null,\"graph\":null}"));}catch(Exception e) when(e is InvalidDataException or JsonException){rejected=true;}Assert(rejected);
        rejected=false;try{Sign(graph,rsa,now,91);}catch(InvalidDataException){rejected=true;}Assert(rejected);
        Console.WriteLine("PASS: signed graph v2, domain separation, expiry, edge and timeout tampering, independent trust");
    }
}
