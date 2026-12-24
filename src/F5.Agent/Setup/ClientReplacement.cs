using StationFiles = F5.Shared.DeviceOpsDefaults.Station;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text.Json;
using F5.Shared;

namespace F5.AgentInternal.Setup;

sealed partial class SetupForm {
    // Called only for a new, validated managed grant. Never remove a folder on the strength of its name alone.
    static async Task<ClientReplacement?> PrepareClientReplacement(){
        RequireAdmin();RequireExternalKit();
        var old=new ClientReplacement();
        try{
            if(await old.Prepare())return old;
            old.Dispose();
            return null;
        }catch{
            old.Dispose();
            throw;
        }
    }

    sealed class ClientReplacement : IDisposable {
        static readonly string ProgramFiles=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        static readonly string[] Paths=[Root,Agent,AgentEnrollmentRoot];
        static readonly string[] Tasks=[AgentTask,WorkerTask,UpdaterTask];
        sealed record TaskCopy(string Name,string Xml,string User,int LogonType);
        sealed record OldEnrollment(string Role,string Machine,string Id);
        readonly string backup=Path.Combine(ProgramFiles,"F5-DeviceOps-Previous-"+Guid.NewGuid().ToString("N"));
        readonly List<string> moved=[];
        readonly List<TaskCopy> removed=[];
        readonly MaintenancePause pause=new();
        FileStream? ownership;
        bool hadService,wasRunning,changedService,ready,committed;
        public string? PreviousId { get; private set; }

        static bool KnownAssembly(string directory,string name){
            var file=Path.Combine(directory,name+".dll");
            if(!File.Exists(file))return false;
            try{return AssemblyName.GetAssemblyName(file).Name==name;}
            catch(BadImageFormatException){return false;}
        }
        static string? CheckEnrollment(string directory){
            var path=Path.Combine(directory,"enrollment.json");
            if(!Directory.EnumerateFileSystemEntries(directory).SequenceEqual([path],StringComparer.OrdinalIgnoreCase))
                throw new InstallationFailure("В каталоге регистрации Agent есть посторонние файлы.");
            OldEnrollment? entry;
            try{entry=JsonSerializer.Deserialize<OldEnrollment>(ReadMigrationText(path,16384),Json);}
            catch(JsonException){entry=null;}
            if(entry==null||entry.Role!="agent"||!string.Equals(entry.Machine,Environment.MachineName,StringComparison.OrdinalIgnoreCase)||
               !Guid.TryParseExact(entry.Id,"N",out _))
                throw new InstallationFailure("Не удалось подтвердить прежнюю регистрацию Agent.");
            return entry.Id;
        }
        void CheckFolders(){
            foreach(var path in Paths){
                if(UpdaterPathAbsent(path))continue;
                CheckTree(path);
                if(!Directory.EnumerateFileSystemEntries(path).Any())continue;
                if(path==Root){
                    if(!RegisteredStationSettingsValid()&&!KnownAssembly(Path.Combine(path,"bin"),"F5.Service")&&
                       !KnownAssembly(Path.Combine(UpdaterRoot,"bin"),"F5.Updater")&&!(hadService&&File.Exists(StationServiceImage)))
                        throw new InstallationFailure("Не удалось подтвердить каталог службы F5. Файлы сохранены.");
                    PreviousId=PriorProfileId(path,ReadServiceId());
                }else if(path==Agent){
                    if(!KnownAssembly(path,"F5.Agent"))
                        throw new InstallationFailure("Не удалось подтвердить каталог Agent. Файлы сохранены.");
                }else{
                    var enrollmentId=CheckEnrollment(path);
                    PreviousId??=enrollmentId;
                }
            }
        }
        static string? ReadServiceId(){
            var file=Path.Combine(Root,AgentDefaults.Files.Settings);
            if(UpdaterPathAbsent(file))return null;
            try{
                var id=JsonSerializer.Deserialize<RegisteredStation>(ReadMigrationText(file,16384),Json)?.Id;
                return Guid.TryParseExact(id,"N",out _)?id:null;
            }catch(Exception e) when(e is JsonException or InvalidDataException){return null;}
        }
        // On a retry Service may already have the new ID while the user's profile still belongs to the old one.
        // Only a pending first installation can refer to this ID. No credential is copied into the marker.
        const string PreviousProfileFile="first-install.previous";
        static string? PriorProfileId(string root,string? serviceId){
            var file=Path.Combine(root,PreviousProfileFile);
            if(serviceId==null||UpdaterPathAbsent(file)||!ManagedInstallChannel.Pending(root,serviceId))return serviceId;
            var previous=ReadMigrationText(file,32);
            if(!Guid.TryParseExact(previous,"N",out _))throw new InstallationFailure("Не удалось проверить прежнюю регистрацию Agent.");
            return previous;
        }

        static bool KnownAction(string name,string? exe,string? args,int logon,int level,string? principal){
            if(name==UpdaterTask){
                var updater=Path.Combine(UpdaterRoot,"bin",StationFiles.UpdaterExecutable);
                return logon==5&&string.IsNullOrWhiteSpace(args)&&
                    (string.Equals(exe,updater,StringComparison.OrdinalIgnoreCase)||string.Equals(exe,"\""+updater+"\"",StringComparison.OrdinalIgnoreCase))&&
                    IsSystemTaskPrincipal(principal);
            }
            return logon==3&&!string.IsNullOrWhiteSpace(principal)&&
                string.Equals(exe,Path.Combine(Agent,StationFiles.AgentExecutable),StringComparison.OrdinalIgnoreCase)&&
                (name==AgentTask&&level==0&&args=="--tray --managed"||name==WorkerTask&&level==1&&args=="--worker");
        }
        static TaskCopy? Snapshot(string name,bool requireIdle){
            dynamic? task=ExistingTask(name);
            if(task==null)return null;
            dynamic def=task.Definition;
            if((int)def.Actions.Count!=1)throw new InstallationFailure("Изменена задача автозапуска F5. Замена остановлена.");
            dynamic action=def.Actions.Item(1);
            var user=(string)def.Principal.UserId;var logon=(int)def.Principal.LogonType;
            if((int)action.Type!=0||!KnownAction(name,(string?)action.Path,(string?)action.Arguments,logon,(int)def.Principal.RunLevel,user))
                throw new InstallationFailure("Не подтверждена команда автозапуска F5. Замена остановлена.");
            if(requireIdle&&(int)task.GetInstances(0).Count!=0)
                throw new InstallationFailure("Выполняется задача F5. Дождитесь её завершения.");
            return new TaskCopy(name,(string)task.Xml,user,logon);
        }
        public static void CheckTasks(){foreach(var name in Tasks)_=Snapshot(name,false);}
        static void Archive(string path,string backup,List<string> moved){
            if(UpdaterPathAbsent(path))return;
            CheckTree(path);
            Directory.Move(path,Path.Combine(backup,Path.GetFileName(path)));
            moved.Add(path);
        }
        static void RestoreFolders(string backup,List<string> moved){
            foreach(var path in moved.AsEnumerable().Reverse()){
                var old=Path.Combine(backup,Path.GetFileName(path));
                CheckTree(old);
                Directory.Move(old,path);
            }
        }
        static void CheckMaintenance(){
            CheckUpdaterIdle(allowBootstrap:true);
            if(File.Exists(MigrationMarker)||File.Exists(UpdaterRepairMarker)||ExistingTask("F5DeviceOpsUpdaterHandoff")!=null)
                throw new InstallationFailure("Сначала завершите начатое обслуживание F5.");
        }
        public async Task<bool> Prepare(){
            var lockPath=Path.Combine(ProgramFiles,"F5-DeviceOps-ClientReplacement.lock");
            if(!UpdaterPathAbsent(lockPath))NoLink(lockPath);
            ownership=new FileStream(lockPath,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None,4096,FileOptions.DeleteOnClose);
            hadService=StationServiceExists();
            CheckFolders();
            var tasks=Tasks.Select(name=>Snapshot(name,false)).OfType<TaskCopy>().ToArray();
            if(!hadService&&tasks.Length==0&&Paths.All(UpdaterPathAbsent))return false;
            CheckMaintenance();
            InstallationLog.Write("Проверка прежней установки F5 и ожидание завершения активных задач.");
            using(var migration=Directory.Exists(Root)?OpenMaintenanceLock(Path.Combine(Root,"migration.lock")):null)
            using(var updater=Directory.Exists(UpdaterRoot)?OpenMaintenanceLock(Path.Combine(UpdaterRoot,"run.lock")):null){
                CheckMaintenance();
                using var operation=Directory.Exists(Root)?await WaitForOperationLock():null;
                await pause.Wait(InstallationLog.Write);
                CheckMaintenance();
                if(!Idle()||StationServiceExists()!=hadService||
                   !Tasks.Select(name=>Snapshot(name,true)).OfType<TaskCopy>().SequenceEqual(tasks))
                    throw new InstallationFailure("Во время подготовки состояние F5 изменилось. Повторите установку после завершения заданий.");
                Directory.CreateDirectory(backup);Protect(backup);
                WriteMigration(Path.Combine(backup,"tasks.json"),tasks);
                if(hadService){
                    using(var service=new ServiceController{ServiceName=ServiceName})
                        wasRunning=service.Status==ServiceControllerStatus.Running;
                    changedService=true;
                    await DeleteStationService();
                }else await StopStationService();
                await WaitForClientFiles();
                dynamic folder=TaskFolder();
                foreach(var task in tasks){
                    if(Snapshot(task.Name,true)!=task)throw new InstallationFailure("Изменилась задача автозапуска F5.");
                    folder.DeleteTask(task.Name,0);
                    removed.Add(task);
                }
            }
            // Windows must release the locks inside the old tree before it can rename the directory.
            CheckMaintenance();
            if(!Idle())throw new InstallationFailure("Компонент F5 снова запущен. Замена остановлена.");
            InstallationLog.Write("Сохранение прежней установки в защищённом архиве на ПК.");
            foreach(var path in Paths)Archive(path,backup,moved);
            ready=true;
            return true;
        }
        // Carry forward only the current installation's protected ownership record.
        // ManagedSsh.CanResume still verifies the profile, binary, host key, config and service.
        public void RestoreManagedSsh(){
            if(!moved.Contains(Root))return;
            RestoreMarker(Path.Combine(backup,Path.GetFileName(Root)),Root);
        }
        static void RestoreMarker(string oldRoot,string destination){
            const string name="managed-ssh.json";
            var source=Path.Combine(oldRoot,name);
            if(UpdaterPathAbsent(source))return;
            foreach(FileSystemInfo item in new FileSystemInfo[]{new DirectoryInfo(oldRoot),new FileInfo(source)}){
                NoLink(item.FullName);
                FileSystemSecurity acl=item is DirectoryInfo dir?dir.GetAccessControl():((FileInfo)item).GetAccessControl();
                static bool Trusted(IdentityReference? sid)=>sid?.Value is "S-1-5-18" or "S-1-5-32-544";
                if(!Trusted(acl.GetOwner(typeof(SecurityIdentifier)))||
                   acl.GetAccessRules(true,true,typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>()
                      .Any(rule=>rule.AccessControlType==AccessControlType.Allow&&!Trusted(rule.IdentityReference)))
                    throw new InstallationFailure("Не подтверждены права прежней настройки OpenSSH.");
            }
            var contents=ReadMigrationText(source,4096);
            using var doc=JsonDocument.Parse(contents);
            var m=doc.RootElement;
            if(m.GetProperty("schema").GetInt32()!=1||
               !string.Equals(m.GetProperty("machine").GetString(),Environment.MachineName,StringComparison.OrdinalIgnoreCase))
                throw new InstallationFailure("Настройка OpenSSH относится к другой станции.");
            var target=Path.Combine(destination,name);
            using var output=new FileStream(target,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            output.Write(System.Text.Encoding.UTF8.GetBytes(contents));
            output.Flush(true);
        }
        public void Commit(){
            if(PreviousId is {} id&&File.Exists(Path.Combine(Root,ManagedInstallChannel.PendingFile)))
                WriteMigrationFile(Path.Combine(Root,PreviousProfileFile),file=>file.Write(System.Text.Encoding.ASCII.GetBytes(id)));
            committed=true;
        }
        async Task Rollback(){
            if(ready){
                // Only the two fresh directories can exist before Commit. Preserve incomplete files for review.
                await DeleteStationService();
                foreach(var path in new[]{Root,Agent})if(!UpdaterPathAbsent(path)){
                    CheckTree(path);
                    Directory.Move(path,Path.Combine(backup,"failed-"+Path.GetFileName(path)));
                }
            }
            RestoreFolders(backup,moved);
            if(changedService&&hadService){
                if(!StationServiceExists())await CreateStationService();
                if(wasRunning)await StartService();
            }
            if(removed.Count>0){
                dynamic folder=TaskFolder();
                foreach(var task in removed)
                    folder.RegisterTask(task.Name,task.Xml,2,task.User,null,task.LogonType,null);
            }
            pause.Dispose();
        }
        public void Dispose(){
            if(ownership==null)return;
            try{if(!committed)Task.Run(Rollback).GetAwaiter().GetResult();}
            catch(Exception){throw new InstallationFailure("Не удалось завершить восстановление прежнего клиента. Проверьте архив F5-DeviceOps-Previous в Program Files.");}
            finally{ownership.Dispose();ownership=null;}
        }

        internal static void SelfTest(string fixture){
            if(OperatingSystem.IsWindows()&&new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator)){
                var old=Directory.CreateDirectory(Path.Combine(fixture,"old-service")).FullName;
                var fresh=Directory.CreateDirectory(Path.Combine(fixture,"new-service")).FullName;
                Protect(old);Protect(fresh);
                var source=Path.Combine(old,"managed-ssh.json");
                var target=Path.Combine(fresh,"managed-ssh.json");
                RestoreMarker(old,fresh);
                if(File.Exists(target))throw new Exception("Unmanaged SSH adopted");
                File.WriteAllText(source,JsonSerializer.Serialize(new{schema=1,machine=Environment.MachineName}));
                RestoreMarker(old,fresh);
                if(File.ReadAllText(source)!=File.ReadAllText(target))throw new Exception("SSH ownership lost on replacement");
                File.Delete(target);
                File.WriteAllText(source,JsonSerializer.Serialize(new{schema=1,machine="foreign-"+Environment.MachineName}));
                try{RestoreMarker(old,fresh);throw new Exception("Foreign SSH ownership accepted");}
                catch(InstallationFailure){}
            }
            var agent=Path.Combine(Agent,StationFiles.AgentExecutable);
            var updater=Path.Combine(UpdaterRoot,"bin",StationFiles.UpdaterExecutable);
            if(!KnownAction(AgentTask,agent,"--tray --managed",3,0,"guest")||!KnownAction(WorkerTask,agent,"--worker",3,1,"admin")||
               !KnownAction(UpdaterTask,updater,"",5,1,"S-1-5-18")||KnownAction(AgentTask,agent,"--tray --managed",3,1,"guest")||
               KnownAction(WorkerTask,agent,"--setup",3,1,"admin")||KnownAction(AgentTask,updater,"--tray --managed",3,0,"guest")||
               KnownAction(UpdaterTask,updater,"--other",5,1,"SYSTEM")||KnownAction(UpdaterTask,updater,"",5,1,"guest"))
                throw new Exception("Client replacement task identity");
            if(OperatingSystem.IsWindows()){
                var systemSid=new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.LocalSystemSid,null);
                var localizedSystem=systemSid.Translate(typeof(System.Security.Principal.NTAccount)).Value;
                if(!KnownAction(UpdaterTask,updater,"",5,1,systemSid.Value)||
                   !KnownAction(UpdaterTask,updater,"",5,1,localizedSystem)||
                   !KnownAction(UpdaterTask,"\""+updater+"\"","",5,1,localizedSystem)||
                   KnownAction(UpdaterTask,updater,"",5,1,"S-1-5-19")||
                   KnownAction(UpdaterTask,updater,"",3,1,localizedSystem)||
                   KnownAction(UpdaterTask,updater,"--other",5,1,localizedSystem))
                    throw new Exception("Localized SYSTEM task identity");
            }
            var dir=Path.Combine(fixture,"enrollment");Directory.CreateDirectory(dir);
            var id=Guid.NewGuid().ToString("N");
            WriteMigration(Path.Combine(dir,"enrollment.json"),new OldEnrollment("agent",Environment.MachineName,id));
            if(CheckEnrollment(dir)!=id)throw new Exception("Agent enrollment identity");
            File.WriteAllText(Path.Combine(dir,"unrelated.txt"),"keep");
            try{CheckEnrollment(dir);throw new Exception("Unrelated enrollment file accepted");}
            catch(InstallationFailure){}
            var backup=Path.Combine(fixture,"archive");Directory.CreateDirectory(backup);
            var moved=new List<string>();
            Archive(dir,backup,moved);Archive(Path.Combine(fixture,"missing-agent"),backup,moved);
            if(Directory.Exists(dir)||moved.Count!=1)throw new Exception("Unexpected archive state");
            RestoreFolders(backup,moved);
            if(File.ReadAllText(Path.Combine(dir,"unrelated.txt"))!="keep")throw new Exception("Client rollback lost original file");
            var newer=Guid.NewGuid().ToString("N");
            File.WriteAllText(Path.Combine(dir,PreviousProfileFile),id);
            if(PriorProfileId(dir,newer)!=newer)throw new Exception("Stale profile marker accepted");
            File.WriteAllText(Path.Combine(dir,ManagedInstallChannel.PendingFile),newer);
            if(PriorProfileId(dir,newer)!=id)throw new Exception("Original profile ID lost on setup retry");
        }
    }
}
