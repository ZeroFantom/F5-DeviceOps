using System.Text;
using System.Text.Json;
using Microsoft.Win32;
using F5.Shared;

namespace F5.AgentInternal;

// Independent station trust. No key is accepted from a server response or a guest-writable file.
internal static class GuestScenarioClient {
    internal const string RegistryPath=@"SOFTWARE\F5DeviceOpsGuestScenarioTrust";
    const int MaxResponse=2*1024*1024;
    internal static string? ReadTrust(){
        if(!OperatingSystem.IsWindows())return null;
        try{
            using var root=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64);
            using var key=root.OpenSubKey(RegistryPath,writable:false);
            var raw=key?.GetValue("PublicKey",null,RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
            return raw==null?null:ReleaseTrust.PublicKey(raw);
        }catch{return null;}
    }
    internal static SignedGuestScenarios.Envelope[] VerifyCatalog(byte[] bytes,string publicKey,DateTimeOffset now){
        if(bytes.Length is <2 or >MaxResponse)throw new InvalidDataException("Invalid scenario catalog size");
        var trusted=ReleaseTrust.PublicKey(publicKey);
        using var doc=JsonDocument.Parse(bytes,new JsonDocumentOptions{MaxDepth=16});
        if(doc.RootElement.ValueKind!=JsonValueKind.Array||doc.RootElement.GetArrayLength()>100)throw new InvalidDataException("Invalid catalog");
        var result=new List<SignedGuestScenarios.Envelope>();var ids=new HashSet<string>(StringComparer.Ordinal);
        foreach(var element in doc.RootElement.EnumerateArray()){
            var signed=SignedGuestScenarios.ReadEnvelope(Encoding.UTF8.GetBytes(element.GetRawText()));
            if(!SignedGuestScenarios.Verify(signed,trusted,now)||!ids.Add(signed.Scenario.Id))throw new InvalidDataException("Scenario signature, scope, validity or duplicate ID rejected");
            result.Add(signed);
        }
        return result.ToArray();
    }
    internal const string PlaybackAction="signed_scenario";
    internal static string? ParseId(string text){
        const string prefix="Сценарий:";
        if(!text.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))return null;
        var id=text[prefix.Length..].Trim();
        return id.Length is >=3 and <=48&&id[0]!='-'&&id.All(c=>c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-')?id:null;
    }
    internal static SignedGuestScenarios.Envelope? Match(SignedGuestScenarios.Envelope[] catalog,string id,string? signature=null)=>catalog.SingleOrDefault(e=>e.Scenario.Id==id&&(signature==null||string.Equals(e.Signature,signature,StringComparison.Ordinal)));
    internal static async Task<SignedGuestScenarios.Envelope[]> Fetch(Func<HttpMethod,string,object?,Task<HttpResponseMessage>> send,string key,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        using var response=await send(HttpMethod.Get,"guest-scenario-library",null);
        response.EnsureSuccessStatusCode();ct.ThrowIfCancellationRequested();
        if(response.Content.Headers.ContentLength>MaxResponse)throw new InvalidDataException("Catalog too large");
        await using var stream=await response.Content.ReadAsStreamAsync(ct);
        using var buffer=new MemoryStream();var chunk=new byte[4096];int read;
        while((read=await stream.ReadAsync(chunk.AsMemory(),ct))>0){if(buffer.Length+read>MaxResponse)throw new InvalidDataException("Catalog too large");buffer.Write(chunk,0,read);}
        return VerifyCatalog(buffer.ToArray(),key,DateTimeOffset.UtcNow);
    }
    internal static void SelfTest(){
        using var rsa=System.Security.Cryptography.RSA.Create(3072);using var wrong=System.Security.Cryptography.RSA.Create(3072);
        var now=DateTimeOffset.UtcNow;var key=rsa.ToXmlString(false);
        var draft=new SignedGuestScenarios.Draft(1,"sound-preview","Проверка","sound",now.AddMinutes(-1),now.AddDays(1),[new("tab","Запись")]);
        var signed=SignedGuestScenarios.Sign(draft,rsa,now);var text=Encoding.UTF8.GetString(SignedGuestScenarios.Write(signed));
        byte[] Bytes(string value)=>Encoding.UTF8.GetBytes(value);
        void Reject(string value,string trusted,DateTimeOffset at){bool rejected=false;try{VerifyCatalog(Bytes(value),trusted,at);}catch(InvalidDataException){rejected=true;}catch(JsonException){rejected=true;}if(!rejected)throw new InvalidOperationException("Untrusted scenario catalog accepted");}
        if(VerifyCatalog(Bytes("["+text+"]"),key,now).Single().Scenario.Id!=draft.Id||VerifyCatalog(Bytes("[]"),key,now).Length!=0)throw new InvalidOperationException("Scenario catalog roundtrip failed");
        Reject("["+text+"]",wrong.ToXmlString(false),now);
        Reject("["+text+"]",key,now.AddDays(2));
        Reject("["+text+","+text+"]",key,now);
        Reject("["+text.Replace("sound-preview","sound-modified")+"]",key,now);
        Reject("["+text.Replace("\"schema\":1","\"schema\":1,\"schema\":1")+"]",key,now);
        Reject("{}",key,now);Reject(new string(' ',MaxResponse+1),key,now);
        if(ParseId("Сценарий: sound-preview")!=draft.Id||ParseId("Сценарий: sound-preview;cmd")!=null||ParseId("Сценарий: -abc")!=null||Match([signed],draft.Id,signed.Signature)==null||Match([signed],draft.Id,"wrong")!=null||Match([],draft.Id,signed.Signature)!=null)throw new InvalidOperationException("Scenario playback selection failed");
        Console.WriteLine("PASS: station scenario catalog independent trust, expiry, tamper, duplicate, size and playback selection");
    }
}
