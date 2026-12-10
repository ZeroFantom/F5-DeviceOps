using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using F5.Shared;

// Only the public match identifier and coarse match state; no player data.
sealed class DotaGsiCollector {
    internal const string Prefix="http://localhost:5280/f5-dota/";
    readonly LocalGsiCollector<DotaMatchSample> collector=new(Prefix,"dota-gsi.token",Parse);
    internal DotaMatchSample? Poll()=>collector.Poll();
    internal void Reset()=>collector.Reset();
    internal static DotaMatchSample? Parse(ReadOnlyMemory<byte> bytes,string token){
        if(bytes.Length is <1 or >32768)return null;
        try{
            using var doc=JsonDocument.Parse(bytes,new JsonDocumentOptions{MaxDepth=12});
            var root=doc.RootElement;
            if(root.ValueKind!=JsonValueKind.Object||!root.TryGetProperty("auth",out var auth)||auth.ValueKind!=JsonValueKind.Object||
                !auth.TryGetProperty("token",out var t)||t.ValueKind!=JsonValueKind.String||t.GetString() is not {Length:64} provided||
                !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(provided),Encoding.UTF8.GetBytes(token))||
                !root.TryGetProperty("map",out var map)||map.ValueKind!=JsonValueKind.Object||
                !map.TryGetProperty("matchid",out var match)||!map.TryGetProperty("game_state",out var state)||state.ValueKind!=JsonValueKind.String)return null;
            var id=match.ValueKind==JsonValueKind.String?match.GetString():match.ValueKind==JsonValueKind.Number?match.GetRawText():null;
            var phase=state.GetString() switch{
                "DOTA_GAMERULES_STATE_HERO_SELECTION"=>"draft",
                "DOTA_GAMERULES_STATE_STRATEGY_TIME"=>"strategy",
                "DOTA_GAMERULES_STATE_PRE_GAME"=>"pregame",
                "DOTA_GAMERULES_STATE_GAME_IN_PROGRESS"=>"live",
                "DOTA_GAMERULES_STATE_POST_GAME"=>"postgame",
                _=>null};
            if(id==null||phase==null||!ulong.TryParse(id,System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out var number)||number==0)return null;
            var result=new DotaMatchSample(number.ToString(System.Globalization.CultureInfo.InvariantCulture),phase);
            return UsageCatalog.ValidDotaMatch(result)?result:null;
        }catch(JsonException){return null;}
    }
    internal static void SelfTest(){
        var token=new string('a',64);
        byte[] Fixture(object match,string state)=>Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new{auth=new{token},map=new{matchid=match,game_state=state}}));
        const string live="DOTA_GAMERULES_STATE_GAME_IN_PROGRESS";
        if(Parse(Fixture("123456789",live),token)!=new DotaMatchSample("123456789","live")||
            Parse(Fixture(123456789,live),token)!=new DotaMatchSample("123456789","live")||
            Parse(Fixture("0",live),token)!=null||Parse(Fixture("123", "UNKNOWN"),token)!=null||
            Parse(Fixture("123",live),new string('b',64))!=null||Parse(new byte[32769],token)!=null)
            throw new Exception("Dota GSI parser contract");
    }
}
