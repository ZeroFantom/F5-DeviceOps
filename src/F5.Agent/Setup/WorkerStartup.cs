using StationFiles = F5.Shared.DeviceOpsDefaults.Station;
using System.Security.Principal;
using System.Reflection;
using F5.Shared;
namespace F5.AgentInternal.Setup;

sealed partial class SetupForm {
    const string WorkerTask="F5DeviceOpsWorker";
    static void RemoveWorkerStartup(){dynamic folder=TaskFolder();foreach(dynamic task in folder.GetTasks(1))if(string.Equals((string)task.Name,WorkerTask,StringComparison.OrdinalIgnoreCase)){folder.DeleteTask(WorkerTask,0);break;}}
    async Task WorkerStartup(bool enable){RequireAdmin();if(!enable){if(await Confirm("Отключить автоматический запуск Worker? Уже открытое приложение не будет принудительно закрыто.")){RemoveWorkerStartup();Say("Автозапуск Worker отключён.");}return;}
        var exe=Path.Combine(Agent,StationFiles.AgentExecutable);if(!File.Exists(exe)||AssemblyName.GetAssemblyName(Path.Combine(Agent,"F5.Shared.dll")).Version?.ToString(3)!=ReleaseVersion.Current)throw new IOException("Сначала установите компоненты текущей версии");NoLink(Root);CheckTree(Path.GetDirectoryName(exe)!);
        using var identity=WindowsIdentity.GetCurrent();var sid=identity.User??throw new InvalidOperationException("Не определена учётная запись");if(sid.IsWellKnown(WellKnownSidType.LocalSystemSid)||sid.IsWellKnown(WellKnownSidType.LocalServiceSid)||sid.IsWellKnown(WellKnownSidType.NetworkServiceSid)||System.Diagnostics.Process.GetCurrentProcess().SessionId==0)throw new InvalidOperationException("Требуется интерактивный сеанс администратора");
        if(!await Confirm("Включить автоматический запуск Worker только при входе текущего администратора: "+identity.Name+"? Используйте отдельную учётную запись обслуживания, недоступную посетителям. При каждом запуске Worker потребует подтверждение. Заменяется только задача F5 Worker."))return;
        dynamic scheduler=Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service")!)!;scheduler.Connect();dynamic folder=scheduler.GetFolder("\\");dynamic def=scheduler.NewTask(0);
        def.RegistrationInfo.Description="F5 Automation Worker — explicitly approved maintenance administrator; local confirmation at each launch";def.Principal.UserId=sid.Value;def.Principal.LogonType=3;def.Principal.RunLevel=1;
        def.Settings.Enabled=true;def.Settings.ExecutionTimeLimit="PT0S";def.Settings.MultipleInstances=2;def.Settings.DisallowStartIfOnBatteries=false;def.Settings.StopIfGoingOnBatteries=false;
        dynamic trigger=def.Triggers.Create(9);trigger.UserId=sid.Value;trigger.Enabled=true;dynamic action=def.Actions.Create(0);action.Path=exe;action.Arguments="--worker";action.WorkingDirectory=Path.GetDirectoryName(exe)!;
        folder.RegisterTaskDefinition(WorkerTask,def,6,sid.Value,null,3,null);Say("Worker предложит начать обслуживание при следующем входе "+identity.Name+". Другие пользователи не запускают эту задачу.");return;
    }
}
