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
    internal static SignedGuestScenarioGraphs.Envelope[] VerifyGraphCatalog(byte[] bytes,string publicKey,DateTimeOffset now){
        if(bytes.Length is <2 or >524288)throw new InvalidDataException("Invalid graph catalog size");
        var trusted=ReleaseTrust.PublicKey(publicKey);
        using var doc=JsonDocument.Parse(bytes,new JsonDocumentOptions{MaxDepth=16});
        if(doc.RootElement.ValueKind!=JsonValueKind.Array||doc.RootElement.GetArrayLength()>100)throw new InvalidDataException("Invalid graph catalog");
        var result=new List<SignedGuestScenarioGraphs.Envelope>();var ids=new HashSet<string>(StringComparer.Ordinal);
        foreach(var element in doc.RootElement.EnumerateArray()){
            var signed=SignedGuestScenarioGraphs.ReadEnvelope(Encoding.UTF8.GetBytes(element.GetRawText()));
            if(!SignedGuestScenarioGraphs.Verify(signed,trusted,now)||!ids.Add(signed.Graph.Id))throw new InvalidDataException("Graph signature, scope, validity or duplicate ID rejected");
            result.Add(signed);
        }
        return result.ToArray();
    }
    internal static async Task<SignedGuestScenarioGraphs.Envelope[]> FetchGraphs(Func<HttpMethod,string,object?,Task<HttpResponseMessage>> send,string key,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        using var response=await send(HttpMethod.Get,"guest-graph-library",null);
        response.EnsureSuccessStatusCode();ct.ThrowIfCancellationRequested();
        const int max=524288;if(response.Content.Headers.ContentLength>max)throw new InvalidDataException("Graph catalog too large");
        await using var stream=await response.Content.ReadAsStreamAsync(ct);
        using var buffer=new MemoryStream();var chunk=new byte[4096];int read;
        while((read=await stream.ReadAsync(chunk.AsMemory(),ct))>0){if(buffer.Length+read>max)throw new InvalidDataException("Graph catalog too large");buffer.Write(chunk,0,read);}
        return VerifyGraphCatalog(buffer.ToArray(),key,DateTimeOffset.UtcNow);
    }
    internal const string PlaybackAction="signed_scenario",GraphPlaybackAction="signed_graph";
    internal static bool IsPlayback(string action)=>action is PlaybackAction or GraphPlaybackAction;
    internal static string? ParseGraphId(string text)=>text.StartsWith("Граф:",StringComparison.OrdinalIgnoreCase)?ParseId("Сценарий:"+text[5..]):null;
    internal static SignedGuestScenarioGraphs.Envelope? MatchGraph(SignedGuestScenarioGraphs.Envelope[] catalog,string id,string? signature=null)=>catalog.SingleOrDefault(e=>e.Graph.Id==id&&(signature==null||string.Equals(e.Signature,signature,StringComparison.Ordinal)));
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
        var graph=new GuestScenarioGraph.Draft(2,"graph-preview","Проверка","sound","action",[new("action","action",new("tab","Запись"),5000,Next:"done",OnFailure:"done",OnTimeout:"done"),new("done","end",Result:"success")]);
        var graphSigned=SignedGuestScenarioGraphs.Sign(graph,rsa,now,1);var raw=Encoding.UTF8.GetString(SignedGuestScenarioGraphs.Write(graphSigned));
        if(VerifyGraphCatalog(Bytes("["+raw+"]"),key,now).Single().Graph.Id!=graph.Id)throw new InvalidOperationException("Graph catalog roundtrip failed");
        void RejectGraph(string value,string trusted,DateTimeOffset at){bool rejected=false;try{VerifyGraphCatalog(Bytes(value),trusted,at);}catch(InvalidDataException){rejected=true;}catch(JsonException){rejected=true;}if(!rejected)throw new InvalidOperationException("Untrusted graph accepted");}
        RejectGraph("["+raw+","+raw+"]",key,now);RejectGraph("["+raw+"]",wrong.ToXmlString(false),now);RejectGraph("["+raw+"]",key,now.AddDays(2));RejectGraph("["+raw.Replace("graph-preview","graph-modified")+"]",key,now);RejectGraph("["+text+"]",key,now);
        if(ParseGraphId("Граф: graph-preview")!=graph.Id||ParseGraphId("Граф: graph-preview;cmd")!=null||MatchGraph([graphSigned],graph.Id,graphSigned.Signature)==null||MatchGraph([graphSigned],graph.Id,"wrong")!=null||MatchGraph([],graph.Id)!=null)throw new InvalidOperationException("Graph playback selection failed");
        Console.WriteLine("PASS: station scenario catalog independent trust, expiry, tamper, duplicate, size and playback selection");
    }
}
