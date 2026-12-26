using F5.Shared;
using Microsoft.AspNetCore.Http.HttpResults;

internal static class DeviceUseTests {
    internal static void Run(){
        DeviceTransitionSampler.SelfTest();
        var folder=Directory.CreateTempSubdirectory("f5-device-use-");
        try{
            var db=new Database(folder.FullName);var store=new DeviceUseStore(db);var now=DateTimeOffset.UtcNow;
            var id=Guid.NewGuid().ToString("N");var pc=new AgentView(id,"Station","Club",now,null,[],true,true);
            using(var dbConn=db.Open())using(var tx=dbConn.BeginTransaction()){Database.Put(dbConn,tx,"agents",id,"{}");tx.Commit();}
            long current=now.ToUnixTimeSeconds()/60;
            DeviceUseMinute Sample(int ago,int mic=0){
                int[] controls=new int[DeviceUse.Controls.Length];controls[8]=12;controls[0]=12;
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
            if(row.Samples!=132||row.Alerts.Count!=2||row.Alerts.Single(a=>a.Control=="mic").Priority!="urgent"||row.Alerts.Single(a=>a.Control=="mouse-left").Priority!="planned")throw new Exception("Daily coverage, threshold or retry duplication");
            var key=row.Alerts.Single(a=>a.Control=="mouse-left");
            Expect(store.Dismiss(pc,new(key.Control,key.Evidence-1),now),409);
            Expect(store.Dismiss(pc,new(key.Control,key.Evidence),now),204);
            var fresh=new DeviceUseStore(db);
            if(fresh.View([pc],now).Single().Alerts.Any(a=>a.Control==key.Control))throw new Exception("Acknowledgement lost on restart");
            Record(9);Record(5);Record(1);
            if(store.View([pc],now).Single().Alerts.Any(a=>a.Control==key.Control))throw new Exception("A later sample reopened a dismissed episode too early");
            Record(-10); // New independent evidence across at least 15 minutes.
            if(!store.View([pc],now.AddMinutes(11)).Single().Alerts.Any(a=>a.Control==key.Control))throw new Exception("New evidence was permanently silenced");
            // Isolated full minutes and rapid tapping are insufficient. Keep the existing
            // mouse/microphone coverage and exercise keyboard warnings independently.
            if(row.Alerts.Any(a=>a.Control=="key-esc"))throw new Exception("Sparse ESC use treated as stuck");
            store.Configure(id,false,now);
            store.Configure(id,true,now.AddDays(-1));
            void Play(int ago,int space,int samples=12){
                var keys=new int[DeviceUse.Controls.Length];
                keys[5]=space;
                keys[6]=ago is (>=91 and <=93) or (>=61 and <=63) or (>=31 and <=33)?samples:0;
                keys[7]=Math.Max(0,samples-1);
                keys[8]=ago>=80?samples:0;
                keys[9]=ago is (>=91 and <=93) or (>=61 and <=63) or (>=31 and <=33)?samples:Math.Min(9,samples);
                Expect(store.Record(id,new(current-ago,samples,keys,1),now.AddMinutes(1-ago)),204);
            }
            for(int i=120;i>=32;i--)Play(i,i is (>=91 and <=93) or (>=61 and <=63) or (>=31 and <=33)?12:1);
            if(store.View([pc],now).Single().Alerts.Count!=0)throw new Exception("Frequent input or one sustained hold must not trigger");
            Play(31,12);
            var held=store.View([pc],now).Single();
            var warning=held.Alerts.Single();
            if(warning.Control!="key-space"||warning.Priority!="planned"||
               held.Controls.Single(c=>c.Control=="key-space") is not {LongestMinutes:3,Episodes:3}||
               held.Controls.Single(c=>c.Control=="key-shift").Episodes!=0)throw new Exception("Repeated key evidence or baseline");
            Expect(store.Dismiss(pc,new(warning.Control,warning.Evidence),now),204);
            for(int i=30;i>0;i--)Play(i,i is 26 or 25 or 23 or 22?12:0,i==24?9:12);
            if(new DeviceUseStore(db).View([pc],now).Single().Alerts.Count!=0)throw new Exception("Gaps and acknowledged holds must not be joined");
            store.Configure(id,false,now);
            store.Configure(id,true,now);
            foreach(int start in new[]{-1,-31,-61})for(int i=0;i<10;i++)Play(start-i,12);
            if(store.View([pc],now.AddMinutes(72)).Single().Alerts.Single().Control!="key-space")throw new Exception("Repeated always-down observations");
            store.Configure(id,false,now);
            Console.WriteLine("PASS: episodic key holds, repeated taps, intentional modifiers, missing samples, baseline and acknowledgment");
            if(store.View([pc],now).Single().Samples!=0||store.Enabled(id))throw new Exception("Usage survived revocation");
            var issue=new Job("test","device-test-local",now,"completed",DiagnosticFindings.PeripheralIssue,now,Findings:[new("keyboard-input","attention","F2")]);
            var manual=pc with{Jobs=[issue]};
            var urgent=store.View([manual],now).Single().Alerts.Single();
            if(urgent.Control!="test-F2"||urgent.Priority!="urgent")throw new Exception("Specific confirmed key missing");
            Expect(store.Dismiss(manual,new(urgent.Control,urgent.Evidence),now),204);
            if(store.View([manual],now).Single().Alerts.Count!=0)throw new Exception("Confirmed issue still open");
            if(DiagnosticFindings.Valid("device-test-local",[new("keyboard-input","attention","arbitrary")])||
                DiagnosticFindings.Valid("device-test-local",[new("keyboard-input","ok","W")]))throw new Exception("Invalid control metadata");
            // Transition policy is a separate opt-in; a legacy policy never grants it.
            store.Configure(id,true,now.AddDays(-1));
            var transition=new DeviceTransitionMinute(1000,25000,[20,0,0,0,0,15],[20,0,0,0,0,15],[3,0,0,0,0,1],[1,0,0,0,0,0]);
            DeviceUseMinute Transition(int ago)=>Sample(ago,1) with{Transitions=transition};
            Expect(store.Record(id,Transition(1),now),403);
            store.Configure(id,true,now.AddDays(-1),true);
            Expect(store.Record(id,Transition(1) with{Transitions=transition with{Rapid=new int[10]}},now),400);
            foreach(var minute in new[]{3,2,1}){Expect(store.Record(id,Transition(minute),now),204);Expect(store.Record(id,Transition(minute),now),204);}
            var trans=store.View([pc],now).Single();
            var candidate=trans.Alerts.Single(a=>a.Control=="transition-mouse-left");
            if(trans.TransitionCoverage is not {Minutes:3,CoveredMilliseconds:75000}||trans.Transitions.Single(t=>t.Control=="mouse-left") is not {Presses:60,Rapid:9,HoldDrops:3}||
               trans.Alerts.Any(a=>a.Control=="transition-keyboard-group")==false)
                throw new Exception("Transition cumulative evidence or deduplication");
            Expect(store.Dismiss(pc,new(candidate.Control,candidate.Evidence-1,true),now),409);
            Expect(store.Dismiss(pc,new(candidate.Control,candidate.Evidence,true),now),204);
            var reviewed=new DeviceUseStore(db).View([pc],now).Single();
            if(reviewed.Alerts.Any(a=>a.Control==candidate.Control)||reviewed.Reviews.Single(r=>r.Control==candidate.Control) is not {Outcome:"checked-ok"})throw new Exception("Confirmed review or acknowledgement");
            foreach(var minute in new[]{-1,-2,-3})Expect(store.Record(id,Transition(minute),now.AddMinutes(1-minute)),204);
            if(!store.View([pc],now.AddMinutes(5)).Single().Alerts.Any(a=>a.Control==candidate.Control))throw new Exception("New independent transition evidence suppressed");
            store.Configure(id,true,now,false);
            var revoked=store.View([pc],now).Single();
            if(revoked.TransitionEnabled||revoked.Transitions.Count!=0||revoked.TransitionCoverage!=null||revoked.Reviews.Count==0)throw new Exception("Transition opt-out or operator review persistence");
            Expect(store.Record(id,Transition(1),now),403);
            Console.WriteLine("PASS: transition opt-in, grouped totals, candidate threshold, exact review, recurrence and revocation");            Console.WriteLine("PASS: rolling 24-hour use, admission, deduplication, coverage, priority, durable dismissal and recurrence");
        }finally{Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();folder.Delete(true);}
    }
}
