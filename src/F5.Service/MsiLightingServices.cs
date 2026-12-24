using System.Diagnostics;
using System.Management;
using System.ServiceProcess;
using System.Text.Json;
using F5.Shared;

// A fixed switch for the installed console agent. No PID, service name,
// executable or command line is accepted from a pipe client.
internal static class MsiLightingServices {
    static readonly SemaphoreSlim Gate=new(1,1);
    static string StateFile=>OpenRgbMachine.PausedFile;
    const string Mystic="Mystic_Light_Service",Central="MSI.CentralServer";
    const string Fury="FURYControllerService",FuryService="FURYController_Service";
    const string CenterService="MSI_Center_Service";
    static string BrokerFile=>Path.Combine(OpenRgbMachine.Root,"msi-center-broker.json");
    static bool Same(string? value,string expected)=>string.Equals(value,expected,StringComparison.OrdinalIgnoreCase);
    static bool CenterPath(string path,string pf,string x86){
        if(!path.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)||path.Split(Path.DirectorySeparatorChar).Any(x=>x is ".." or "."))return false;
        if(new[]{pf,x86}.Any(root=>root.Length>0&&path.StartsWith(Path.Combine(root,"MSI","MSI Center")+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)))return true;
        var store=Path.Combine(pf,"WindowsApps")+Path.DirectorySeparatorChar;
        if(pf.Length==0||!path.StartsWith(store,StringComparison.OrdinalIgnoreCase))return false;
        var package=path[store.Length..].Split(Path.DirectorySeparatorChar)[0];
        return package.StartsWith("9426MICRO-STARINTERNATION.MSICenter_",StringComparison.OrdinalIgnoreCase)&&
            package.EndsWith("__kzh8wxbdkxb8p",StringComparison.OrdinalIgnoreCase);
    }
    static bool CenterPath(string path)=>CenterPath(path,Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
    static bool Known(string path,string name,string pf,string x86){
        if(!Same(Path.GetFileName(path),name+".exe"))return false;
        if(Same(name,Fury))return x86.Length>0&&Same(path,Path.Combine(x86,"Kingston Fury","FuryCTRL_SDK",Fury+".exe"));
        return CenterPath(path,pf,x86)||Same(name,Mystic)&&new[]{pf,x86}.Any(root=>root.Length>0&&
            path.StartsWith(Path.Combine(root,"MSI")+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase));
    }
    static bool Trusted(string? path,string name){
        if(path==null||!Known(path,name,Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)))return false;
        LauncherWorkflow.RequireOrdinaryFile(path);
        return true;
    }
    // Never touch a shared service host. A Center helper must be in the
    // verified install tree, and the SCM image must also match before a stop.
    static string? Owner(string process,string[] owners){
        if(owners.Length==0&&!Same(process,Mystic)&&!Same(process,Fury))return null;
        if(owners.Length==1&&(Same(owners[0],Same(process,Fury)?FuryService:process)||
            Same(process,Central)&&Same(owners[0],CenterService)))return owners[0];
        throw new InvalidOperationException("Unexpected lighting service owner.");
    }
    static bool MatchesImage(string path,string? command){
        if(string.IsNullOrWhiteSpace(command))return false;
        var text=command.Trim();
        string expected=text.StartsWith('"')?"\""+path+"\"":path;
        return text.StartsWith(expected,StringComparison.OrdinalIgnoreCase)&&
            (text.Length==expected.Length||char.IsWhiteSpace(text[expected.Length]));
    }
    static void ValidateService(string name,string path){
        var process=Path.GetFileNameWithoutExtension(path);
        if(!Trusted(path,process)||Owner(process,[name])==null)
            throw new InvalidOperationException("Unexpected lighting service.");
        using var key=Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\"+name);
        if(!MatchesImage(path,key?.GetValue("ImagePath") as string))
            throw new InvalidOperationException("Lighting service image changed.");
    }
    static void Write<T>(string destination,T value){
        var tmp=destination+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            using(var file=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                JsonSerializer.Serialize(file,value);file.Flush(true);
            }
            File.Move(tmp,destination,true);
        }finally{File.Delete(tmp);}
    }
    static void Save(Dictionary<string,string> stopped)=>Write(StateFile,stopped);
    static void PauseOne(Dictionary<string,string> stopped,string name,string path,Action save,Action stop){
        stopped[name]=path;
        save();
        stop();
    }
    static void RestoreEach(Dictionary<string,string> stopped,Action<string,string> resume,Action save){
        List<Exception> errors=[];
        foreach(var (name,path) in stopped.Reverse().ToArray()){
            try{resume(name,path);stopped.Remove(name);save();}
            catch(Exception e) when(e is not OutOfMemoryException){errors.Add(e);}
        }
        if(errors.Count!=0)throw new AggregateException("Lighting service recovery incomplete.",errors);
    }
    static bool DisableAuto(string service,string? mode)=>Same(service,FuryService)&&Same(mode,"Auto");
    // Only the verified, dedicated Kingston lighting service can reserve DRAM
    // across both controllers. Leave it manually startable in Windows Services.
    static void ReleaseMemory(string name,string path){
        if(!Same(name,FuryService))throw new InvalidOperationException("Unexpected RAM service.");
        ValidateService(name,path);
        using var entry=new ManagementObject("Win32_Service.Name='"+FuryService+"'");
        entry.Get();
        if(!MatchesImage(path,entry["PathName"] as string))throw new InvalidOperationException("Kingston service changed.");
        if(!DisableAuto(name,entry["StartMode"] as string))return;
        if(Convert.ToUInt32(entry.InvokeMethod("ChangeStartMode",new object[]{"Manual"}))!=0)
            throw new InvalidOperationException("Не удалось отключить автозапуск службы FURY CTRL.");
        entry.Get();
        if(!Same(entry["StartMode"] as string,"Manual"))throw new InvalidOperationException("FURY CTRL startup unchanged.");
    }
    static void Restore(Dictionary<string,string> stopped){
        RestoreEach(stopped,(name,path)=>{
            // Older versions journaled FURY along with MSI. Re-enabling it
            // during an MSI retry would immediately reclaim the memory.
            if(Same(name,FuryService)){ReleaseMemory(name,path);return;}
            ValidateService(name,path);
            using var svc=new ServiceController(name);
            if(!Same(svc.ServiceName,name))throw new InvalidOperationException("Service changed.");
            if(svc.Status==ServiceControllerStatus.Running)return;
            if(svc.Status==ServiceControllerStatus.StopPending)svc.WaitForStatus(ServiceControllerStatus.Stopped,TimeSpan.FromSeconds(4));
            if(svc.Status==ServiceControllerStatus.Stopped)svc.Start();
            svc.WaitForStatus(ServiceControllerStatus.Running,TimeSpan.FromSeconds(6));
        },()=>Save(stopped));
        File.Delete(BrokerFile);
        File.Delete(StateFile);
    }
    static List<(int Pid,string Path,int Session)> Candidates(bool memoryOnly){
        // WMI can see the SYSTEM brokers that an unelevated desktop cannot.
        var filter=memoryOnly?"Name='FURYControllerService.exe'":
            "Name='FURYControllerService.exe' OR Name='Mystic_Light_Service.exe' OR Name='MSI.CentralServer.exe' OR Name='MSI_Center_Service.exe' OR ExecutablePath LIKE '%MSI Center%' OR ExecutablePath LIKE '%MICRO-STARINTERNATION.MSICenter%'";
        using var search=new ManagementObjectSearcher("SELECT ProcessId,ExecutablePath,SessionId,Name FROM Win32_Process WHERE "+filter);
        using var matches=search.Get();
        List<(int,string,int)> found=[];
        foreach(ManagementObject row in matches){
            using(row){
                var path=row["ExecutablePath"] as string??throw new InvalidOperationException("Cannot verify controller path.");
                var key=Path.GetFileNameWithoutExtension((string)row["Name"]);
                if(!CenterPath(path)&&!Same(key,Central)&&!Same(key,Mystic)&&!Same(key,CenterService)&&!Same(key,Fury))continue;
                if(!Trusted(path,key)||CenterPath(path)&&OpenRgbMachine.IsMsiMaintenance(path))throw new InvalidOperationException("Unexpected or busy controller image.");
                found.Add((Convert.ToInt32(row["ProcessId"]),path,Convert.ToInt32(row["SessionId"])));
            }
        }
        return found;
    }
    static string? OwnerForPid(int pid,string key){
        using var search=new ManagementObjectSearcher("SELECT Name FROM Win32_Service WHERE ProcessId = "+pid);
        using var services=search.Get();
        return Owner(key,services.Cast<ManagementObject>().Select(s=>(string)s["Name"]).ToArray());
    }
    static void Pause(Dictionary<string,string> stopped,CancellationToken ct,bool memoryOnly=false){
        var candidates=Candidates(memoryOnly);
        // Stop owned services first so they cannot recreate brokers while closing.
        foreach(bool helpers in new[]{false,true}){
            foreach(var (pid,path,session) in candidates){
                ct.ThrowIfCancellationRequested();
                if(session!=0)continue; // desktop processes belong to the agent
                Process proc;
                try{proc=Process.GetProcessById(pid);}catch(ArgumentException){continue;}
                using(proc){
                    _=proc.SafeHandle;
                    if(proc.HasExited)continue;
                    var key=Path.GetFileNameWithoutExtension(path);
                    if(proc.SessionId!=0||!Same(proc.MainModule?.FileName,path)||!Trusted(path,key))
                        throw new InvalidOperationException("Controller process changed.");
                    var name=OwnerForPid(pid,key);
                    if(proc.HasExited||helpers!=(name==null))continue;
                    if(name==null){
                        if(!CenterPath(path)||OpenRgbMachine.IsMsiMaintenance(path))
                            throw new InvalidOperationException("MSI Center is busy.");
                        ct.ThrowIfCancellationRequested();
                        proc.Kill(entireProcessTree:false);
                        if(!proc.WaitForExit(3000))throw new InvalidOperationException("MSI Center helper is still active.");
                        continue;
                    }
                    ValidateService(name,path);
                    using var svc=new ServiceController(name);
                    if(proc.HasExited)continue;
                    if(!Same(svc.ServiceName,name)||svc.Status!=ServiceControllerStatus.Running||!svc.CanStop)
                        throw new InvalidOperationException("Lighting service busy.");
                    void Stop(){
                        ct.ThrowIfCancellationRequested();
                        svc.Stop(stopDependentServices:false);
                        svc.WaitForStatus(ServiceControllerStatus.Stopped,TimeSpan.FromSeconds(6));
                    }
                    if(Same(name,FuryService)){
                        Stop();
                        ReleaseMemory(name,path);
                    }else PauseOne(stopped,name,path,()=>Save(stopped),Stop);
                }
            }
        }
        ct.ThrowIfCancellationRequested();
        if(Candidates(memoryOnly).Count!=0)throw new InvalidOperationException("A controller is still active.");
        if(!memoryOnly){
            // Keep a rollback marker even on stations with no registered
            // MSI service, in case startup fails before SDK ownership is known.
            if(stopped.Count==0)Save(stopped);
            File.Delete(BrokerFile);
        }
    }
    internal static async Task<bool> Switch(bool open,CancellationToken ct){
        if(!await Gate.WaitAsync(0,ct))return false;
        try{
            if(open&&!OpenRgbMachine.Installed())return false;
            var paused=File.Exists(StateFile)?JsonSerializer.Deserialize<Dictionary<string,string>>(File.ReadAllText(StateFile))! :new();
            if(!open){
                if(paused.Count>0||File.Exists(BrokerFile)||File.Exists(StateFile))Restore(paused);
                Pause(paused,ct,memoryOnly:true);
                return true;
            }
            try{
                Pause(paused,ct);
                ct.ThrowIfCancellationRequested();
                return true;
            }catch{Restore(paused);throw;}
        }finally{Gate.Release();}
    }

    // Pure fixtures only. Do not enumerate, stop or start installed services.
    internal static void SelfTest(){
        const string pf="programs",x86="programs-x86";
        var central=Path.Combine(x86,"MSI","MSI Center",Central+".exe");
        var fury=Path.Combine(x86,"Kingston Fury","FuryCTRL_SDK",Fury+".exe");
        var mystic=Path.Combine(pf,"MSI","Mystic Light",Mystic+".exe");
        if(!DisableAuto(FuryService,"Auto")||DisableAuto(FuryService,"Manual")||DisableAuto(FuryService,"Disabled")||
           DisableAuto(Mystic,"Auto")||DisableAuto(Central,"Auto")||DisableAuto("Other","Auto"))
            throw new Exception("Invalid FURY startup scope");
        if(!Known(central,Central,pf,x86)||!Known(mystic,Mystic,pf,x86)||!Known(fury,Fury,pf,x86)||
           Known(central.Replace("MSI Center","other"),Central,pf,x86)||Known(fury.Replace("FuryCTRL_SDK","other"),Fury,pf,x86)||
           Known(fury.Replace(x86,pf),Fury,pf,x86)||Known(fury,Mystic,pf,x86)||
           Owner(Central,[])!=null||Owner(Central,[CenterService])!=CenterService||Owner(CenterService,[CenterService])!=CenterService||
           !CenterPath(Path.Combine(pf,"WindowsApps","9426MICRO-STARINTERNATION.MSICenter_1.0_x64__kzh8wxbdkxb8p","DCv2.exe"),pf,x86)||
           CenterPath(Path.Combine(pf,"MSI","MSI Center extra","helper.exe"),pf,x86)||
           Owner(Mystic,[Mystic])!=Mystic||Owner(Fury,[FuryService])!=FuryService||
           !MatchesImage(fury,"\""+fury+"\"")||!MatchesImage(fury,"\""+fury+"\" --service")||
           MatchesImage(fury,"\""+fury+"\"other")||MatchesImage(fury,fury+".old"))
            throw new Exception("RGB service image or broker policy");
        foreach(var (process,owners) in new (string,string[])[]{
            (Mystic,[]),(Fury,[]),(Central,["Other"]),(Fury,["other"]),
            (Mystic,[FuryService]),(Central,[Central,Central]),(Fury,[FuryService,Mystic])}){
            try{Owner(process,owners);}
            catch(InvalidOperationException){continue;}
            throw new Exception("Unexpected lighting service accepted");
        }
        Dictionary<string,string> stopped=[];
        List<string> sequence=[];
        void Persist()=>sequence.Add("save"+stopped.Count);
        PauseOne(stopped,Mystic,mystic,Persist,()=>sequence.Add("pause-msi"));
        try{
            PauseOne(stopped,FuryService,fury,Persist,()=>throw new IOException("synthetic"));
        }catch(IOException){}
        try{
            RestoreEach(stopped,(name,path)=>{
                if(name==FuryService)throw new IOException("synthetic");
                sequence.Add("resume-msi");
            },Persist);
            throw new Exception("Missing service recovery warning");
        }catch(AggregateException){}
        if(stopped.Count!=1||stopped.GetValueOrDefault(FuryService)!=fury||
           !sequence.SequenceEqual(["save1","pause-msi","save2","resume-msi","save1"]))
            throw new Exception("Lighting rollback must preserve only failed entries");
        RestoreEach(stopped,(name,path)=>sequence.Add("resume-"+name),Persist);
        if(stopped.Count!=0||!sequence.TakeLast(2).SequenceEqual(["resume-"+FuryService,"save0"]))
            throw new Exception("Lighting retry failed");
        Console.WriteLine("PASS: MSI broker shutdown scope, exact FURY service and per-service recovery");
    }
}
