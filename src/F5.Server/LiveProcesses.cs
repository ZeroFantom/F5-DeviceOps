using F5.Shared;
sealed class LiveProcesses {
    sealed class State { public required string Id; public string? Dialog; public StudioWindow? Window; public DateTimeOffset Until; public DateTimeOffset? At; public LiveProcess[] Rows=[]; public ProcessClose? Pending; public string? Result; public DateTimeOffset? Sent; public string? SentId; }
    readonly object gate=new();readonly Dictionary<string,State> states=new();
    readonly string audit;
    public LiveProcesses(string root){audit=Path.Combine(root,"process-actions.log");}
    static bool ValidId(string? id)=>Guid.TryParseExact(id,"N",out _);
    State? Active(string pc){if(states.TryGetValue(pc,out var s)){if(s.Until>DateTimeOffset.UtcNow)return s;states.Remove(pc);}return null;}
    public object Renew(string pc,string lease,string? dialog=null){
        if(dialog is not (null or "application")&&GuestScenarioCatalog.Find(dialog)==null)throw new InvalidDataException("Окно не поддерживается");
        lock(gate){if(!ValidId(lease))throw new InvalidDataException("Invalid lease");var s=Active(pc);if(s!=null&&(s.Id!=lease||s.Dialog!=dialog))throw new InvalidDataException("Другой оператор просматривает ПК");if(s==null){foreach(var id in states.Keys.ToArray())Active(id);if(states.Count>=16)throw new InvalidDataException("Лимит активных просмотров");states[pc]=s=new State{Id=lease,Dialog=dialog};}s.Until=DateTimeOffset.UtcNow.AddSeconds(15);return new {at=s.At,window=s.Window,processes=s.Rows,result=s.Result,pending=s.Pending!=null||s.Sent!=null};}}
    public void Stop(string pc,string lease){lock(gate){if(Active(pc)?.Id==lease)states.Remove(pc);}}
    public ProcessLease? Poll(string pc){lock(gate){var s=Active(pc);if(s==null||s.Window!=null)return null;var p=s.Pending;s.Pending=null;if(p!=null){s.Sent=DateTimeOffset.UtcNow;s.SentId=p.RequestId;}if(s.Sent is {} t&&DateTimeOffset.UtcNow-t>TimeSpan.FromSeconds(20)){s.Sent=null;s.SentId=null;s.Result="Подтверждение закрытия не получено";}return new(s.Id,p,s.Dialog);}}
    public bool Report(string pc,ProcessReport report){lock(gate){var s=Active(pc);if(s==null||s.Id!=report.LeaseId||report.Processes is not {Length:<=512}||report.Processes.Any(p=>p==null||p.Pid<=0||p.Name is not {Length:>0 and <=128}||!long.TryParse(p.StartedUtcTicks,out var ticks)||ticks<=0||p.MemoryBytes<0)||report.Result?.Length>256)return false;if(report.Window is {} window){
            if(s.Dialog==null||s.Dialog!=window.Dialog||!window.Valid())return false;
            s.Window=window;
        }
        s.Rows=s.Dialog==null?report.Processes:[];
        s.At=DateTimeOffset.UtcNow;if(report.RequestId!=null&&s.Sent!=null&&report.RequestId==s.SentId){s.Sent=null;s.SentId=null;s.Result=report.Result??"Нет результата";Audit(pc,"result "+report.RequestId+" "+s.Result);}return true;}}
    public void Close(string pc,CloseRequest req){lock(gate){var s=Active(pc);if(s==null||s.Id!=req.LeaseId||s.At==null||DateTimeOffset.UtcNow-s.At>TimeSpan.FromSeconds(12)||s.Pending!=null||s.Sent!=null)throw new InvalidDataException("Просмотр устарел или команда выполняется");var row=s.Rows.FirstOrDefault(p=>p.Pid==req.Pid&&p.StartedUtcTicks==req.StartedUtcTicks&&p.CanClose)??throw new InvalidDataException("Процесс недоступен для закрытия");var cmd=new ProcessClose(Guid.NewGuid().ToString("N"),row.Pid,row.StartedUtcTicks);Audit(pc,"request "+cmd.RequestId+" PID="+row.Pid+" "+row.Name);s.Pending=cmd;s.Result=null;}}
    void Audit(string pc,string message){File.AppendAllText(audit,$"{DateTimeOffset.UtcNow:O} {pc} {message.Replace('\r',' ').Replace('\n',' ')}\n");}
}
