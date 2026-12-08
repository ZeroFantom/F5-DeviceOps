using System.Diagnostics;
using F5.Shared;
static class LiveInspection {
    static readonly HashSet<string> Protected=new(StringComparer.OrdinalIgnoreCase){"explorer","dwm","winlogon","csrss","lsass","services","svchost","System","Idle","wininit","smss","taskhostw","sihost","ShellExperienceHost","StartMenuExperienceHost","SearchHost","SecurityHealthSystray","F5.Agent","F5.Service","F5.Automation","F5.Updater","F5.Setup","winws","warp-svc","Cloudflare WARP","fixnet","lghub","lghub_agent","lghub_updater","MSI.CentralServer","msiexec","setup","nvidia-smi"};
    static readonly int Session=Process.GetCurrentProcess().SessionId;
    static bool Allowed(Process p)=>p.SessionId==Session&&p.Id!=Environment.ProcessId&&!Protected.Contains(p.ProcessName)&&!p.ProcessName.StartsWith("F5.",StringComparison.OrdinalIgnoreCase)&&p.MainWindowHandle!=IntPtr.Zero;
    public static ProcessReport Read(ProcessLease lease,bool allowClose){string? result=null;if(lease.Close is {} c){try{using var p=Process.GetProcessById(c.Pid);if(!allowClose||p.StartTime.ToUniversalTime().Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture)!=c.StartedUtcTicks||!Allowed(p))result="Отклонено: процесс изменился или закрытие запрещено";else if(!p.CloseMainWindow())result="Приложение не приняло запрос закрытия";else{result=p.WaitForExit(1500)?"Процесс завершён":"Отправлен запрос закрытия; приложение ещё работает";}}catch{result="Процесс завершён или недоступен";}}
        var rows=new List<LiveProcess>();foreach(var p in Process.GetProcesses()){using(p){try{if(p.SessionId!=Session)continue;var n=p.ProcessName;if(n.Length>128)continue;rows.Add(new(p.Id,n,p.StartTime.ToUniversalTime().Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture),Math.Max(0,p.WorkingSet64),allowClose&&Allowed(p)));}catch{}}}return new(lease.Id,rows.OrderByDescending(p=>p.MemoryBytes).Take(512).ToArray(),lease.Close?.RequestId,result);
    }
}
