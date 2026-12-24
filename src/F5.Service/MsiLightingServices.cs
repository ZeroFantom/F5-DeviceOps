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
    static readonly string[] Names=[Mystic,Central,Fury];
    static string BrokerFile=>Path.Combine(OpenRgbMachine.Root,"msi-center-broker.json");
    static bool Same(string? value,string expected)=>string.Equals(value,expected,StringComparison.OrdinalIgnoreCase);
    static bool Known(string path,string name,string pf,string x86){
        if(!Same(Path.GetFileName(path),name+".exe"))return false;
        if(Same(name,Fury))return x86.Length>0&&Same(path,Path.Combine(x86,"Kingston Fury","FuryCTRL_SDK",Fury+".exe"));
        return new[]{pf,x86}.Any(root=>root.Length>0&&(Same(name,Central)
            ?Same(path,Path.Combine(root,"MSI","MSI Center",Central+".exe"))
            :Same(name,Mystic)&&path.StartsWith(Path.Combine(root,"MSI")+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)));
    }
    static bool Trusted(string? path,string name){
        if(path==null||!Known(path,name,Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)))return false;
        LauncherWorkflow.RequireOrdinaryFile(path);
        return true;
    }
    // Only a previously validated MSI Center binary without an SCM owner can
    // be a broker. A shared PID, an unregistered light service or any other
    // SCM name (in particular MSI_Center_Service) must stop the handoff.
    static string? Owner(string process,string[] owners){
        if(owners.Length==0&&Same(process,Central))return null;
        if(!Names.Contains(process,StringComparer.OrdinalIgnoreCase)||owners.Length!=1||
           !Same(owners[0],Same(process,Fury)?FuryService:process))
            throw new InvalidOperationException("Unexpected lighting service owner.");
        return owners[0];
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
    static void Restore(Dictionary<string,string> stopped){
        RestoreEach(stopped,(name,path)=>{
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
    static void Pause(Dictionary<string,string> stopped,CancellationToken ct){
        using var search=new ManagementObjectSearcher("SELECT Name, ProcessId FROM Win32_Service WHERE ProcessId > 0");
        using var services=search.Get();
        var rows=services.Cast<ManagementObject>().Select(s=>(Name:(string)s["Name"],Pid:Convert.ToInt32(s["ProcessId"]))).ToArray();
        Dictionary<int,long> brokers=[];
        foreach(var key in Names){
            var processes=Process.GetProcessesByName(key);
            try{
                foreach(var proc in processes){
                    ct.ThrowIfCancellationRequested();
                    if(proc.SessionId!=0)continue;
                    var path=proc.MainModule?.FileName;
                    if(!Trusted(path,key))throw new InvalidOperationException("Unexpected lighting process path.");
                    var name=Owner(key,rows.Where(s=>s.Pid==proc.Id).Select(s=>s.Name).ToArray());
                    if(name==null){
                        // A limited desktop token may not see a SYSTEM image.
                        // Bind this observation to the PID and creation time, not PID alone.
                        brokers.Add(proc.Id,proc.StartTime.ToUniversalTime().Ticks/10);
                        continue;
                    }
                    ValidateService(name,path!);
                    using var svc=new ServiceController(name);
                    if(proc.HasExited)continue;
                    if(!Same(svc.ServiceName,name)||svc.Status!=ServiceControllerStatus.Running||!svc.CanStop)
                        throw new InvalidOperationException("Lighting service busy.");
                    PauseOne(stopped,name,path!,()=>Save(stopped),()=>{
                        // Do not stop dependent services or modify start types.
                        ct.ThrowIfCancellationRequested();
                        svc.Stop(stopDependentServices:false);
                        svc.WaitForStatus(ServiceControllerStatus.Stopped,TimeSpan.FromSeconds(6));
                    });
                }
            }finally{foreach(var p in processes)p.Dispose();}
        }
        if(brokers.Count>0){
            if(stopped.Count==0)Save(stopped);
            Write(BrokerFile,brokers);
        }else File.Delete(BrokerFile);
    }
    internal static async Task<bool> Switch(bool open,CancellationToken ct){
        if(!await Gate.WaitAsync(0,ct))return false;
        try{
            if(open&&!OpenRgbMachine.Installed())return false;
            var paused=File.Exists(StateFile)?JsonSerializer.Deserialize<Dictionary<string,string>>(File.ReadAllText(StateFile))! :new();
            if(!open){if(paused.Count>0||File.Exists(BrokerFile)||File.Exists(StateFile))Restore(paused);return true;}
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
        if(!Known(central,Central,pf,x86)||!Known(mystic,Mystic,pf,x86)||!Known(fury,Fury,pf,x86)||
           Known(central.Replace("MSI Center","other"),Central,pf,x86)||Known(fury.Replace("FuryCTRL_SDK","other"),Fury,pf,x86)||
           Known(fury.Replace(x86,pf),Fury,pf,x86)||Known(fury,Mystic,pf,x86)||
           Owner(Central,[])!=null||Owner(Mystic,[Mystic])!=Mystic||Owner(Fury,[FuryService])!=FuryService||
           !MatchesImage(fury,"\""+fury+"\"")||!MatchesImage(fury,"\""+fury+"\" --service")||
           MatchesImage(fury,"\""+fury+"\"other")||MatchesImage(fury,fury+".old"))
            throw new Exception("RGB service image or broker policy");
        foreach(var (process,owners) in new (string,string[])[]{
            (Mystic,[]),(Fury,[]),(Central,["MSI_Center_Service"]),(Fury,["other"]),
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
        Console.WriteLine("PASS: MSI broker exclusion, exact FURY service and per-service recovery");
    }
}
