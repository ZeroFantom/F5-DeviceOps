using F5.Shared;

sealed partial class Updater {
    // No access to Task Scheduler, live processes or the real installation.
    static async Task AgentResumeSelfTest(){
        var temp=Directory.CreateTempSubdirectory("f5-resume-test-");
        try{
            var root=temp.FullName;
            var up=Directory.CreateDirectory(Path.Combine(root,"updater")).FullName;
            var agent=Directory.CreateDirectory(Path.Combine(root,"agent")).FullName;
            var receipt=Path.Combine(up,"agent-resume.json");
            var marker=Path.Combine(agent,UpdatePause.FileName);
            var now=DateTimeOffset.UtcNow;
            var r=new AgentResume(Guid.NewGuid().ToString("N"),"test-user",now,2);
            var pause=new UpdatePause(r.Id,now.AddMinutes(2));
            AgentResume? Read()=>TakeResume(receipt,marker,()=>throw new Exception("Unexpected legacy lookup"));
            if(Read()!=null||ResumeBlocked(root,up)||!ResumeAllowed(r,now)||
               ResumeAllowed(r with{Passes=0},now)||ResumeAllowed(r with{User=""},now)||
               ResumeAllowed(r,now.AddHours(2))||ResumeAllowed(r,now.AddMinutes(-1)))
                throw new Exception("Unsafe Agent restart eligibility");
            foreach(var file in new[]{Path.Combine(up,"transaction.json"),Path.Combine(root,"migration.json"),
                Path.Combine(up,"self-repair.json"),Path.Combine(up,"self-stage","pending","attempt.json")}){
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);File.WriteAllText(file,"");
                if(!ResumeBlocked(root,up))throw new Exception("Resume during maintenance");
                File.Delete(file);
            }
            Save(marker,pause with{Installer=true});
            if(Read()!=null||!File.Exists(marker))throw new Exception("Setup pause consumed");
            Save(marker,pause);Save(receipt,r);
            Directory.Move(agent,agent+".old");Directory.CreateDirectory(agent);
            if(Read()!=r)throw new Exception("Resume lost after Agent replacement");
            Directory.Delete(agent);Directory.Move(agent+".old",agent);
            if(Read()!=r||File.Exists(marker))throw new Exception("Rollback left Agent paused");
            Save(marker,pause with{Id=Guid.NewGuid().ToString("N")});
            try{Read();throw new Exception("Unrelated pause released");}catch(InvalidDataException){}
            if(!File.Exists(marker))throw new Exception("Another operation's marker removed");
            File.Delete(receipt);Save(marker,pause);
            if(TakeResume(receipt,marker,()=>r.User)!=r||Read()!=r)throw new Exception("Legacy resume lost");
        }finally{temp.Delete(true);}

        async Task Check(Func<int,AgentSample?> sample,bool expected,params int[] runs){
            int tick=0;var starts=new List<int>();
            var ok=await ResumeLoop(canRun=>{
                if(sample(tick) is {} value)return value;
                if(!canRun)return new(AgentState.Waiting);
                starts.Add(tick);return new(AgentState.Requested);
            },()=>{tick++;return Task.CompletedTask;});
            if(ok!=expected||!starts.SequenceEqual(runs)||tick>12)throw new Exception("Unsafe or unbounded task retry");
        }
        await Check(_=>new(AgentState.Blocked),false);
        await Check(_=>new(AgentState.Waiting),false);
        await Check(_=>new(AgentState.Observed,41),true);
        await Check(t=>new(AgentState.Observed,t+1),false);
        await Check(_=>null,false,0,5);
        await Check(t=>t<2?new(AgentState.Waiting):t>2?new(AgentState.Observed,42):null,true,2);
        await Check(t=>t==1?new(AgentState.Observed,42):t>5?new(AgentState.Observed,43):null,true,0,5);
        await Check(t=>t>0?new(AgentState.Blocked):null,false,0);
    }
}
