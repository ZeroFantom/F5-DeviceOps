using F5.Shared;
using Microsoft.Data.Sqlite;
using Microsoft.AspNetCore.WebUtilities;
using System.Net;
using System.Text.Json;

sealed partial class FaceitLinks {
    sealed class Fixture(Guid player):HttpMessageHandler {
        internal int Calls;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken cancel){
            Calls++;
            if(req.RequestUri!.Scheme!="https")throw new InvalidOperationException();
            object body;
            if(req.RequestUri.AbsoluteUri==FaceitClient.Issuer+"/v1/oauth/token"){
                var form=QueryHelpers.ParseQuery(await req.Content!.ReadAsStringAsync(cancel));
                if(req.Headers.Authorization?.Scheme!="Basic"||form["code_verifier"].ToString().Length!=43||
                    form["grant_type"]!="authorization_code")throw new InvalidOperationException();
                body=new{access_token="fixture-access"};
            }else if(req.RequestUri.AbsoluteUri==FaceitClient.Issuer+"/v1/resources/userinfo"&&req.Headers.Authorization?.Parameter=="fixture-access")
                body=new{sub=player};
            else if(req.RequestUri.Host=="open.faceit.com"&&req.Headers.Authorization?.Parameter=="fixture-data"){
                body=req.RequestUri.AbsolutePath.EndsWith("/stats/cs2",StringComparison.Ordinal)
                    ?new{lifetime=new Dictionary<string,string>{{"Matches","32"},{"Wins","18"}}}:new{player_id=player,nickname="Player",games=new{cs2=new{faceit_elo=1801,skill_level=9}}};
            }else throw new InvalidOperationException();
            return new(HttpStatusCode.OK){Content=JsonContent.Create(body)};
        }
    }

    internal static async Task SelfTest(){
        var folder=Directory.CreateTempSubdirectory("f5-club-");
        try{
            var db=new Database(folder.FullName);
            var player=Guid.NewGuid();var id=Guid.NewGuid().ToString("N");var api=new Fixture(player);
            using var http=new HttpClient(api);
            var client=new FaceitClient(Guid.NewGuid().ToString(),"fixture-client","https://example.test/api/v1/faceit/callback","fixture-data",http);
            var links=new FaceitLinks(db,client);
            bool Live(string station,string session)=>station=="pc"&&session=="a";
            IResult Change(string action,string? key=null)=>links.Change(id,"pc","a",new(action,key));
            if((Change("start") as IValueHttpResult)?.Value is not FaceitView{Qr.Length:>128})throw new Exception("FACEIT code");
            var ticket=links.pending[id];
            if(await links.Callback("invalid","code",null,Live,default)||
               await links.Callback(ticket.State,"code","https://example.test",Live,default)||api.Calls!=0||
               !await links.Callback(ticket.State,"code",FaceitClient.Issuer,Live,default)||api.Calls!=4||
               await links.Callback(ticket.State,"code",null,Live,default))throw new Exception("FACEIT OAuth replay or issuer");
            var confirm=links.View(id,"a").Confirmation;
            if(confirm==null||links.View(id,"b").Confirmation!=null||links.Public(id)!=null||
                links.Change(id,"pc","b",new("confirm",confirm)) is not IStatusCodeHttpResult{StatusCode:409})throw new Exception("FACEIT guest scope");
            Change("confirm",confirm);
            if(links.Public(id)!=null||links.View(id,"a").Stats is not {Level:9,Elo:1801,WinRate:56.3m})throw new Exception("FACEIT statistics or default privacy");
            Change("publish");
            if(new FaceitLinks(db,null).Public(id)?.Elo!=1801)throw new Exception("FACEIT visibility persistence");
            Change("hide");
            if(new FaceitLinks(db,null).Public(id)!=null)throw new Exception("FACEIT hidden projection");
            Change("unlink");
            if(new FaceitLinks(db,null).View(id,"a").Stats!=null)throw new Exception("FACEIT unlink");
            Change("start");
            if(await links.Callback(links.pending[id].State,"code",null,(_,_)=>false,default)||api.Calls!=4)
                throw new Exception("FACEIT callback after logout");
            var noGame=FaceitClient.Parse(player,JsonSerializer.SerializeToElement(new{player_id=player,nickname="N"}),default);
            if(noGame is not {Level:null,Elo:null,WinRate:null})throw new Exception("Invented CS2 stats");
            var chat=new GuestClub.Chat();var now=DateTimeOffset.UtcNow;
            for(int i=0;i<5;i++)chat.Post("a",new(id,"Nick"),"hello",now);
            if(chat.Read("b",now).Length!=0||chat.Read("a",now).Length!=5||
               chat.Post("a",new(id,"Nick"),"spam",now) is not IStatusCodeHttpResult{StatusCode:429}||
               chat.Read("a",now.AddMinutes(30)).Length!=0)throw new Exception("Club chat isolation or expiry");
            Console.WriteLine("PASS: club chat isolation, FACEIT simulated OAuth, replay rejection, CS2 stats, hide and unlink");
        }finally{SqliteConnection.ClearAllPools();folder.Delete(true);}
    }
}
