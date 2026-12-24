using StationFiles = F5.Shared.DeviceOpsDefaults.Station;
using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text.Json;
using System.Text.RegularExpressions;
using F5.Shared;

// Взаимодействие с SCM, Task Scheduler, Agent и ACL; проверка heartbeat.
sealed partial class Updater {
    static bool Running(string name){var processes=Process.GetProcessesByName(name);try{return processes.Length>0;}finally{foreach(var p in processes)p.Dispose();}}
    static bool AutomationBusy()=>AutomationWait()!=null;
    static bool Busy()=>InteractiveWait()!=null;
    static string PausePath=>Path.Combine(Agent,UpdatePause.FileName);
    static dynamic? AgentTask(){try{var cls=Type.GetTypeFromProgID("Schedule.Service");if(cls==null)return null;dynamic svc=Activator.CreateInstance(cls)!;svc.Connect();dynamic task=svc.GetFolder("\\").GetTask("F5DeviceOpsAgent");dynamic def=task.Definition;if((int)def.Actions.Count!=1||(int)def.Principal.LogonType!=3||(int)def.Principal.RunLevel!=0)return null;dynamic action=def.Actions.Item(1);return ((string)action.Path).Equals(Path.Combine(Agent,StationFiles.AgentExecutable),StringComparison.OrdinalIgnoreCase)&&(string)action.Arguments=="--tray --managed"?task:null;}catch{return null;}}
    // A null result is the only signal to proceed. No timeout permits a forced stop.
    static async Task<string?> PauseAgent(Action? requested=null){
        var now=DateTimeOffset.UtcNow;
        if(File.Exists(PausePath)&&Package.Read<UpdatePause>(PausePath) is {Installer:true} setup&&setup.ExpiresAt>now)
            return "Пауза запрошена установщиком. Дождитесь окончания обслуживания.";
        if(!Busy())return null;
        if(AutomationWait() is {} blocked)return blocked;
        var user=ResumeUser((object?)AgentTask());
        if(user==null)return UnverifiedAgentTask;
        var id=Guid.NewGuid().ToString("N");
        // Recovery may pause the replacement before restoring a backup containing the original marker.
        if(File.Exists(Tx)&&File.Exists(ResumePath)){
            var original=Package.Read<AgentResume>(ResumePath);
            if(!Guid.TryParseExact(original.Id,"N",out _)||!string.Equals(user,original.User,StringComparison.OrdinalIgnoreCase))return UnverifiedAgentTask;
            id=original.Id;
        }
        var marker=new UpdatePause(id,now.AddMinutes(2));
        Atomic(PausePath,JsonSerializer.Serialize(marker));
        requested?.Invoke();
        // The live Agent directory, including its pause marker, may move to backup.
        Save(ResumePath,new AgentResume(marker.Id,user,now,2));
        for(int i=0;i<30;i++){
            await Task.Delay(2000);
            if(!Busy())return null;
            if(AutomationWait() is {} reason)return reason;
        }
        return AgentTimeoutDetail();
    }
    // Never recreate or rewrite SCM registration from a repair package.
    static void RequireServiceIdentity(){
        using var key=Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\F5DeviceOpsService",false)
            ??throw new IOException("Registered F5 service required");
        var expected=Path.Combine(Root,"bin",StationFiles.ServiceExecutable);
        var image=key.GetValue("ImagePath",null,Microsoft.Win32.RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
        if(!string.Equals(image,expected,StringComparison.OrdinalIgnoreCase)&&!string.Equals(image,"\""+expected+"\"",StringComparison.OrdinalIgnoreCase)||
           !string.Equals(key.GetValue("ObjectName") as string,"LocalSystem",StringComparison.OrdinalIgnoreCase)||
           key.GetValue("Type") is not int type||type!=16||key.GetValue("Start") is not int start||start is not (2 or 3))
            throw new IOException("Unexpected F5 service registration; manual review required");
    }
    static bool RepairServiceRunning(){
        RequireServiceIdentity();
        using var sc=new ServiceController(StationFiles.ServiceName);sc.Refresh();
        return sc.Status switch{ServiceControllerStatus.Running=>true,ServiceControllerStatus.Stopped=>false,_=>throw new IOException("F5 service transition in progress")};
    }
    static void Service(bool start){
        RequireServiceIdentity();
        using var sc=new ServiceController(StationFiles.ServiceName);sc.Refresh();var desired=start?ServiceControllerStatus.Running:ServiceControllerStatus.Stopped;
        if(sc.Status==desired)return;
        if(start){
            if(sc.Status==ServiceControllerStatus.StartPending){sc.WaitForStatus(desired,TimeSpan.FromSeconds(30));return;}
            if(sc.Status!=ServiceControllerStatus.Stopped)sc.WaitForStatus(ServiceControllerStatus.Stopped,TimeSpan.FromSeconds(30));
            sc.Start();
        }else{
            if(sc.Status==ServiceControllerStatus.StartPending)sc.WaitForStatus(ServiceControllerStatus.Running,TimeSpan.FromSeconds(30));
            sc.Refresh();if(sc.Status==ServiceControllerStatus.Stopped)return;if(sc.Status!=ServiceControllerStatus.StopPending)sc.Stop(stopDependentServices:false);
        }
        sc.WaitForStatus(desired,TimeSpan.FromSeconds(30));
    }
    // Signed background releases continue to require a cooperative Agent pause and idle session.
    static Task WaitForStationFiles()=>StationFileRelease.WaitAsync(Path.Combine(Root,"bin"),Agent,null,
        ()=>!Busy()&&!RepairServiceRunning());
    static void AgentAcl(){var acl=new DirectorySecurity();acl.SetAccessRuleProtection(true,false);foreach(var (sid,rights) in new[]{("S-1-5-18",FileSystemRights.FullControl),("S-1-5-32-544",FileSystemRights.FullControl),("S-1-5-32-545",FileSystemRights.ReadAndExecute)})acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid),rights,InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow));new DirectoryInfo(Agent).SetAccessControl(acl);}
    static bool HealthMarker(string version,DateTimeOffset now,string path,DateTimeOffset? notBefore=null){
        try{using var doc=JsonDocument.Parse(Package.ReadText(path,8192));var h=doc.RootElement;return h.GetProperty("version").GetString()==version&&h.GetProperty("utc").GetDateTimeOffset() is var utc&&utc<=now.AddSeconds(5)&&utc>=now.AddSeconds(-45)&&(notBefore==null||utc>=notBefore.Value);}
        catch(Exception e) when(e is IOException or InvalidDataException or JsonException or InvalidOperationException or KeyNotFoundException or FormatException or UnauthorizedAccessException){return false;}
    }
    static async Task<bool> Health(string version,DateTimeOffset? notBefore=null){for(int i=0;i<30;i++){await Task.Delay(2000);using var sc=new ServiceController(StationFiles.ServiceName);try{if(sc.Status==ServiceControllerStatus.Running&&HealthMarker(version,DateTimeOffset.UtcNow,Path.Combine(Root,StationFiles.ServiceHealth),notBefore))return true;}catch(InvalidOperationException){}}return false;}
}
