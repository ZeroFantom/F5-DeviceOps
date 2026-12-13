using F5.Shared;
using Microsoft.AspNetCore.Http.HttpResults;

internal sealed partial class GuestInferencePool {
    internal static void SelfTest(){
        var folder=Directory.CreateTempSubdirectory("f5-station-pool-");
        try{
            var db=new Database(folder.FullName);
            var now=DateTimeOffset.UtcNow;
            var pool=new GuestInferencePool(db,()=>now);
            static string Id()=>Guid.NewGuid().ToString("N");
            static void Expect(IResult result,int code){
                if((result as IStatusCodeHttpResult)?.StatusCode!=code)throw new InvalidOperationException($"Pool expected {code}, got {result.GetType().Name}");
            }
            var host=Id();var peer=Id();var world=Id();var source=Id();var session=Id();
            var q=new PoolQuestion(Id(),"guest question fixture",["public source fixture"]);
            var id=new PoolId(q.Id);
            var change=new Policy(0,true,[host,peer],[world]);
            bool Live(string s,string generation,string club)=>s==source&&generation==session&&club=="F5";
            Expect(pool.Submit(source,session,"F5",q,_=>"F5"),409);
            Expect(pool.Configure(change,_=>true),204);
            Expect(pool.Configure(change,_=>true),409);
            Expect(pool.Submit(source,session,"F5",q,_=>"F5"),200);
            Expect(pool.Submit(source,session,"F5",q with{Id=Id()},_=>"F5"),429);
            Expect(pool.Poll(host,"Other",new("ready"),true,Live),204);
            Expect(pool.Poll(host,"F5",new("ready"),false,Live),204);
            var contenders=new[]{host,peer}.AsParallel().Select(h=>(h,job:pool.Poll(h,"F5",new("ready"),true,Live))).ToArray();
            var owner=contenders.Single(x=>x.job is Ok<PoolAssignment>).h;
            var other=contenders.Single(x=>x.h!=owner);Expect(other.job,204);
            Expect(pool.Complete(other.h,"F5",new(q.Id,"wrong"),Live),409);
            Expect(pool.Read(source,Id(),"F5",id,false),404);
            Expect(pool.Read(source,session,"Other",id,false),404);
            Expect(pool.Poll(owner,"F5",new("running",q.Id),true,Live),200);
            Expect(pool.Complete(owner,"F5",new(q.Id,"fixture answer"),Live),204);
            if((pool.Read(source,session,"F5",id,false) as Ok<PoolReply>)?.Value?.Answer!="fixture answer")throw new Exception("Missing answer");
            if(Database.Json(pool.View(true)).Contains("fixture"))throw new Exception("Text in admin statistics");
            Expect(pool.Read(source,session,"F5",id,true),204);
            Expect(pool.Submit(source,session,"F5",q,_=>"F5"),200);
            Expect(pool.Poll(host,"F5",new("ready"),true,Live),200);
            now=now.AddSeconds(21);
            Expect(pool.Complete(host,"F5",new(q.Id,"late reply"),Live),409);
            now=now.AddSeconds(10);
            Expect(pool.Read(source,session,"F5",id,false),404);
            var restarted=new GuestInferencePool(db,()=>now);
            Expect(restarted.Submit(source,session,"F5",q,_=>"F5"),200);
            Expect(restarted.Poll(host,"F5",new("ready"),true,(_,_,_)=>false),204);
            Expect(restarted.ReportWorld(peer,"F5","192.168.1.25",new("1.21",0,1),true),403);
            Expect(restarted.ReportWorld(world,"F5","192.168.1.25",new("1.21",0,1),true),204);
            IResult Pick(string generation,string club="F5")=>restarted.SelectWorld(source,generation,club,_=>"F5",_=>true);
            Expect(Pick(session,"Other"),409);
            Expect(Pick(session),200);Expect(Pick(session),200);Expect(Pick(Id()),409);
            now=now.AddSeconds(31);
            Expect(Pick(Id()),409);
            Expect(restarted.ReportWorld(world,"F5","192.168.1.25",new("1.21",0,1),true),204);
            Expect(Pick(Id()),200);
            Expect(restarted.ReportWorld(world,"F5","192.168.1.25",new("1.21",0,1),false),204);
            Expect(Pick(session),409);
            Console.WriteLine("PASS: station pool admission, concurrent claims, leases, session and club isolation, Minecraft capacity");
        }finally{Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();folder.Delete(true);}
    }
}
