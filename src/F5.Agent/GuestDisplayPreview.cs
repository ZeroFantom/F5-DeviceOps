using System.Diagnostics;
using System.Globalization;
namespace F5.AgentInternal;

// Independent, unelevated preview process. The only commit is an explicit 'keep' on the inherited pipe.
// It owns the rollback even if the main UI disappears. No registry persistence or administrative action.
internal static class GuestDisplayPreview {
    internal record Mode(int Width,int Height,int Hz);
    internal static bool Valid(int w,int h,int hz)=>(w==0&&h==0||w is >=1024 and <=7680&&h is >=720 and <=4320)&&(hz==0||hz is >=50 and <=500)&&(w!=0||hz!=0);
    internal static Mode? Parse(string? value){
        if(value==null||value.Length>24)return null;var p=value.Split(',');
        return p.Length==3&&int.TryParse(p[0],NumberStyles.None,CultureInfo.InvariantCulture,out int w)&&int.TryParse(p[1],NumberStyles.None,CultureInfo.InvariantCulture,out int h)&&int.TryParse(p[2],NumberStyles.None,CultureInfo.InvariantCulture,out int f)&&Valid(w,h,f)?new(w,h,f):null;
    }
    static bool Alive(Process parent){try{return !parent.HasExited;}catch{return false;}}
    internal static int Worker(string requested,string owner){
        if(!Console.IsInputRedirected||!Console.IsOutputRedirected||!int.TryParse(owner,out int pid)||Parse(requested) is not {} mode||!GuestUiAutomation.GuestDesktop())return 2;
        try{
            using var self=Process.GetCurrentProcess();using var parent=Process.GetProcessById(pid);
            if(parent.Id==self.Id||parent.SessionId!=self.SessionId||!string.Equals(parent.MainModule?.FileName,Environment.ProcessPath,StringComparison.OrdinalIgnoreCase)||GuestUiAutomation.ForegroundPid()!=pid)return 2;
            using var mutex=new Mutex(true,@"Local\F5DeviceOpsGuestDisplayPreview",out bool acquired);if(!acquired)return 2;
            bool Allowed()=>Alive(parent)&&GuestUiAutomation.GuestDesktop()&&GuestUiAutomation.ForegroundPid()==pid&&!GuestResources.GameRunning();
            var pipe=Task.Run(()=>Console.ReadLine());
            bool confirmed=false;
            var result=global::DisplayInventory.Preview(mode.Width,mode.Height,mode.Hz,()=>Allowed()&&(!pipe.IsCompleted||confirmed),()=>{
                var until=Stopwatch.StartNew();
                while(until.Elapsed<TimeSpan.FromSeconds(15)){
                    if(!Allowed())return false;
                    if(pipe.IsCompleted){confirmed=pipe.IsCompletedSuccessfully&&pipe.Result=="keep"&&Allowed();return confirmed;}
                    Thread.Sleep(100);
                }
                return false;
            },()=>{Console.WriteLine("preview");Console.Out.Flush();});
            // Confirmation may have completed the pipe; final native readback does not require the pipe to remain open.
            Console.WriteLine(result);Console.Out.Flush();return result is "kept" or "restored" or "unchanged"?0:1;
        }catch{return 1;}
    }
    internal static async Task<GuestActionResult> Run(string? value,Func<bool> allowed,Func<CancellationToken,Task<bool>> confirm,CancellationToken ct){
        if(Parse(value)==null||!allowed()||GuestResources.GameRunning())return new(false,GuestMcp.Denied);
        var exe=Environment.ProcessPath;
        if(exe==null||!Path.GetFileName(exe).Equals("F5.Agent.exe",StringComparison.OrdinalIgnoreCase))return new(false,"Пробный режим доступен только в установленном агенте.");
        var start=new ProcessStartInfo(exe){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true};
        start.ArgumentList.Add("--guest-display-preview");start.ArgumentList.Add(value!);start.ArgumentList.Add(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
        using var child=Process.Start(start)??throw new IOException("Не удалось запустить контроль отката");
        string? result=null;bool keep=false;
        try{
            var first=await child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(20),ct);
            if(first=="preview"){
                using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);limit.CancelAfter(TimeSpan.FromSeconds(13));
                try{keep=await confirm(limit.Token)&&allowed()&&!ct.IsCancellationRequested&&!GuestResources.GameRunning();}catch(OperationCanceledException){}
                if(keep){await child.StandardInput.WriteLineAsync("keep");await child.StandardInput.FlushAsync();}
                child.StandardInput.Close();
                result=await child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(20));
            }else result=first;
        }catch{/* EOF requests rollback, including on parent shutdown. */}
        finally{
            try{child.StandardInput.Close();}catch{}
            try{await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(25));}catch{/* Never kill the independent rollback worker. */}
        }
        if(result=="kept"&&keep&&child.HasExited&&child.ExitCode==0)return new(true,"Новый режим подтверждён. Он применён без записи в реестр.");
        if(result=="unchanged"&&child.HasExited&&child.ExitCode==0)return new(true,"Монитор уже работает в запрошенном режиме.");
        if(result=="restored"&&child.HasExited&&child.ExitCode==0)return new(false,"Предыдущий режим монитора восстановлен.");
        if(result is "unsupported" or "cancelled")return new(false,"Пробный режим недоступен: требуется один монитор, поддерживаемый драйвером режим и свободный рабочий стол.");
        return new(false,"Не удалось подтвердить итоговый режим или откат. Проверьте настройки Windows или обратитесь к администратору.");
    }
    internal static void SelfTest(){
        if(Parse("0,0,240")!=new Mode(0,0,240)||Parse("1920,1080,0")!=new Mode(1920,1080,0)||Parse("0,0,0")!=null||Parse("0,1080,60")!=null||Parse("1920,1080,999")!=null||Parse("800,600,0")!=null||Parse("1024,768,0")!=new Mode(1024,768,0)||Parse("1080,1080,0")!=new Mode(1080,1080,0)||Parse("1920,1080,60,1")!=null)throw new InvalidOperationException("Guest display preview validation failed");
        global::DisplayInventory.PreviewSelfTest();
        Console.WriteLine("PASS: bounded guest display preview dimensions and refresh");
    }
}
