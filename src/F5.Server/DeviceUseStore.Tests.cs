using F5.Shared;
using Microsoft.AspNetCore.Http.HttpResults;

internal static class DeviceUseTests {
    internal static void Run(){
        var folder=Directory.CreateTempSubdirectory("f5-device-use-");
        try{
            var db=new Database(folder.FullName);var store=new DeviceUseStore(db);var now=DateTimeOffset.UtcNow;
            var id=Guid.NewGuid().ToString("N");var pc=new AgentView(id,"Station","Club",now,null,[],true,true);
            using(var dbConn=db.Open())using(var tx=dbConn.BeginTransaction()){Database.Put(dbConn,tx,"agents",id,"{}");tx.Commit();}
            long current=now.ToUnixTimeSeconds()/60;
            DeviceUseMinute Sample(int ago,int mic=0){
                int[] controls=new int[DeviceUse.Controls.Length];controls[8]=12;
                return new(current-ago,12,controls,mic);
            }
            static void Expect(IResult result,int code){
                if((result as IStatusCodeHttpResult)?.StatusCode!=code)throw new Exception("Device use expected "+code+" got "+result.GetType().Name);
            }
            void Record(int ago,int mic=0)=>Expect(store.Record(id,Sample(ago,mic),now.AddMinutes(1-ago)),204);
            Expect(store.Record(id,Sample(1),now),403);
            store.Configure(id,true,now.AddDays(-2));Record(1441);Record(1440);
            Expect(store.Record(id,Sample(1) with{Samples=13},now),400);
            foreach(var minute in new[]{90,80,70,60,50,45,40,30,20,10}){Record(minute);Record(minute);}
            var row=store.View([pc],now).Single();
            if(row.Samples!=132||row.Alerts.Count!=2||row.Alerts.Single(a=>a.Control=="mic").Priority!="urgent"||row.Alerts.Single(a=>a.Control=="key-esc").Priority!="planned")throw new Exception("Daily coverage, threshold or retry duplication");
            var key=row.Alerts.Single(a=>a.Control=="key-esc");
            Expect(store.Dismiss(pc,new(key.Control,key.Evidence-1),now),409);
            Expect(store.Dismiss(pc,new(key.Control,key.Evidence),now),204);
            var fresh=new DeviceUseStore(db);
            if(fresh.View([pc],now).Single().Alerts.Any(a=>a.Control==key.Control))throw new Exception("Acknowledgement lost on restart");
            Record(9);Record(5);Record(1);
            if(store.View([pc],now).Single().Alerts.Any(a=>a.Control==key.Control))throw new Exception("A later sample reopened a dismissed episode too early");
            Record(-10); // New independent evidence across at least 15 minutes.
            if(!store.View([pc],now.AddMinutes(11)).Single().Alerts.Any(a=>a.Control==key.Control))throw new Exception("New evidence was permanently silenced");
            store.Configure(id,false,now);
            if(store.View([pc],now).Single().Samples!=0||store.Enabled(id))throw new Exception("Usage survived revocation");
            var issue=new Job("test","device-test-local",now,"completed",DiagnosticFindings.PeripheralIssue,now,Findings:[new("keyboard-input","attention","F2")]);
            var manual=pc with{Jobs=[issue]};
            var urgent=store.View([manual],now).Single().Alerts.Single();
            if(urgent.Control!="test-F2"||urgent.Priority!="urgent")throw new Exception("Specific confirmed key missing");
            Expect(store.Dismiss(manual,new(urgent.Control,urgent.Evidence),now),204);
            if(store.View([manual],now).Single().Alerts.Count!=0)throw new Exception("Confirmed issue still open");
            if(DiagnosticFindings.Valid("device-test-local",[new("keyboard-input","attention","arbitrary")])||
                DiagnosticFindings.Valid("device-test-local",[new("keyboard-input","ok","W")]))throw new Exception("Invalid control metadata");
            Console.WriteLine("PASS: rolling 24-hour use, admission, deduplication, coverage, priority, durable dismissal and recurrence");
        }finally{Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();folder.Delete(true);}
    }
}
