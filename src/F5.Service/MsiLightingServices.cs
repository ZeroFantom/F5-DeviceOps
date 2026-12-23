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
    static readonly string[] Names=["Mystic_Light_Service","MSI.CentralServer"];
    static bool Trusted(string? path,string name){
        if(path==null||!Names.Contains(name,StringComparer.OrdinalIgnoreCase)||
           !string.Equals(Path.GetFileNameWithoutExtension(path),name,StringComparison.OrdinalIgnoreCase))return false;
        LauncherWorkflow.RequireOrdinaryFile(path);
        return new[]{Environment.SpecialFolder.ProgramFiles,Environment.SpecialFolder.ProgramFilesX86}.Any(root=>
            path.StartsWith(Path.Combine(Environment.GetFolderPath(root),"MSI")+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase));
    }
    static void Save(Dictionary<string,string> stopped){
        var tmp=StateFile+".tmp";
        File.WriteAllText(tmp,JsonSerializer.Serialize(stopped));File.Move(tmp,StateFile,true);
    }
    static void Restore(Dictionary<string,string> stopped){
        foreach(var (name,path) in stopped.Reverse().ToArray()){
            // A reinstalled or replaced service requires a fresh discovery.
            using var svc=new ServiceController(name);
            if(svc.Status!=ServiceControllerStatus.Running){
                using var key=Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\"+name);
                var command=(key?.GetValue("ImagePath") as string)?.Trim();
                if(command==null||!Trusted(path,Path.GetFileNameWithoutExtension(path))||
                   !(command.Equals(path,StringComparison.OrdinalIgnoreCase)||command.StartsWith("\""+path+"\"",StringComparison.OrdinalIgnoreCase)||
                    command.StartsWith(path+" ",StringComparison.OrdinalIgnoreCase)))throw new InvalidOperationException("MSI service changed.");
                if(svc.Status==ServiceControllerStatus.StopPending)svc.WaitForStatus(ServiceControllerStatus.Stopped,TimeSpan.FromSeconds(4));
                if(svc.Status==ServiceControllerStatus.Stopped)svc.Start();
                svc.WaitForStatus(ServiceControllerStatus.Running,TimeSpan.FromSeconds(6));
            }
            stopped.Remove(name);Save(stopped);
        }
        File.Delete(StateFile);
    }
    static void Pause(Dictionary<string,string> stopped,CancellationToken ct){
        using var search=new ManagementObjectSearcher("SELECT Name, ProcessId FROM Win32_Service WHERE State='Running'");
        using var services=search.Get();
        var rows=services.Cast<ManagementObject>().Select(s=>(Name:(string)s["Name"],Pid:Convert.ToInt32(s["ProcessId"]))).ToArray();
        foreach(var key in Names){
            var processes=Process.GetProcessesByName(key);
            try{
                foreach(var proc in processes){
                    ct.ThrowIfCancellationRequested();
                    if(proc.SessionId!=0)continue;
                    var path=proc.MainModule?.FileName;
                    if(!Trusted(path,key))throw new InvalidOperationException("Unexpected MSI path.");
                    var service=rows.Single(s=>s.Pid==proc.Id);
                    using var svc=new ServiceController(service.Name);
                    if(proc.HasExited)continue;
                    if(!svc.CanStop)throw new InvalidOperationException("MSI service busy.");
                    stopped[service.Name]=path!;
                    Save(stopped);
                    // Do not stop dependent services or modify start types.
                    svc.Stop(stopDependentServices:false);
                    svc.WaitForStatus(ServiceControllerStatus.Stopped,TimeSpan.FromSeconds(6));
                }
            }finally{foreach(var p in processes)p.Dispose();}
        }
    }
    internal static async Task<bool> Switch(bool open,CancellationToken ct){
        if(!await Gate.WaitAsync(0,ct))return false;
        try{
            if(open&&!OpenRgbMachine.Installed())return false;
            var paused=File.Exists(StateFile)?JsonSerializer.Deserialize<Dictionary<string,string>>(File.ReadAllText(StateFile))! :new();
            if(!open){if(paused.Count>0)Restore(paused);return true;}
            try{
                Pause(paused,ct);
                ct.ThrowIfCancellationRequested();
                return true;
            }catch{Restore(paused);throw;}
        }finally{Gate.Release();}
    }
}
