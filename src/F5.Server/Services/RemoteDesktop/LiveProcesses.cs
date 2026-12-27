using F5.Shared;
sealed class LiveProcesses {
    sealed class State { public required string Id; public bool Startup; public StartupItem[]? Items; public StartupChange? Change; public string? Dialog; public StudioWindow? Window; public DateTimeOffset Until; public DateTimeOffset? At; public LiveProcess[] Rows=[]; public ProcessClose? Pending; public string? Result; public DateTimeOffset? Sent; public string? SentId; }
    readonly object gate=new();readonly Dictionary<string,State> states=new();
    readonly string audit;
    public LiveProcesses(string root){audit=Path.Combine(root,"process-actions.log");}
    internal static void SelfTest(){
        var dir=Directory.CreateTempSubdirectory("f5-view-");
        try{
            var live=new LiveProcesses(dir.FullName);
            var lease=Guid.NewGuid().ToString("N");
            int wakes=0;
            for(int i=0;i<3;i++)live.Renew("fixture",lease,onStart:()=>wakes++);
            if(wakes!=1||!live.Report("fixture",new(lease,[new(42,"demo","12345",1024,true),new(43,"protected","12346",2048,false)])))
                throw new Exception("Process lease start");
            foreach(var bad in new[]{new CloseRequest(lease,42,"12344"),new CloseRequest(lease,43,"12346")}){
                try{live.Close("fixture",bad);throw new Exception("Stale or protected row accepted");}
                catch(InvalidDataException){}
            }
            live.Close("fixture",new(lease,42,"12345"));
            var action=live.Poll("fixture")?.Close;
            if(action?.Pid!=42||live.Poll("fixture")?.Close!=null)throw new Exception("Process request delivery");
            live.Report("fixture",new(lease,[],action.RequestId,"test-ok"));
            var state=System.Text.Json.JsonSerializer.SerializeToElement(live.Renew("fixture",lease));
            if(state.GetProperty("serverNow").GetDateTimeOffset()<state.GetProperty("at").GetDateTimeOffset()||
               state.GetProperty("result").GetString()!="test-ok")throw new Exception("Process result or clock");
            live.Stop("fixture",lease);
            if(live.Poll("fixture")!=null)throw new Exception("Lease stop");
            live.Renew("fixture",lease,startup:true);
            var item=new StartupItem(new string('A',64),"run","Steam",true,true);
            foreach(var invalid in new[]{item with{Source="machine-run"},item with{Source="unknown"},item with{Name="F5.Agent"},
                item with{Source="machine-run32",Name="Logitech G HUB"},item with{Name="VPN"},
                item with{Name="SecurityHealth"},item with{Enabled=null},item with{Restriction="protected"}})
                if(live.Report("fixture",new(lease,[],Startup:[invalid])))throw new Exception("Unsafe startup row");
            if(!live.Report("fixture",new(lease,[],Startup:[item with{CanChange=false}])))throw new Exception("Read-only startup report");
            try{live.ChangeStartup("fixture",new(lease,item.Id,false));throw new Exception("Read-only change accepted");}
            catch(InvalidDataException){}
            var shared=item with{Source="machine-run",Name="Logitech G HUB"};
            if(!live.Report("fixture",new(lease,[],Startup:[shared with{CanChange=false,Restriction="access"}])))
                throw new Exception("Shared read-only row");
            try{live.ChangeStartup("fixture",new(lease,shared.Id,false));throw new Exception("Shared restriction bypassed");}
            catch(InvalidDataException){}
            if(!live.Report("fixture",new(lease,[],Startup:[shared])))throw new Exception("Shared G HUB row");
            if(!live.Report("fixture",new(lease,[],Startup:[item])))throw new Exception("Startup report");
            live.ChangeStartup("fixture",new(lease,item.Id,false));
            if(live.Poll("fixture")?.Change?.Id!=item.Id||live.Poll("fixture")?.Change!=null)throw new Exception("Startup delivery");
            live.Stop("fixture",lease);
            Console.WriteLine("PASS: process lease, wake, PID reuse, protected row, one-shot delivery and server clock");
        }finally{dir.Delete(true);}
    }
    static bool ValidId(string? id)=>Guid.TryParseExact(id,"N",out _);
    State? Active(string pc){if(states.TryGetValue(pc,out var s)){if(s.Until>DateTimeOffset.UtcNow)return s;states.Remove(pc);}return null;}
    public object Renew(string pc,string lease,string? dialog=null,bool startup=false,Action? onStart=null){
        if(startup&&dialog!=null)throw new InvalidDataException("Выберите один режим");
        if(dialog is not (null or "application")&&GuestScenarioCatalog.Find(dialog)==null)throw new InvalidDataException("Окно не поддерживается");
        lock(gate){if(!ValidId(lease))throw new InvalidDataException("Invalid lease");var s=Active(pc);if(s!=null&&(s.Id!=lease||s.Dialog!=dialog||s.Startup!=startup))throw new InvalidDataException("Другой оператор просматривает ПК");if(s==null){foreach(var id in states.Keys.ToArray())Active(id);if(states.Count>=16)throw new InvalidDataException("Лимит активных просмотров");states[pc]=s=new State{Id=lease,Dialog=dialog,Startup=startup};onStart?.Invoke();}s.Until=DateTimeOffset.UtcNow.AddSeconds(15);return new {at=s.At,serverNow=DateTimeOffset.UtcNow,window=s.Window,processes=s.Rows,startup=s.Items,result=s.Result,pending=s.Pending!=null||s.Change!=null||s.Sent!=null};}}
    // Observe the active inspection without consuming pending actions or creating an offer.
    internal bool Busy(string pc){lock(gate)return Active(pc)!=null;}
    public void Stop(string pc,string lease){lock(gate){if(Active(pc)?.Id==lease)states.Remove(pc);}}
    // A one-shot Studio scan never repeats a provider error or a completed snapshot.
    static bool StudioDone(State s)=>s.Dialog!=null&&(s.Window!=null||s.Result is "uia-unsupported" or "studio-incomplete" or "studio-interrupted" or "studio-empty");
    public ProcessLease? Poll(string pc){lock(gate){var s=Active(pc);if(s==null||StudioDone(s))return null;var change=s.Change;s.Change=null;
        if(change!=null){s.Sent=DateTimeOffset.UtcNow;s.SentId=change.RequestId;}
        var p=s.Pending;s.Pending=null;if(p!=null){s.Sent=DateTimeOffset.UtcNow;s.SentId=p.RequestId;}if(s.Sent is {} t&&DateTimeOffset.UtcNow-t>TimeSpan.FromSeconds(20)){s.Sent=null;s.SentId=null;s.Result="Подтверждение операции не получено";}return new(s.Id,p,s.Dialog,s.Startup,change);}}
    public bool Report(string pc,ProcessReport report){lock(gate){var s=Active(pc);if(s==null||s.Id!=report.LeaseId||report.Processes is not {Length:<=512}||report.Processes.Any(p=>p==null||p.Pid<=0||p.Name is not {Length:>0 and <=128}||!long.TryParse(p.StartedUtcTicks,out var ticks)||ticks<=0||p.MemoryBytes<0)||report.Result?.Length>256)return false;
        if(s.Startup){
            if(report.Startup is { } entries&&(entries.Length>256||entries.Any(e=>e==null||e.Id is not {Length:64}||!e.Id.All(Uri.IsHexDigit)||
                e.Name is not {Length:>0 and <=160}||e.Name.Any(char.IsControl)||
                e.Source is not ("run" or "folder" or "machine-run" or "machine-run32" or "common-folder" or "msix")||
                e.Restriction is not (null or "shared" or "package" or "unknown" or "protected" or "unverified" or "session" or "folder" or "access")||
                e.Source=="msix"&&e.Enabled.HasValue||e.CanChange&&!e.Editable())||
                entries.Select(e=>e.Id).Distinct().Count()!=entries.Length))return false;
            s.Items=report.Startup;
        }else if(report.Startup!=null)return false;
        if(s.Dialog!=null){
            if(StudioDone(s)||report.RequestId!=null||report.Processes.Length!=0)return false;
            if(report.Window is {} window){
                if(s.Dialog!=window.Dialog||!window.Valid()||report.Result!=null)return false;
                s.Window=window;
            }
            if(report.Result is not (null or "studio-busy" or "studio-focus" or "uia-unsupported" or "studio-incomplete" or "studio-interrupted" or "studio-empty"))return false;
            s.Result=report.Result;
        }else if(report.Window!=null)return false;
        s.Rows=!s.Startup&&s.Dialog==null?report.Processes:[];
        s.At=DateTimeOffset.UtcNow;if(report.RequestId!=null&&s.Sent!=null&&report.RequestId==s.SentId){s.Sent=null;s.SentId=null;s.Result=report.Result??"Нет результата";Audit(pc,"result "+report.RequestId+" "+s.Result);}return true;}}
    public void ChangeStartup(string pc,StartupRequest req){
        lock(gate){
            var s=Active(pc);
            if(s==null||!s.Startup||s.Id!=req.LeaseId||s.At==null||DateTimeOffset.UtcNow-s.At>TimeSpan.FromSeconds(12)||
                s.Change!=null||s.Sent!=null||s.Items?.Any(x=>x.Id==req.Id&&x.Enabled==!req.Enabled&&x.Editable())!=true)
                throw new InvalidDataException("Автозагрузка изменилась или запрос выполняется. Дождитесь обновления.");
            var change=new StartupChange(Guid.NewGuid().ToString("N"),req.Id,req.Enabled);
            Audit(pc,$"startup {change.RequestId} {change.Id} {change.Enabled}");
            s.Change=change;s.Result=null;
        }
    }
    public void Close(string pc,CloseRequest req){lock(gate){var s=Active(pc);if(s==null||s.Id!=req.LeaseId||s.At==null||DateTimeOffset.UtcNow-s.At>TimeSpan.FromSeconds(12)||s.Pending!=null||s.Sent!=null)throw new InvalidDataException("Просмотр устарел или команда выполняется");var row=s.Rows.FirstOrDefault(p=>p.Pid==req.Pid&&p.StartedUtcTicks==req.StartedUtcTicks&&p.CanClose)??throw new InvalidDataException("Процесс недоступен для закрытия");var cmd=new ProcessClose(Guid.NewGuid().ToString("N"),row.Pid,row.StartedUtcTicks);Audit(pc,"request "+cmd.RequestId+" PID="+row.Pid+" "+row.Name);s.Pending=cmd;s.Result=null;}}
    void Audit(string pc,string message){File.AppendAllText(audit,$"{DateTimeOffset.UtcNow:O} {pc} {message.Replace('\r',' ').Replace('\n',' ')}\n");}
}
