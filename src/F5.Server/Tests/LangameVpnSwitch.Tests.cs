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
        // Synthetic BAT wrappers, never a real executable or club token.
        byte[] Wrapper(string script){
            var plain=System.Text.Encoding.ASCII.GetBytes(script);
            var exe=new byte[PayloadOffset+plain.Length+TrailerLength];
            exe[0]=77;exe[1]=90;
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(exe.AsSpan(60,4),224);
            exe[224]=80;exe[225]=69;
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(exe.AsSpan(228,2),0x14c);
            for(int i=0;i<plain.Length;i++){
                var k=i%WrapperKey.Length;
                exe[PayloadOffset+i]=(byte)(plain[i]+WrapperKey[k]+WrapperKey[(k+1)%WrapperKey.Length]);
            }
            return exe;
        }
        string Script(string token,string mapping,string field="mediaIds")=>"@echo off\nSetlocal EnableDelayedExpansion\nset msgtpUrl="+Destination.AbsoluteUri+
            "\nset msgtpToken="+token+"\n"+mapping+"\n:start\n"+CurlLine(field)+"\n";
        var firstFile=Wrapper(Script(fixture,"set PC[1]=F01LAB\nset PC[2]=AdminLab"));
        var firstProfile=ParseSwitcher(firstFile)??throw new Exception("Supported switcher rejected");
        if(firstProfile.Targets.Length!=2||firstProfile.Targets[0].Name!="F01LAB"||!GuestTarget(firstProfile.Targets[0])||GuestTarget(firstProfile.Targets[1])||
            ParseSwitcher(Wrapper(Script(fixture,"set PC[1]=PC01\nset PC[2]=pc01")))!=null||
            ParseSwitcher(Wrapper(Script(fixture,"set PC[1]=PC01","unknownField")))!=null||
            ParseSwitcher(Wrapper(Script(fixture,"set PC[1]=PC01").Replace(Destination.AbsoluteUri,"https://invalid.example",StringComparison.Ordinal)))!=null)
            throw new Exception("Switcher allowlist validation");
        var secondFile=Wrapper(Script("fixture-rotated-token-123456","set PC[1]=PC01\nset PC[2]=PC02\nset PC[3]=F5LabAdmin","SEMiaIds"));
        var secondProfile=ParseSwitcher(secondFile)??throw new Exception("Legacy field import rejected");
        if(secondProfile.MediaField!="SEMiaIds"||secondProfile.Targets[2].Name!="F5LabAdmin"||GuestTarget(secondProfile.Targets[2]))throw new Exception("Case-preserving admin target");
        var newRoot=Directory.CreateTempSubdirectory("f5-vpn-config-test-");
        try{
            var dp=new EphemeralDataProtectionProvider();var db=new Database(newRoot.FullName);var store=new Store(db);store.ConfigureClub("LAB");
            store.CreateBatch([new("F01LAB","F01LAB","LAB"),new("PC01","PC01","LAB")]);
            var sent=0;
            using var importer=new LangameVpnSwitch(()=>LoadProfile(newRoot.FullName,dp),new Capture(async (req,ct)=>{
                sent++;using var body=JsonDocument.Parse(await req.Content!.ReadAsStringAsync(ct));
                if(body.RootElement.GetProperty("text").GetString()!="VPNPC01"||!body.RootElement.TryGetProperty("SEMiaIds",out _)||
                    req.Headers.Authorization?.Parameter!="fixture-rotated-token-123456")throw new Exception("Imported request parameters");
                return new HttpResponseMessage(HttpStatusCode.OK);
            }),profile=>SaveProfile(newRoot.FullName,dp,profile));
            var check=await importer.Import(firstFile,false,null,store,CancellationToken.None);
            var preview=JsonSerializer.SerializeToElement((check as IValueHttpResult)?.Value);
            if(importer.Configured()||preview.GetProperty("matched").GetInt32()!=1||preview.ToString().Contains(fixture,StringComparison.Ordinal)||sent!=0)
                throw new Exception("Import preview leaks or changes state");
            if((await importer.Import(firstFile,true,"wrong",store,CancellationToken.None) as IStatusCodeHttpResult)?.StatusCode!=409||importer.Configured())
                throw new Exception("Mismatched import accepted");
            var digest=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(firstFile));
            if((await importer.Import(firstFile,true,digest,store,CancellationToken.None) as IStatusCodeHttpResult)?.StatusCode!=200||!importer.Configured()||importer.Status(true).Targets.Length!=2)
                throw new Exception("Import failed");
            digest=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(secondFile));
            if((await importer.Import(secondFile,true,digest,store,CancellationToken.None) as IStatusCodeHttpResult)?.StatusCode!=200||importer.Status(true).Targets.Length!=3||sent!=0||
               (await importer.Send(id,"PC01",LoadProfile(newRoot.FullName,dp),CancellationToken.None)).Status!="sent"||sent!=1)
                throw new Exception("Replacement failed");
            if(File.ReadAllText(SecretPath(newRoot.FullName)).Contains("fixture-rotated-token-123456",StringComparison.Ordinal)||LoadProfile(newRoot.FullName,new EphemeralDataProtectionProvider())!=null)
                throw new Exception("Imported credential not protected");
            if((await importer.Configure(new(fixture,true),CancellationToken.None) as IStatusCodeHttpResult)?.StatusCode!=200||
                importer.Status(true).Targets.Length!=3||importer.Status(true).MediaField!="SEMiaIds")throw new Exception("Manual token rotation lost imported targets");
        }finally{Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();newRoot.Delete(true);}
        foreach(var fixtureResponse in new[]{
            (HttpStatusCode.TooManyRequests,"", "busy"),
            (HttpStatusCode.BadRequest,"", "declined"),
            (HttpStatusCode.RequestTimeout,"", "uncertain"),
            (HttpStatusCode.OK,"{\"success\":false,\"error\":\"synthetic diagnostic\"}", "uncertain"),
            (HttpStatusCode.OK,"<html>synthetic error</html>", "uncertain"),
            (HttpStatusCode.OK,"{\"ok\":true}", "sent")
        }){
            var attempts=0;
            using var api=new LangameVpnSwitch(()=>fixture,new Capture((_,_)=>{attempts++;return Task.FromResult(new HttpResponseMessage(fixtureResponse.Item1){Content=new StringContent(fixtureResponse.Item2)});}));
            var outcome=await api.Send(id,"PC37",fixture,CancellationToken.None);
            if(outcome.Status!=fixtureResponse.Item3||attempts!=1||outcome.Detail.Contains("synthetic",StringComparison.Ordinal))throw new Exception("VPN HTTP error/response contract: "+(int)fixtureResponse.Item1);
        }
        Console.WriteLine("PASS: LANGAME VPN target validation, exact POST, no retries, encrypted credential");
    }
}
