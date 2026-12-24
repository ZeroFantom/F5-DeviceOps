using StationFiles = F5.Shared.DeviceOpsDefaults.Station;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using F5.Shared;

namespace F5.AgentInternal.Setup;

// A named, existing local Windows user only. Never create an account or store its password.
sealed partial class SetupForm {
    static readonly string AgentEnrollmentRoot=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"F5-DeviceOps-AgentEnrollment");
    const string AgentTask="F5DeviceOpsAgent";
    [DllImport("Netapi32.dll",CharSet=CharSet.Unicode)] static extern int NetUserGetInfo(string? server,string username,int level,out IntPtr buffer);
    [DllImport("Netapi32.dll")] static extern int NetApiBufferFree(IntPtr buffer);
    static SecurityIdentifier ResolveAgentUser(string user){
        if(!ManagedInstallChannel.LocalAccountName(user))throw new InvalidDataException("Укажите существующего локального пользователя Windows (без домена).");
        var rc=NetUserGetInfo(null,user,0,out var ptr);try{if(rc!=0)throw new InstallationFailure("Локальная учётная запись не найдена.");}finally{if(ptr!=IntPtr.Zero)NetApiBufferFree(ptr);}
        var sid=(SecurityIdentifier)new NTAccount(Environment.MachineName,user).Translate(typeof(SecurityIdentifier));
        if(sid.AccountDomainSid==null)throw new InvalidDataException("Требуется обычная локальная учётная запись.");return sid;
    }
    static dynamic TaskFolder(){var type=Type.GetTypeFromProgID("Schedule.Service")??throw new InvalidOperationException("Планировщик недоступен");dynamic svc=Activator.CreateInstance(type)!;svc.Connect();return svc.GetFolder("\\");}
    static void ProvisionAgent(Enrollment c,SecurityIdentifier sid,string? previousId=null,bool replaceManaged=false){
        if(Directory.Exists(AgentEnrollmentRoot))throw new IOException("Существует незавершённая регистрация агента.");
        dynamic folder=TaskFolder();
        foreach(dynamic task in folder.GetTasks(1))if(string.Equals((string)task.Name,AgentTask,StringComparison.OrdinalIgnoreCase))throw new IOException("Задача автозапуска уже существует.");
        Directory.CreateDirectory(AgentEnrollmentRoot);Protect(AgentEnrollmentRoot);
        var dir=new DirectoryInfo(AgentEnrollmentRoot);var acl=dir.GetAccessControl();acl.AddAccessRule(new FileSystemAccessRule(sid,FileSystemRights.ReadAndExecute,AccessControlType.Allow));dir.SetAccessControl(acl);
        var path=Path.Combine(AgentEnrollmentRoot,"enrollment.json");
        try{
            File.WriteAllText(path,JsonSerializer.Serialize(new{schema=1,role="agent",previousId,replaceManaged,machine=c.Machine,server=c.Server,id=c.Id,token=c.AgentToken,tlsPin=c.TlsPin,userSid=sid.Value,expiresUtc=DateTimeOffset.UtcNow.AddDays(7)}));
            var file=new FileInfo(path);var fa=file.GetAccessControl();fa.AddAccessRule(new FileSystemAccessRule(sid,FileSystemRights.Read|FileSystemRights.Delete,AccessControlType.Allow));file.SetAccessControl(fa);
            dynamic scheduler=Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service")!)!;scheduler.Connect();dynamic def=scheduler.NewTask(0);
            def.RegistrationInfo.Description="F5 DeviceOps Agent — approved local user, no elevation";
            def.Principal.UserId=sid.Value;def.Principal.LogonType=3;def.Principal.RunLevel=0;
            def.Settings.Enabled=true;def.Settings.ExecutionTimeLimit="PT0S";def.Settings.RestartInterval="PT1M";def.Settings.RestartCount=3;def.Settings.MultipleInstances=2;def.Settings.DisallowStartIfOnBatteries=false;def.Settings.StopIfGoingOnBatteries=false;
            dynamic trigger=def.Triggers.Create(9);trigger.UserId=sid.Value;trigger.Enabled=true;
            dynamic action=def.Actions.Create(0);action.Path=Path.Combine(Agent,StationFiles.AgentExecutable);action.Arguments="--tray --managed";action.WorkingDirectory=Agent;
            folder.RegisterTaskDefinition(AgentTask,def,2,sid.Value,null,3,null);
        }catch{try{File.Delete(path);Directory.Delete(AgentEnrollmentRoot);}catch{}throw;}
    }
    static void TryStartManagedAgent(){try{dynamic task=TaskFolder().GetTask(AgentTask);task.Run(null);}catch{/* Interactive account may not be logged on. Logon trigger remains active. */}}
    static void RemoveManagedAgent(){dynamic folder=TaskFolder();foreach(dynamic task in folder.GetTasks(1))if(string.Equals((string)task.Name,AgentTask,StringComparison.OrdinalIgnoreCase)){folder.DeleteTask(AgentTask,0);break;}if(Directory.Exists(AgentEnrollmentRoot)){CheckTree(AgentEnrollmentRoot);Directory.Delete(AgentEnrollmentRoot,true);}}
}
