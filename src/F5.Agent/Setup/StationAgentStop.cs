using System.Diagnostics;
using System.Management;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using F5.Shared;

namespace F5.AgentInternal.Setup;

sealed partial class SetupForm {
    // All Agent modes share one executable. Installer, Worker and Studio must never be stopped as a tray client.
    static class StationAgent {
        static readonly string Image=Path.Combine(Agent,"F5.Agent.exe");
        static bool OurImage(string? image,int pid)=>pid!=Environment.ProcessId&&
            string.Equals(image,Image,StringComparison.OrdinalIgnoreCase);
        static bool ClientMode(string[] args)=>args is [] or ["--tray"] or ["--managed"] or
            ["--tray","--managed"] or ["--managed","--tray"];

        [DllImport("shell32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
        static extern IntPtr CommandLineToArgvW(string line,out int count);
        [DllImport("kernel32.dll")]
        static extern IntPtr LocalFree(IntPtr memory);

        static bool ClientCommand(string? line){
            if(string.IsNullOrWhiteSpace(line))return false;
            var argv=CommandLineToArgvW(line,out int count);
            if(argv==IntPtr.Zero)return false;
            try{
                if(count is <1 or >3)return false;
                var args=new string[count-1];
                for(int i=1;i<count;i++)args[i-1]=Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv,i*IntPtr.Size))??"";
                return ClientMode(args);
            }finally{LocalFree(argv);}
        }

        static bool IsClient(Process process){
            // The PID is bound to the open process throughout the lookup. Never record the command line.
            using var search=new ManagementObjectSearcher("SELECT CommandLine FROM Win32_Process WHERE ProcessId="+process.Id);
            search.Options.Timeout=TimeSpan.FromSeconds(5);
            using var rows=search.Get();
            foreach(ManagementObject row in rows)using(row)return ClientCommand(row["CommandLine"] as string);
            return false;
        }

        // Retain the handles until all decisions and waits for these particular instances are finished.
        static List<Process> Installed(){
            var result=new List<Process>();
            var candidates=Process.GetProcessesByName("F5.Agent");
            try{
                foreach(var process in candidates){
                    if(process.Id==Environment.ProcessId)continue;
                    try{
                        if(!OurImage(process.MainModule?.FileName,process.Id))continue;
                        _=process.SafeHandle;
                        if(!process.HasExited&&OurImage(process.MainModule?.FileName,process.Id))result.Add(process);
                    }catch(InvalidOperationException) when(process.HasExited){}
                }
                return result;
            }catch{
                result.Clear();
                throw new InstallationFailure("Не удалось проверить запущенный F5.Agent.exe. Закройте Agent и повторите установку.");
            }finally{foreach(var p in candidates)if(!result.Contains(p))p.Dispose();}
        }

        public static bool Running(){
            var running=Installed();
            foreach(var p in running)p.Dispose();
            return running.Count>0;
        }

        static bool ReviewClient(string? image,int pid,Func<bool> isClient)=>OurImage(image,pid)&&isClient();
        public static void CheckReviewClients(){
            // Unlike Installed(), review must also block other copies and unidentified modes.
            var candidates=Process.GetProcessesByName("F5.Agent");
            try{
                foreach(var process in candidates){
                    if(process.Id==Environment.ProcessId)continue;
                    bool client;
                    try{
                        _=process.SafeHandle;
                        if(process.HasExited)continue;
                        client=ReviewClient(process.MainModule?.FileName,process.Id,()=>IsClient(process));
                        if(process.HasExited)continue;
                    }catch(InvalidOperationException) when(process.HasExited){continue;}
                    catch(Exception e) when(e is not OutOfMemoryException){
                        throw new IOException("Не удалось проверить режим F5.Agent. Проверьте запущенные процессы и повторите проверку.");
                    }
                    if(!client)throw new IOException("Завершите Worker, Studio и другие режимы обслуживания F5.Agent. Обычный агент можно оставить открытым.");
                }
            }finally{foreach(var process in candidates)process.Dispose();}
        }

        static void CheckSessions(List<Process> clients){
            if(WorkerBusy())throw new InstallationFailure("Дождитесь завершения заданий F5 и закройте Worker.");
            var sessions=clients.Where(p=>!p.HasExited).Select(p=>p.SessionId).ToHashSet();
            var processes=Process.GetProcesses();
            try{
                foreach(var p in processes){
                    try{
                        if(UpdateSessionGuard.IsGame(p.ProcessName)&&sessions.Contains(p.SessionId))
                            throw new InstallationFailure("На станции запущена игра. Закройте её перед установкой.");
                    }catch(InvalidOperationException) when(p.HasExited){}
                }
            }finally{foreach(var p in processes)p.Dispose();}
        }

        static bool Drained(List<Process> clients)=>clients.All(p=>p.HasExited);
        static async Task<bool> WaitForExit(List<Process> clients,int seconds){
            var timer=Stopwatch.StartNew();
            while(!Drained(clients)&&timer.Elapsed<TimeSpan.FromSeconds(seconds))await Task.Delay(200);
            return Drained(clients);
        }

        static async Task StopLegacy(List<Process> clients,Action<string> notify){
            CheckSessions(clients);
            // Verify every remaining instance before stopping even the managed task.
            // A running Studio/Worker from the installation directory blocks the swap.
            foreach(var client in clients){
                if(client.HasExited)continue;
                try{
                    if(!IsClient(client)&&!client.HasExited)
                        throw new InstallationFailure("Занят другой режим F5.Agent. Закройте редактор или завершите задание.");
                }catch(InvalidOperationException) when(client.HasExited){}
            }
            // Earlier clients minimize on WM_CLOSE and ignore a pause after recent desktop input.
            // Stop only the validated scheduled task, then handle manually started clients separately.
            ClientReplacement.CheckTasks();
            dynamic? task=ExistingTask(AgentTask);
            if(task is not null&&(int)task.GetInstances(0).Count!=0){
                notify("Остановка задачи прежнего Agent");
                task.Stop(0);
                if(await WaitForExit(clients,4))return;
            }
            CheckSessions(clients);
            foreach(var client in clients){
                if(client.HasExited)continue;
                try{
                    if(!IsClient(client))throw new InstallationFailure("Занят другой режим F5.Agent. Закройте редактор или завершите операцию.");
                    if(client.HasExited)continue;
                    notify("Завершение прежнего клиента F5.Agent");
                    client.Kill(entireProcessTree:false);
                }catch(InvalidOperationException) when(client.HasExited){}
            }
        }

        public static void CheckPauseMarker(string marker,DateTimeOffset now){
            // A setup crash can leave an expired request behind. Only replace a known,
            // expired request, atomically, while the maintenance locks are held.
            if(UpdaterPathAbsent(marker))return;
            UpdatePause? previous;
            try{previous=JsonSerializer.Deserialize<UpdatePause>(ReadMigrationText(marker,1024));}
            catch(JsonException){previous=null;}
            if(previous==null||!Guid.TryParseExact(previous.Id,"N",out _)||previous.ExpiresAt==default)
                throw new InstallationFailure("Повреждён файл паузы Agent "+UpdatePause.FileName+". Проверьте прежнюю установку.");
            if(previous.ExpiresAt>now)
                throw new InstallationFailure("Уже запрошена пауза Agent. Дождитесь окончания другого обновления.");
        }

        public static async Task Stop(Action<string> notify,Action markPaused){
            if(WorkerBusy())throw new InstallationFailure("Закройте Worker и дождитесь завершения заданий.");
            var clients=Installed();
            try{
                if(clients.Count==0)return;
                NoLink(Agent);NoLink(Image);
                var dll=Path.Combine(Agent,"F5.Agent.dll");NoLink(dll);
                var assembly=AssemblyName.GetAssemblyName(dll);
                if(assembly.Name!="F5.Agent"||assembly.Version==null)
                    throw new InstallationFailure("Не удалось подтвердить версию установленного Agent.");
                var legacy=assembly.Version<new Version(1,1,21);
                CheckSessions(clients);
                ClientReplacement.CheckTasks();
                var marker=Path.Combine(Agent,UpdatePause.FileName);
                CheckPauseMarker(marker,DateTimeOffset.UtcNow);
                notify("Остановка установленного Agent перед заменой файлов");
                var request=new UpdatePause(Guid.NewGuid().ToString("N"),DateTimeOffset.UtcNow.AddSeconds(50),Installer:true);
                WriteMigration(marker,request);
                markPaused();
                try{
                    if(!await WaitForExit(clients,legacy?6:25)&&legacy)await StopLegacy(clients,notify);
                    if(!await WaitForExit(clients,5)||Running())
                        throw new InstallationFailure("Agent не завершился. Проверьте незавершённые задания, игры и окна обслуживания.");
                    dynamic? task=ExistingTask(AgentTask);
                    if(task is not null){
                        for(int i=0;i<20&&(int)task.GetInstances(0).Count!=0;i++)await Task.Delay(200);
                        if((int)task.GetInstances(0).Count!=0)throw new InstallationFailure("Планировщик ещё не завершил задачу Agent.");
                    }
                    notify("Процессы установленного Agent завершены");
                }finally{File.Delete(marker);}
            }finally{foreach(var client in clients)client.Dispose();}
        }

        public static void SelfTest(){
            var otherPid=Environment.ProcessId+1;
            if(OurImage(Image,Environment.ProcessId)||OurImage(Path.Combine(Agent,"other","F5.Agent.exe"),otherPid)||
                OurImage(Image+".old",otherPid)||!OurImage(Image.ToUpperInvariant(),otherPid)||
                !ClientMode([])||!ClientMode(["--tray","--managed"])||!ClientMode(["--managed","--tray"])||
                ClientMode(["--worker"])||ClientMode(["--tray","--studio"])||ClientMode(["--station-upgrade"])||
                ClientMode(["--managed-install-stdin"])||ClientMode(["--setup"])||ClientMode(["--agent-mode","worker"]))
                throw new Exception("Installer Agent identification failed");
            if(OperatingSystem.IsWindows()){
                var prefix="\""+Image+"\"";
                if(!ClientCommand(prefix)||!ClientCommand(prefix+" --tray --managed")||ClientCommand(prefix+" --worker")||
                    ClientCommand(prefix+" --managed --setup")||ClientCommand(prefix+" \"--tray --managed\""))
                    throw new Exception("Agent command line mode detection");
                bool Allowed(string? image,string? command)=>ReviewClient(image,otherPid,()=>ClientCommand(command));
                if(!Allowed(Image,prefix)||!Allowed(Image,prefix+" --tray")||!Allowed(Image,prefix+" --managed")||
                   !Allowed(Image,prefix+" --managed --tray")||!Allowed(Image,prefix+" --tray --managed")||
                   Allowed(null,prefix)||Allowed(Path.Combine(Agent,"other","F5.Agent.exe"),prefix+" --tray")||
                   Allowed(Image,null)||Allowed(Image,"")||Allowed(Image,prefix+" --unknown")||
                   Allowed(Image,prefix+" --worker")||Allowed(Image,prefix+" --studio")||
                   Allowed(Image,prefix+" --worker-job "+Guid.NewGuid().ToString("N"))||Allowed(Image,prefix+" --setup"))
                    throw new Exception("Automation review must allow only verified installed clients");
            }
            Console.WriteLine("PASS: station client identity, manual and tray roles, installer and worker isolation");
        }
    }

    static Task WaitForClientFiles()=>StationFileRelease.WaitAsync(Path.Combine(Root,"bin"),Agent,
        Path.Combine(UpdaterRoot,"bin"),()=>Idle()&&!StationImageRunning());
}
