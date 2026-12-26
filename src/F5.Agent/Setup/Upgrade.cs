using StationFiles = F5.Shared.DeviceOpsDefaults.Station;
using System.Reflection;
using System.Diagnostics;
using System.Text.Json;
using F5.Shared;

namespace F5.AgentInternal.Setup;

sealed partial class SetupForm {
    static string MigrationMarker=>Path.Combine(Root,"migration.json");
    static string UpdaterRoot=>Path.Combine(Root,"updater");
    static string UpdaterVersion=>Path.Combine(UpdaterRoot,"version.txt");
    const string UpdaterTask="F5DeviceOpsUpdater";
    sealed record UpgradePlan(string Id,string Previous,string Target,bool HasUpdater,bool? UpdaterEnabled,bool? WorkerEnabled,bool LegacyAutomation,bool AgentAbsent=false,bool? AgentEnabled=null);
    static string VersionAt(string path)=>AssemblyName.GetAssemblyName(Path.Combine(path,"F5.Shared.dll")).Version?.ToString(3)??throw new InvalidDataException("Версия не определена");
    static string BackupOf(UpgradePlan p)=>Path.Combine(Root,"migration-"+p.Id);
    static (string Name,string Live)[] UpgradeParts(UpgradePlan p)=>p.HasUpdater?[("service",Path.Combine(Root,"bin")),("agent",Agent),("updater",Path.Combine(UpdaterRoot,"bin"))]:[("service",Path.Combine(Root,"bin")),("agent",Agent)];
    static bool SupportedPrevious(string v)=>v is "0.9.4" or "0.9.5" or "0.9.6" or "0.9.7" or "0.9.8" or "0.9.9" || ReleaseVersion.StableV1(v);
    static void CheckNoMigration(){if(File.Exists(MigrationMarker))throw new InstallationFailure("Есть незавершённый переход F5. Откройте восстановление прерванной миграции из установочного комплекта.");}
    static dynamic? ExistingTask(string name){dynamic folder=TaskFolder();foreach(dynamic t in folder.GetTasks(1))if(string.Equals((string)t.Name,name,StringComparison.OrdinalIgnoreCase))return t;return null;}
    static bool? TaskEnabled(string name){dynamic? t=ExistingTask(name);return t==null?null:(bool)t.Enabled;}
    static void SetTask(string name,bool? enabled){if(enabled==null)return;dynamic? t=ExistingTask(name);if(t==null)throw new IOException("Отсутствует задача F5: "+name);t.Enabled=enabled.Value;}
    static void CheckUpdaterIdle(bool allowBootstrap=false){
        var processes=Process.GetProcessesByName("F5.Updater");
        try{
            var bootstrap=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"F5 DeviceOps Bootstrap","Current","updater",StationFiles.UpdaterExecutable);
            if(processes.Length!=0&&(!allowBootstrap||processes.Length!=1||
                !string.Equals(processes[0].MainModule?.FileName,bootstrap,StringComparison.OrdinalIgnoreCase)))
                throw new InstallationFailure("Дождитесь завершения Updater.");
        }finally{foreach(var process in processes)process.Dispose();}
        if(File.Exists(Path.Combine(UpdaterRoot,"transaction.json")))throw new InstallationFailure("Сначала восстановите незавершённую транзакцию прежней версией Updater.");
    }
    /// <summary>Читает ограниченный служебный файл миграции без перехода по ссылке.</summary>
    static string ReadMigrationText(string file,int limit=65536){
        NoLink(file);
        using var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(stream.Length<1||stream.Length>limit)throw new InvalidDataException("Недопустимый размер служебного файла");
        using var reader=new StreamReader(stream);return reader.ReadToEnd();
    }
    static T ReadMigration<T>(string file)=>JsonSerializer.Deserialize<T>(ReadMigrationText(file))??throw new InvalidDataException("Некорректный журнал миграции");
    /// <summary>Записывает журнал или версию через новый временный файл с подтверждением записи.</summary>
    static void WriteMigrationFile(string file,Action<FileStream> write){
        if(File.Exists(file))NoLink(file);
        var tmp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            using(var stream=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){write(stream);stream.Flush(true);}
            File.Move(tmp,file,true);
        }finally{try{File.Delete(tmp);}catch{/* Не скрывать исходный отказ. */}}
    }
    static void WriteMigration<T>(string file,T value)=>WriteMigrationFile(file,stream=>JsonSerializer.Serialize(stream,value));
    /// <summary>До первой замены проверяет все источники восстановления и конфликты карантина.</summary>
    static void CheckRestoreSources((string Name,string Live)[] parts,string backup,Action<string,string> verify){
        foreach(var part in parts){
            var old=Path.Combine(backup,part.Name);
            var quarantine=Path.Combine(backup,"failed-"+part.Name);
            if(Directory.Exists(old)&&Directory.Exists(part.Live)&&Directory.Exists(quarantine))
                throw new IOException("Конфликт карантина: "+part.Name);
            var source=Directory.Exists(old)?old:part.Live;
            if(!Directory.Exists(source))throw new IOException("Нет исходного компонента: "+part.Name);
            CheckTree(source);verify(source,part.Name);
        }
    }
    static void CheckMigrationRestore(UpgradePlan p){
        var backup=BackupOf(p);
        var originals=UpgradeParts(p);
        if(p.AgentAbsent){
            // The original station had no Agent directory. A newly installed Agent can only be quarantined.
            if(!UpdaterPathAbsent(Path.Combine(backup,"agent"))||
               !UpdaterPathAbsent(Agent)&&(!UpdaterPathAbsent(Path.Combine(backup,"stage","agent"))||
                 !UpdaterPathAbsent(Path.Combine(backup,"failed-agent"))||VersionAt(Agent)!=p.Target))
                throw new InstallationFailure("Конфликт восстановления отсутствовавшего Agent.");
            originals=originals.Where(part=>part.Name!="agent").ToArray();
        }
        CheckRestoreSources(originals,backup,(source,name)=>{
            var version=VersionAt(source);
            if(name=="updater"){
                if(!SupportedPrevious(version)||UpdaterBuild(source)!=version)throw new InstallationFailure("Неполная резервная копия Updater");
            }else if(version!=p.Previous||!File.Exists(Path.Combine(source,"F5."+name+".exe"))||
                AssemblyName.GetAssemblyName(Path.Combine(source,"F5."+name+".dll")).Version?.ToString(3)!=version)
                throw new IOException("Не подтверждён исходный компонент: "+name);
        });
        if(p.HasUpdater&&ReadMigrationText(Path.Combine(backup,"version.old"),256).Trim()!=p.Previous)
            throw new InstallationFailure("Резервный маркер версии не соответствует исходной версии");
        if(p.LegacyAutomation&&Directory.Exists(Path.Combine(backup,"automation-bin"))&&Directory.Exists(Path.Combine(Root,"automation-bin")))
            throw new InstallationFailure("Конфликт старой автоматизации");
    }
    /// <summary>Проверяет метку heartbeat по версии и допустимому времени.</summary>
    static bool MigrationHealthMarker(string path,string version,DateTimeOffset now){
        try{using var d=JsonDocument.Parse(ReadMigrationText(path,8192));var utc=d.RootElement.GetProperty("utc").GetDateTimeOffset();
            return d.RootElement.GetProperty("version").GetString()==version&&utc>=now.AddSeconds(-45)&&utc<=now.AddSeconds(5);
        }catch{return false;}
    }
    static void CheckMigrationPaths(UpgradePlan p){if(!Guid.TryParseExact(p.Id,"N",out _)||!SupportedPrevious(p.Previous)||p.Target!=ReleaseVersion.Current)throw new InvalidDataException("Неподдерживаемый журнал миграции");CheckTree(Root);if(Directory.Exists(Agent))CheckTree(Agent);if(!Directory.Exists(BackupOf(p)))throw new InstallationFailure("Резервная копия отсутствует");}
    static bool VersionHealthy(string version){try{using var service=new System.ServiceProcess.ServiceController(ServiceName);return service.Status==System.ServiceProcess.ServiceControllerStatus.Running&&MigrationHealthMarker(Path.Combine(Root,StationFiles.ServiceHealth),version,DateTimeOffset.UtcNow);}catch{return false;}}
    static async Task WaitVersion(string version){for(int i=0;i<30;i++){await Task.Delay(2000);if(VersionHealthy(version))return;}throw new IOException("Heartbeat версии "+version+" не подтверждён.");}
    static FileStream OpenMaintenanceLock(string path)=>new(path,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
    static async Task<FileStream> WaitForOperationLock(){
        // A service heartbeat briefly takes this same lock. An active job retains it throughout execution.
        for(int i=0;i<60;i++){
            try{return OpenMaintenanceLock(Path.Combine(Root,StationFiles.OperationLock));}
            catch(IOException ex) when((ex.HResult&0xffff)==32){await Task.Delay(250);}
        }
        throw new InstallationFailure("Служба занята. Дождитесь окончания задания и повторите установку.");
    }
    static async Task StartService(){
        if(!StationServiceExists())throw new InstallationFailure("Служба станции не зарегистрирована.");
        using var sc=new System.ServiceProcess.ServiceController{ServiceName=ServiceName};
        if(sc.Status==System.ServiceProcess.ServiceControllerStatus.Running)return;
        if(sc.Status==System.ServiceProcess.ServiceControllerStatus.Stopped)sc.Start();
        await Task.Run(()=>sc.WaitForStatus(System.ServiceProcess.ServiceControllerStatus.Running,TimeSpan.FromSeconds(30)));
    }
    void Stage(int completed,string label){progress.IsIndeterminate=false;progress.Maximum=6;progress.Value=completed;Say(label);}
    sealed record RegisteredStation(string Server,string Id,string Token,string? TlsPin,bool AllowInsecureLab=false);
    async Task PrepareLighting(){
        RequireAdmin();
        Say("Проверка библиотек Logitech LED и MSI Mystic Light. Цвет и регистрация не изменятся.");
        var result=await RgbSdkProvisioning.PrepareMachine(CancellationToken.None);
        Say((result.State=="completed"?"Библиотеки подсветки проверены. ":"Загружены не все библиотеки. ")+result.Summary);
    }
    async Task UpgradeInstalledStation(){
        RequireAdmin();RequireExternalKit();
        // Optional lighting provisioning belongs to interactive maintenance only.
        await PrepareLighting();
        if(!await Upgrade(this))return;
        if(Directory.Exists(UpdaterRoot)){
            _=ReleaseTrust.PublicKey(ReadMigrationText(Path.Combine(UpdaterRoot,"release-public.xml"),4096));
            if(UpdaterBuild(Path.Combine(UpdaterRoot,"bin"))!=ReleaseVersion.Current)throw new InstallationFailure("Комплект Updater требует восстановления.");
            if(ExistingTask(UpdaterTask)==null)await RegisterUpdaterTask();
            else if(!VerifiedUpdaterTask() && await Confirm("Включить отключённую задачу автоматического обновления?"))SetTask(UpdaterTask,true);
            Say(VerifiedUpdaterTask()?"Автоматические обновления включены.":"Задача Updater отключена.");return;
        }
        var cfg=JsonSerializer.Deserialize<RegisteredStation>(ReadMigrationText(Path.Combine(Root,AgentDefaults.Files.Settings),16384),Json);
        if(cfg==null || !Uri.TryCreate(cfg.Server,UriKind.Absolute,out var origin) || origin.Scheme!="https" ||
           origin.UserInfo.Length!=0 || origin.PathAndQuery!="/" || origin.Fragment.Length!=0 ||
           !Guid.TryParseExact(cfg.Id,"N",out _) || cfg.Token is not {Length:64} || !cfg.Token.All(Uri.IsHexDigit)){
            Say("Для автоматических обновлений подключите доверенный ключ через обслуживание станции.");return;
        }
        using var client=new HttpClient(LocalTls.Handler(origin,cfg.TlsPin)){Timeout=TimeSpan.FromSeconds(15),MaxResponseContentBufferSize=4096};
        client.DefaultRequestHeaders.Authorization=new("Bearer",cfg.Token);
        using var reply=await client.GetAsync(new Uri(origin,"/api/v1/service/"+cfg.Id+"/release-key"));
        if(!reply.IsSuccessStatusCode){Say("Компоненты обновлены. Server пока не предоставил ключ автоматических обновлений.");return;}
        var key=ReleaseTrust.PublicKey(await reply.Content.ReadAsStringAsync());
        if(await Confirm("Включить автоматические обновления с "+origin.Host+"? Отпечаток ключа: "+ReleaseTrust.Fingerprint(key))){
            await ProvisionInitialUpdater(key);Say("Задача обновления активна. Проверка выполняется каждые пять минут.");
        }
    }
    // Explicit, elevated Setup. Background signed updates retain their idle-session policy.
    sealed class MaintenancePause : IDisposable {
        bool requested;
        public Task Wait(Action<string> notify)=>StationAgent.Stop(notify,()=>requested=true);
        public void Resume(){
            requested=false;
            TryStartManagedAgent();
        }
        public void Dispose(){
            // Leave an unresolved migration to the existing recovery path.
            if(requested&&!File.Exists(MigrationMarker))TryStartManagedAgent();
        }
    }
    internal static async Task<int> UpgradeUnattended(){
        if(!await Upgrade(null))return 1;
        // A previous setup may have written the trusted Updater before registering its launch task.
        // Preserve intentionally disabled updates, and never reconstruct an Agent identity from local guesses.
        if(File.Exists(UpdaterVersion)&&ExistingTask(UpdaterTask)==null){
            try{
                InstallationLog.Write("Восстановление задачи автоматических обновлений F5.");
                _=ReleaseTrust.PublicKey(ReadMigrationText(Path.Combine(UpdaterRoot,"release-public.xml"),4096));
                if(ReadMigrationText(UpdaterVersion,256).Trim()!=ReleaseVersion.Current||
                   UpdaterBuild(Path.Combine(UpdaterRoot,"bin"))!=ReleaseVersion.Current)
                    throw new InstallationFailure("Комплект Updater требует восстановления.");
                await RegisterUpdaterTask();
            }catch(Exception e){return InstallationLog.Error(e,InstallationStatus.UpdaterSetup);}
        }
        var agentEnabled=TaskEnabled(AgentTask);
        if(agentEnabled==null)return InstallationLog.Fail(InstallationStatus.AgentSetup,
            "Служба обновлена. Задача автозапуска Agent отсутствует. Повторите подключение с комплектом клуба для пользовательского сеанса.");
        if(!agentEnabled.Value)return InstallationLog.Fail(InstallationStatus.AgentSetup,
            "Служба обновлена. Включите задачу F5DeviceOpsAgent в планировщике Windows.");
        // A failed task registration in 1.1.24 could leave this marker on an
        // otherwise functioning station. Clear it only after successful repair.
        var settings=JsonSerializer.Deserialize<RegisteredStation>(ReadMigrationText(Path.Combine(Root,AgentDefaults.Files.Settings),16384),Json);
        if(settings!=null&&ManagedInstallChannel.Pending(Root,settings.Id)&&File.Exists(UpdaterVersion)&&
           !File.Exists(Path.Combine(AgentEnrollmentRoot,"enrollment.json"))&&VerifiedUpdaterTask(true)){
            File.Delete(Path.Combine(Root,ManagedInstallChannel.PendingFile));
            File.Delete(Path.Combine(Root,"first-install.previous"));
        }
        return 0;
    }

    // Both entry points use the same staged replacement, locks, health check and rollback.
    static async Task<bool> Upgrade(SetupForm? ui,Action? managedGuard=null,Func<Task>? managedCommit=null,Action<string>? managedVerifyStage=null){
        void Report(string text){if(ui==null)InstallationLog.Write(text);else ui.Say(text);}
        void Step(int completed,string label){if(ui==null)InstallationLog.Write(label);else ui.Stage(completed,label);}
        RequireAdmin();RequireExternalKit();CheckNoMigration();if(File.Exists(UpdaterRepairMarker))throw new InstallationFailure("Сначала восстановите Updater.");
        if(!RegisteredStationSettingsValid())throw new InstallationFailure("Нужна действующая регистрация F5.");
        var agentAbsent=UpdaterPathAbsent(Agent);
        CheckTree(Root);if(!agentAbsent)CheckTree(Agent);CheckUpdaterIdle();
        _=StationServiceExists(); // Reject unrelated SCM registrations before requesting a pause.
        ClientReplacement.CheckTasks();
        var previous=VersionAt(Path.Combine(Root,"bin"));
        bool OriginalComponents()=>VersionAt(Path.Combine(Root,"bin"))==previous&&
            (agentAbsent?UpdaterPathAbsent(Agent):VersionAt(Agent)==previous);
        if(!SupportedPrevious(previous)||!OriginalComponents()||Version.Parse(previous)>Version.Parse(ReleaseVersion.Current))throw new InstallationFailure("Поддерживаются согласованные версии 0.9.4–0.9.9, совместимые версии 1.x; понижение не разрешено.");
        var hasUpdater=Directory.Exists(Path.Combine(UpdaterRoot,"bin"));var updaterEnabled=TaskEnabled(UpdaterTask);var workerEnabled=TaskEnabled(WorkerTask);
        if(updaterEnabled!=null&&!hasUpdater)throw new InstallationFailure("Обнаружен старый ненативный Updater. Сначала завершите переход на C# Updater.");
        if(hasUpdater&&(!File.Exists(Path.Combine(UpdaterRoot,"bin",StationFiles.UpdaterExecutable))||!File.Exists(UpdaterVersion)||!File.Exists(Path.Combine(UpdaterRoot,"release-public.xml"))))throw new InstallationFailure("Неполная установка Updater; требуется диагностика.");
        if(hasUpdater&&ReadMigrationText(UpdaterVersion,256).Trim()!=previous)throw new InstallationFailure("Маркер установленной версии не соответствует компонентам; требуется диагностика.");
        var p=new UpgradePlan(Guid.NewGuid().ToString("N"),previous,ReleaseVersion.Current,hasUpdater,updaterEnabled,workerEnabled,Directory.Exists(Path.Combine(Root,"automation-bin")),agentAbsent,TaskEnabled(AgentTask));
        var parts=UpgradeParts(p);
        foreach(var part in parts){
            var source=Path.Combine(Kit,part.Name);CheckTree(source);
            if(VersionAt(source)!=p.Target||!File.Exists(Path.Combine(source,"F5."+part.Name+".exe"))||
               AssemblyName.GetAssemblyName(Path.Combine(source,"F5."+part.Name+".dll")).Version?.ToString(3)!=p.Target)
                throw new InstallationFailure("В комплекте отсутствует компонент или не совпадает его версия.");
        }
        var warning=p.LegacyAutomation?" Устаревший Worker будет отключён. Настройте его заново после перехода.":"";
        if(ui!=null&&!await ui.Confirm($"Перейти с {previous} на {p.Target} (или восстановить ту же версию)? Завершите задания, закройте игры и Worker. Установщик запросит паузу управляемого Agent, заново зарегистрирует службу станции и сохранит настройки и токены.{warning}"))return false;
        managedGuard?.Invoke();
        using var migrationLock=OpenMaintenanceLock(Path.Combine(Root,"migration.lock"));CheckNoMigration();
        using var runLock=hasUpdater?OpenMaintenanceLock(Path.Combine(UpdaterRoot,"run.lock")):null;CheckUpdaterIdle();
        if(ExistingTask("F5DeviceOpsUpdaterHandoff")!=null)throw new InstallationFailure("Сначала завершите самообновление Updater.");if(File.Exists(UpdaterRepairMarker))throw new InstallationFailure("Сначала восстановите Updater.");
        if(!OriginalComponents())throw new InstallationFailure("Версия изменилась во время подготовки");
        managedGuard?.Invoke();
        var backup=BackupOf(p);var stage=Path.Combine(backup,"stage");Directory.CreateDirectory(stage);Protect(backup);
        Step(0,"1/6. Подготовка копии компонентов…");
        using var pause=new MaintenancePause();
        FileStream? gate=null;
        try{
            await Task.Run(()=>{foreach(var part in parts)CopyTree(Path.Combine(Kit,part.Name),Path.Combine(stage,part.Name));if(hasUpdater)File.Copy(UpdaterVersion,Path.Combine(backup,"version.old"));});
            managedVerifyStage?.Invoke(stage);
            managedGuard?.Invoke();
            CheckMigrationRestore(p);
            // Never interrupt the running client if the service is still executing a job.
            gate=await WaitForOperationLock();
            managedGuard?.Invoke();
            await pause.Wait(Report);
            CheckUpdaterIdle();ClientReplacement.CheckTasks();
            if(!Idle()||!OriginalComponents())
                throw new InstallationFailure("Состояние станции изменилось до начала перехода.");
            if(managedCommit!=null)await managedCommit();
            managedGuard?.Invoke();
            WriteMigration(MigrationMarker,p); // durable record before changing tasks or live binaries
        }catch{
            gate?.Dispose();
            if(!File.Exists(MigrationMarker)&&Directory.Exists(backup))Directory.Delete(backup,true);
            throw;
        }
        try {
            managedGuard?.Invoke();
            ComponentEventSpool.Add(Root,"updater","migration-started");
            Step(1,"2/6. Приостановка фонового обновления и автоматизации…");SetTask(UpdaterTask,updaterEnabled==null?null:false);SetTask(WorkerTask,workerEnabled==null?null:false);
            CheckUpdaterIdle();if(!Idle()||!OriginalComponents()||!RegisteredStationSettingsValid())throw new InstallationFailure("Активные процессы F5 или станция изменилась во время подготовки");
            if(p.AgentEnabled==true)SetTask(AgentTask,false);
            managedGuard?.Invoke();
            Step(2,"3/6. Остановка службы…");
            await StopStationService();
            await WaitForClientFiles();
            managedGuard?.Invoke();
            Step(3,"4/6. Замена компонентов с резервированием…");
            await Task.Run(()=>{
                foreach(var part in parts){
                    var source=Path.Combine(stage,part.Name);
                    if(p.AgentAbsent&&part.Name=="agent")Directory.Move(source,part.Live);
                    else DirectorySwap.Apply(part.Live,source,Path.Combine(backup,part.Name));
                }
                if(p.LegacyAutomation)Directory.Move(Path.Combine(Root,"automation-bin"),Path.Combine(backup,"automation-bin"));
                Protect(Agent,true);if(hasUpdater)WriteVersion(p.Target);
            });
            await DeleteStationService();
            await CreateStationService();
            File.Delete(Path.Combine(Root,StationFiles.ServiceHealth));gate.Dispose();gate=null;
            Step(4,"5/6. Запуск службы и проверка связи…");await StartService();await WaitVersion(p.Target);
            Step(5,"6/6. Завершение перехода…");
            if(!p.LegacyAutomation)SetTask(WorkerTask,workerEnabled);
            if(hasUpdater&&updaterEnabled!=null)NormalizeUpdaterTask();
            SetTask(UpdaterTask,updaterEnabled);SetTask(AgentTask,p.AgentEnabled);File.Delete(MigrationMarker);
            if(ui!=null)ui.progress.Value=6;
            ComponentEventSpool.Add(Root,"updater","migration-completed");
            // Only a committed local installation, including a same-version reinstall.
            // The new service rechecks the authenticated club policy under operation.lock.
            try{
                var station=JsonSerializer.Deserialize<RegisteredStation>(ReadMigrationText(Path.Combine(Root,AgentDefaults.Files.Settings),16384),Json);
                if(managedGuard==null&&station!=null&&!station.AllowInsecureLab&&new Uri(station.Server).Scheme=="https")
                    InstallerProtocol.Write(Path.Combine(Root,"ssh-after-setup.json"),new{station=station.Id,version=p.Target});
            }catch(Exception e){Report("Не удалось запланировать проверку версии OpenSSH. "+e.GetType().Name);}
            pause.Resume();
            Report(ui==null?"Служба подтвердила связь. Резервная копия сохранена.":
                "Готово. Служба подтвердила связь. Резервная копия сохранена в "+backup+".");
            return true;
        }catch(Exception e){
            gate?.Dispose();gate=null;
            // После удаления журнала переход уже завершён: не отменяем подтверждённую установку.
            if(!File.Exists(MigrationMarker))throw;
            if(ui==null)InstallationLog.Error(e);
            Report("Переход не подтверждён: "+e.GetType().Name+". Попытка безопасного отката…");
            try{
                // migration.lock и run.lock всё ещё удерживаются текущим переходом.
                await RestoreMigrationLocked(p,Report);
            }catch(Exception rollback){
                ComponentEventSpool.Add(Root,"updater","migration-review");
                if(ui==null){
                    InstallationLog.Error(rollback);
                    throw new InstallationFailure("Служба не подтвердила откат. Проверьте журнал и выполните восстановление прерванной миграции.");
                }
                throw new IOException("Автоматический откат не подтверждён ("+rollback.GetType().Name+"). Если журнал сохранён, выполните восстановление прерванной миграции после диагностики.",new AggregateException(e,rollback));
            }
            if(managedGuard!=null)throw new ManagedLegacyRollbackException();
            if(ui==null)throw new InstallationFailure("Обновление не выполнено. Прежняя версия восстановлена, связь со службой подтверждена.");
            throw new IOException("Обновление не выполнено ("+e.GetType().Name+"); прежняя версия восстановлена, heartbeat подтверждён.",e);
        }finally{gate?.Dispose();}
    }
    static void WriteVersion(string value)=>WriteMigrationFile(UpdaterVersion,stream=>stream.Write(System.Text.Encoding.UTF8.GetBytes(value)));
    async Task RecoverMigration(){
        RequireAdmin();RequireExternalKit();if(!File.Exists(MigrationMarker)){Say("Незавершённый переход не найден.");return;}
        using var migrationLock=OpenMaintenanceLock(Path.Combine(Root,"migration.lock"));var p=ReadMigration<UpgradePlan>(MigrationMarker);CheckMigrationPaths(p);
        CheckMigrationRestore(p);
        if(!Idle()||!await Confirm("Восстановить прежние компоненты "+p.Previous+" из резервной копии? Закройте агент и Worker, завершите задания."))return;
        using var runLock=p.HasUpdater?OpenMaintenanceLock(Path.Combine(UpdaterRoot,"run.lock")):null;
        await RestoreMigrationLocked(p,Say);
        if(p.AgentEnabled==true&&!p.AgentAbsent)TryStartManagedAgent();
    }
    /// <summary>Единый откат для аварийного и ручного восстановления; вызывается под migration.lock и, если установлен Updater, run.lock.</summary>
    static async Task RestoreMigrationLocked(UpgradePlan p,Action<string> report){
        CheckMigrationPaths(p);CheckMigrationRestore(p);CheckUpdaterIdle();ClientReplacement.CheckTasks();
        SetTask(UpdaterTask,p.UpdaterEnabled==null?null:false);SetTask(WorkerTask,p.WorkerEnabled==null?null:false);
        using(var gate=await WaitForOperationLock()){
            if(!Idle())throw new InstallationFailure("Активные процессы F5");
            CheckMigrationRestore(p);report("Остановка службы и восстановление прежних файлов…");
            if(p.AgentEnabled==true)SetTask(AgentTask,false);
            await StopStationService();
            var backup=BackupOf(p);
            if(UpgradeParts(p).Any(part=>Directory.Exists(Path.Combine(backup,part.Name))))await WaitForClientFiles();
            await Task.Run(()=>{
                foreach(var part in UpgradeParts(p).Reverse()){
                    var failed=Path.Combine(backup,"failed-"+part.Name);
                    if(p.AgentAbsent&&part.Name=="agent"){
                        if(Directory.Exists(part.Live))Directory.Move(part.Live,failed);
                    }else DirectorySwap.Restore(part.Live,Path.Combine(backup,part.Name),failed);
                }
                if(p.LegacyAutomation){var old=Path.Combine(backup,"automation-bin");if(Directory.Exists(old)){if(Directory.Exists(Path.Combine(Root,"automation-bin")))throw new InstallationFailure("Конфликт старой автоматизации");Directory.Move(old,Path.Combine(Root,"automation-bin"));}}
                if(!p.AgentAbsent)Protect(Agent,true);
                if(p.HasUpdater)WriteVersion(ReadMigrationText(Path.Combine(backup,"version.old"),256).Trim());
            });
            // A failed create, or a crash after sc delete, leaves nothing for StartService to open.
            if(!StationServiceExists())await CreateStationService();
            File.Delete(Path.Combine(Root,StationFiles.ServiceHealth));
        }
        report("Проверка связи прежней версии…");await StartService();await WaitVersion(p.Previous);SetTask(WorkerTask,p.WorkerEnabled);SetTask(UpdaterTask,p.UpdaterEnabled);SetTask(AgentTask,p.AgentEnabled);File.Delete(MigrationMarker);ComponentEventSpool.Add(Root,"updater","migration-restored");report("Прежняя версия восстановлена; heartbeat подтверждён.");
    }

    internal static void MigrationMetadataSelfTest(){
        StationServiceSelfTest();
        StationAgent.SelfTest();
        var root=Path.Combine(Path.GetTempPath(),"f5-migration-metadata-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        try{
            var marker=Path.Combine(root,"marker.json");var now=DateTimeOffset.UtcNow;
            var pause=new UpdatePause(Guid.NewGuid().ToString("N"),now.AddSeconds(165));
            WriteMigration(marker,pause);
            var received=ReadMigration<UpdatePause>(marker);
            if(received!=pause||!received.Valid(now)||!received.Valid(now.AddSeconds(150))||received.Valid(now.AddSeconds(165)))
                throw new Exception("Managed pause request lifetime");
            var install=received with{Installer=true};
            WriteMigration(marker,install);
            if(ReadMigration<UpdatePause>(marker)!=install||!install.AllowsExit(false,true,false,false)||
                install.AllowsExit(true,false,true,true)||received.AllowsExit(false,false,true,false)||
                received.AllowsExit(true,false,false,false)||received.AllowsExit(true,true,true,false)||
                !received.AllowsExit(true,false,true,false))
                throw new Exception("Explicit setup and scheduled idle policy mixed");
            File.WriteAllText(marker,JsonSerializer.Serialize(new{pause.Id,pause.ExpiresAt}));
            if(ReadMigration<UpdatePause>(marker).Installer)throw new Exception("Old marker bypassed idle policy");
            try{StationAgent.CheckPauseMarker(marker,now);throw new Exception("Active pause ignored");}
            catch(InstallationFailure){}
            StationAgent.CheckPauseMarker(marker,pause.ExpiresAt);
            WriteMigration(marker,install);
            StationAgent.CheckPauseMarker(marker,install.ExpiresAt.AddMinutes(1));
            WriteMigration(marker,new{pause.Id});
            try{StationAgent.CheckPauseMarker(marker,now);throw new Exception("Missing pause expiry ignored");}
            catch(InstallationFailure){}
            WriteMigration(marker,new{version="1.0.0",utc=now});
            if(!MigrationHealthMarker(marker,"1.0.0",now)||MigrationHealthMarker(marker,"1.1.0",now))throw new Exception("Migration heartbeat version");
            WriteMigration(marker,new{version="1.0.0",utc=now.AddSeconds(20)});
            if(MigrationHealthMarker(marker,"1.0.0",now))throw new Exception("Future migration heartbeat");
            File.WriteAllText(marker,new string('x',65537));
            bool rejected=false;try{ReadMigrationText(marker);}catch(InvalidDataException){rejected=true;}
            if(!rejected)throw new Exception("Oversized migration metadata");
            var blocked=Path.Combine(root,"blocked");Directory.CreateDirectory(blocked);
            rejected=false;try{WriteMigration(blocked,new{version="1.0.0"});}catch(Exception e) when(e is IOException or UnauthorizedAccessException){rejected=true;}
            if(!rejected||Directory.GetFiles(root,"blocked.*.tmp").Length!=0)throw new Exception("Migration marker write failure");
            var backup=Path.Combine(root,"backup");Directory.CreateDirectory(backup);
            var parts=new[]{("service",Path.Combine(root,"service")),("agent",Path.Combine(root,"agent"))};
            foreach(var part in parts)Directory.CreateDirectory(part.Item2);
            Directory.CreateDirectory(Path.Combine(backup,"service"));
            var checkedParts=new List<string>();
            rejected=false;try{CheckRestoreSources(parts,backup,(source,name)=>{
                checkedParts.Add(name);if(name=="agent")throw new InvalidDataException("Fixture invalid original");
            });}catch(InvalidDataException){rejected=true;}
            if(!rejected||checkedParts.Count!=2||!Directory.Exists(parts[0].Item2)||!Directory.Exists(Path.Combine(backup,"service")))
                throw new Exception("Migration preflight changed original components");
            Directory.CreateDirectory(Path.Combine(backup,"failed-service"));
            rejected=false;try{CheckRestoreSources(parts,backup,(_,_)=>{});}catch(IOException){rejected=true;}
            if(!rejected)throw new Exception("Migration quarantine conflict accepted");
            // Прерванная миграция: заменена только служба, агент остаётся исходным.
            var fixture=Path.Combine(root,"partial");Directory.CreateDirectory(fixture);
            var oldParts=Path.Combine(fixture,"backup");Directory.CreateDirectory(oldParts);
            var staged=Path.Combine(fixture,"stage");Directory.CreateDirectory(staged);
            var partialParts=new[]{(Name:"service",Live:Path.Combine(fixture,"service")),(Name:"agent",Live:Path.Combine(fixture,"agent"))};
            foreach(var part in partialParts){Directory.CreateDirectory(part.Live);File.WriteAllText(Path.Combine(part.Live,"version.fixture"),"old");}
            var registration=Path.Combine(fixture,"settings.fixture");File.WriteAllText(registration,"synthetic-registration");
            File.WriteAllText(Path.Combine(staged,"version.fixture"),"new");
            DirectorySwap.Apply(partialParts[0].Live,staged,Path.Combine(oldParts,"service"));
            CheckRestoreSources(partialParts,oldParts,(source,_)=>{
                if(File.ReadAllText(Path.Combine(source,"version.fixture"))!="old")throw new InvalidDataException("Invalid rollback source");
            });
            foreach(var part in partialParts.Reverse())
                DirectorySwap.Restore(part.Live,Path.Combine(oldParts,part.Name),Path.Combine(oldParts,"failed-"+part.Name));
            if(partialParts.Any(part=>File.ReadAllText(Path.Combine(part.Live,"version.fixture"))!="old")||
                File.ReadAllText(registration)!="synthetic-registration"||
                File.ReadAllText(Path.Combine(oldParts,"failed-service","version.fixture"))!="new")
                throw new Exception("Partial migration rollback");
            CheckUpdaterDefinition();
            ClientReplacement.SelfTest(root);
            UpdaterRepairMetadataSelfTest(root);
            Console.WriteLine("PASS: migration metadata bounds, marker failure, all-component recovery preflight, partial rollback and incomplete Updater recovery");
        }finally{Directory.Delete(root,true);}
    }
}
