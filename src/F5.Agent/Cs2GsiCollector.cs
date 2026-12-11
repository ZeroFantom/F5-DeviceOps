using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using F5.Shared;

sealed class Cs2GsiCollector {
    const int MaxBody=32768;
    internal const string Prefix="http://localhost:5279/f5-cs2/";
    readonly LocalGsiCollector<Cs2MapSample> collector=new(Prefix,"cs2-gsi.token",Parse);
    internal Cs2MapSample? Poll()=>collector.Poll();
    internal void Reset()=>collector.Reset();
    static string? Field(JsonElement obj,string key)=>obj.ValueKind==JsonValueKind.Object&&obj.TryGetProperty(key,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString():null;
    internal static Cs2MapSample? Parse(ReadOnlyMemory<byte> bytes,string token){
        if(bytes.Length<1||bytes.Length>MaxBody)return null;
        try{
            using var doc=JsonDocument.Parse(bytes,new JsonDocumentOptions{MaxDepth=12});
            var root=doc.RootElement;
            if(root.ValueKind!=JsonValueKind.Object||!root.TryGetProperty("auth",out var auth)||!root.TryGetProperty("map",out var map))return null;
            var provided=Field(auth,"token");
            if(provided==null||provided.Length!=64||!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(provided),Encoding.UTF8.GetBytes(token)))return null;
            var value=new Cs2MapSample(Field(map,"name")??"",Field(map,"mode")??"",Field(map,"phase")??"");
            return UsageCatalog.ValidCs2Map(value)?value:null;
        }catch(JsonException){return null;}
    }
    internal static void SelfTest(){
        var token=new string('a',64);
        var bytes=Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new{auth=new{token},map=new{name="de_mirage",mode="competitive",phase="live"},player=new{steamid="synthetic"}}));
        if(Parse(bytes,token)!=new Cs2MapSample("de_mirage","competitive","live")||Parse(bytes,new string('b',64))!=null||
            Parse(new byte[MaxBody+1],token)!=null||Parse(Encoding.UTF8.GetBytes("{"),token)!=null||
            UsageCatalog.ValidCs2Map(new("../map","competitive","live"))||UsageCatalog.ValidCs2Map(new("de_mirage","competitive","unknown")))
            throw new Exception("CS2 GSI parser contract");
    }
}
