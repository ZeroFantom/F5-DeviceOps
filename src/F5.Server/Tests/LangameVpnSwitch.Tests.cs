using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;

sealed partial class LangameVpnSwitch {
    sealed class Capture(Func<HttpRequestMessage,CancellationToken,Task<HttpResponseMessage>> send):HttpMessageHandler {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancel)=>send(request,cancel);
    }
    internal static async Task SelfTest(){
        const string fixture="fixture-vpn-credential-123456";
        if(Target("pc37")!="PC37"||Target("ADMINPC")!="ADMINPC"||Target("PC00")!=null||Target("PC51")!=null||Target("PC37\nVPNPC38")!=null||Target("PC37 ")!=null)throw new Exception("VPN target whitelist");
        var id=Guid.NewGuid().ToString("N");var requestId=Guid.NewGuid().ToString("N");
        if(!Valid(new(requestId,[id],true))||Valid(new(requestId,[id,id],true))||Valid(new(requestId,[id],false))||Valid(new(requestId,["PC37"],true)))throw new Exception("VPN request contract");
        var calls=0;
        using var service=new LangameVpnSwitch(()=>fixture,new Capture(async (req,ct)=>{
            calls++;
            if(req.Method!=HttpMethod.Post||req.RequestUri!=Destination||req.Headers.Authorization?.Scheme!="Bearer"||req.Headers.Authorization.Parameter!=fixture)throw new Exception("Unexpected VPN API transport");
            using var doc=JsonDocument.Parse(await req.Content!.ReadAsStringAsync(ct));var value=doc.RootElement;
            if(value.GetProperty("text").GetString()!="VPNPC37"||value.GetProperty("mediaIds")[0].GetString()!=""||value.EnumerateObject().Count()!=2)throw new Exception("VPN payload mismatch");
            return new HttpResponseMessage(HttpStatusCode.OK);
        }));
        if(!service.Configured()||(await service.Send(id,"PC37",fixture,CancellationToken.None)).Status!="sent"||calls!=1)throw new Exception("VPN dispatch not confirmed");
        if((await service.Send(id,"PC37; OTHER",fixture,CancellationToken.None)).Status!="not-ready"||calls!=1)throw new Exception("VPN arbitrary target accepted");
        using var failure=new LangameVpnSwitch(()=>fixture,new Capture((_,_)=>{calls++;throw new HttpRequestException();}));
        if((await failure.Send(id,"PC37",fixture,CancellationToken.None)).Status!="uncertain"||calls!=2)throw new Exception("VPN failed delivery retried");
        var tmp=Directory.CreateTempSubdirectory("f5-vpn-token-test-");
        try{
            var protector=new EphemeralDataProtectionProvider();
            using var configured=new LangameVpnSwitch(()=>LoadToken(tmp.FullName,protector),new Capture((_,_)=>throw new Exception("Configuration may not contact LANChat")),token=>SaveToken(tmp.FullName,protector,token));
            if(configured.Configured()||(await configured.Configure(new(fixture,false),CancellationToken.None) as IStatusCodeHttpResult)?.StatusCode!=400)throw new Exception("Unconfirmed VPN configuration accepted");
            if((await configured.Configure(new(fixture,true),CancellationToken.None) as IStatusCodeHttpResult)?.StatusCode!=200||!configured.Configured())throw new Exception("VPN configuration not saved");
            if(File.ReadAllText(SecretPath(tmp.FullName)).Contains(fixture,StringComparison.Ordinal)||LoadToken(tmp.FullName,protector)!=fixture||LoadToken(tmp.FullName,new EphemeralDataProtectionProvider())!=null)throw new Exception("VPN token protection");
            var db=new Database(tmp.FullName);var store=new Store(db);store.ConfigureClub("LAB");
            var pc=store.CreateBatch([new("PC37","PC37","LAB")])[0];
            var admin=store.CreateBatch([new("ADMINPC","ADMINPC","LAB")])[0];
            store.Poll(pc.Id,new("PC37","Windows",[],null),false);
            store.Poll(admin.Id,new("ADMINPC","Windows",[],null),false);
            var events=new EventStore(db);var operations=new OperationTracker(db,events);
            string RequestId()=>Guid.NewGuid().ToString("N");
            var guestRequest=new F5.Shared.GuestConnectionRequest("langame-vpn",RequestId:RequestId(),Confirm:true);
            async Task<IResult> Guest(string station,F5.Shared.GuestConnectionRequest req,Func<bool> active)=>await service.ToggleGuest(station,req,store,operations,events,active,CancellationToken.None);
            // Calls before this test: one accepted, one transport failure on the separate instance.
            if((await Guest(pc.Id,guestRequest with{Confirm=false},()=>true) as IStatusCodeHttpResult)?.StatusCode!=400||
                (await Guest(pc.Id,guestRequest,()=>false) as IStatusCodeHttpResult)?.StatusCode!=403||calls!=2)throw new Exception("Guest authorization and consent");
            if((await Guest(admin.Id,guestRequest with{RequestId=RequestId()},()=>true) as IValueHttpResult)?.Value is not F5.Shared.GuestConnectionStatus{State:"declined"}||calls!=2)throw new Exception("Guest administrative PC target");
            var checks=0;
            if((await Guest(pc.Id,guestRequest with{RequestId=RequestId()},()=>++checks<4) as IValueHttpResult)?.Value is not F5.Shared.GuestConnectionStatus{State:"declined"}||calls!=2)throw new Exception("Revoked guest VPN request before send");
            if((await Guest(pc.Id,guestRequest,()=>true) as IValueHttpResult)?.Value is not F5.Shared.GuestConnectionStatus{State:"sent"}||calls!=3)throw new Exception("Guest own station VPN request");
            if((await Guest(pc.Id,guestRequest,()=>true) as IStatusCodeHttpResult)?.StatusCode!=409||calls!=3)throw new Exception("Guest duplicate VPN request");
            if((await Guest(pc.Id,guestRequest with{RequestId=RequestId()},()=>true) as IValueHttpResult)?.Value is not F5.Shared.GuestConnectionStatus{State:"busy"}||calls!=3)throw new Exception("Guest VPN rate limit");
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();

        }finally{tmp.Delete(true);}
        Console.WriteLine("PASS: LANGAME VPN target validation, exact POST, no retries, encrypted credential");
    }
}
