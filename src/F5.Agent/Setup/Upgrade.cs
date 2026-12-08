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
    sealed record UpgradePlan(string Id,string Previous,string Target,bool HasUpdater,bool? UpdaterEnabled,bool? WorkerEnabled,bool LegacyAutomation);
    static string VersionAt(string path)=>AssemblyName.GetAssemblyName(Path.Combine(path,"F5.Shared.dll")).Version?.ToString(3)??throw new InvalidDataException("Версия не определена");
    static string BackupOf(UpgradePlan p)=>Path.Combine(Root,"migration-"+p.Id);
    static (string Name,string Live)[] UpgradeParts(UpgradePlan p)=>p.HasUpdater?[("service",Path.Combine(Root,"bin")),("agent",Agent),("updater",Path.Combine(UpdaterRoot,"bin"))]:[("service",Path.Combine(Root,"bin")),("agent",Agent)];
    static bool SupportedPrevious(string v)=>v is "0.9.4" or "0.9.5" or "0.9.6" or "0.9.7" or "0.9.8" or "0.9.9" or "1.0.0" || v==ReleaseVersion.Current;
    static void CheckNoMigration(){if(File.Exists(MigrationMarker))throw new IOException("Есть незавершённый переход F5. Откройте восстановление прерванной миграции из установочного комплекта.");}
    static dynamic? ExistingTask(string name){dynamic folder=TaskFolder();foreach(dynamic t in folder.GetTasks(1))if(string.Equals((string)t.Name,name,StringComparison.OrdinalIgnoreCase))return t;return null;}
    static bool? TaskEnabled(string name){dynamic? t=ExistingTask(name);return t==null?null:(bool)t.Enabled;}
    static void SetTask(string name,bool? enabled){if(enabled==null)return;dynamic? t=ExistingTask(name);if(t==null)throw new IOException("Отсутствует задача F5: "+name);t.Enabled=enabled.Value;}
    static void CheckUpdaterIdle(){if(Process.GetProcessesByName("F5.Updater").Length!=0)throw new IOException("Дождитесь завершения Updater.");if(File.Exists(Path.Combine(UpdaterRoot,"transaction.json")))throw new IOException("Незавершённая транзакция Updater; сначала восстановите её прежней версией.");}
    static void WriteMigration<T>(string file,T value){var tmp=file+".tmp";using(var stream=new FileStream(tmp,FileMode.Create,FileAccess.Write,FileShare.None)){JsonSerializer.Serialize(stream,value);stream.Flush(true);}File.Move(tmp,file,true);}
    static void CheckMigrationPaths(UpgradePlan p){if(!Guid.TryParseExact(p.Id,"N",out _)||!SupportedPrevious(p.Previous)||p.Target!=ReleaseVersion.Current)throw new InvalidDataException("Неподдерживаемый журнал миграции");CheckTree(Root);if(Directory.Exists(Agent))CheckTree(Agent);if(!Directory.Exists(BackupOf(p)))throw new IOException("Резервная копия отсутствует");}
    static bool VersionHealthy(string version){try{using var d=JsonDocument.Parse(File.ReadAllText(Path.Combine(Root,"service-health.json")));var utc=d.RootElement.GetProperty("utc").GetDateTimeOffset();return d.RootElement.GetProperty("version").GetString()==version&&Math.Abs((DateTimeOffset.UtcNow-utc).TotalSeconds)<45;}catch{return false;}}
    async Task WaitVersion(string version){for(int i=0;i<30;i++){await Task.Delay(2000);if(VersionHealthy(version))return;}throw new IOException("Heartbeat версии "+version+" не подтверждён.");}
    static FileStream OpenMaintenanceLock(string path)=>new(path,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
    static async Task StartService(){using var sc=new System.ServiceProcess.ServiceController(ServiceName);sc.Refresh();if(sc.Status!=System.ServiceProcess.ServiceControllerStatus.Running){if(sc.Status==System.ServiceProcess.ServiceControllerStatus.Stopped)sc.Start();await Task.Run(()=>sc.WaitForStatus(System.ServiceProcess.ServiceControllerStatus.Running,TimeSpan.FromSeconds(30)));}}
    void Stage(int completed,string label){progress.IsIndeterminate=false;progress.Maximum=6;progress.Value=completed;Say(label);}
    async Task Upgrade(){
        RequireAdmin();RequireExternalKit();CheckNoMigration();if(File.Exists(UpdaterRepairMarker))throw new IOException("Сначала восстановите Updater.");
        if(!Directory.Exists(Root)||!Directory.Exists(Agent)||!File.Exists(Path.Combine(Root,"settings.json")))throw new IOException("Нужна существующая установка F5.");
        CheckTree(Root);CheckTree(Agent);CheckUpdaterIdle();
        var previous=VersionAt(Path.Combine(Root,"bin"));if(!SupportedPrevious(previous)||VersionAt(Agent)!=previous||Version.Parse(previous)>Version.Parse(ReleaseVersion.Current))throw new IOException("Поддерживаются согласованные версии 0.9.4–0.9.9, 1.0.0 и текущая версия; понижение не разрешено.");
        var hasUpdater=Directory.Exists(Path.Combine(UpdaterRoot,"bin"));var updaterEnabled=TaskEnabled(UpdaterTask);var workerEnabled=TaskEnabled(WorkerTask);
        if(updaterEnabled!=null&&!hasUpdater)throw new IOException("Обнаружен старый ненативный Updater. Сначала завершите переход на C# Updater.");
        if(hasUpdater&&(!File.Exists(Path.Combine(UpdaterRoot,"bin","F5.Updater.exe"))||!File.Exists(UpdaterVersion)||!File.Exists(Path.Combine(UpdaterRoot,"release-public.xml"))))throw new IOException("Неполная установка Updater; требуется диагностика.");
        var p=new UpgradePlan(Guid.NewGuid().ToString("N"),previous,ReleaseVersion.Current,hasUpdater,updaterEnabled,workerEnabled,Directory.Exists(Path.Combine(Root,"automation-bin")));
        var parts=UpgradeParts(p);foreach(var part in parts){var source=Path.Combine(Kit,part.Name);CheckTree(source);if(VersionAt(source)!=p.Target||!File.Exists(Path.Combine(source,"F5."+part.Name+".exe")))throw new IOException("Неполный комплект "+part.Name);}
        if(!Idle()||!await Confirm($"Перейти с {previous} на {p.Target} (или восстановить ту же версию)? ПК должен быть свободен, задания на сервере завершены, агент и Worker закрыты. Сохраняются настройки и токены. Старый Worker будет отключён; настройте его заново после перехода."))return;
        using var migrationLock=OpenMaintenanceLock(Path.Combine(Root,"migration.lock"));CheckNoMigration();
        using var runLock=hasUpdater?OpenMaintenanceLock(Path.Combine(UpdaterRoot,"run.lock")):null;CheckUpdaterIdle();if(File.Exists(UpdaterRepairMarker))throw new IOException("Сначала восстановите Updater.");
        if(VersionAt(Path.Combine(Root,"bin"))!=previous||VersionAt(Agent)!=previous)throw new IOException("Версия изменилась во время подготовки");
        var backup=BackupOf(p);var stage=Path.Combine(backup,"stage");Directory.CreateDirectory(stage);Protect(backup);
        Stage(0,"1/6. Подготовка копии компонентов…");
        await Task.Run(()=>{foreach(var part in parts)CopyTree(Path.Combine(Kit,part.Name),Path.Combine(stage,part.Name));if(hasUpdater)File.Copy(UpdaterVersion,Path.Combine(backup,"version.old"));});
        WriteMigration(MigrationMarker,p);ComponentEventSpool.Add(Root,"updater","migration-started"); // durable record before changing tasks or live binaries
        FileStream? gate=null;
        try {
            Stage(1,"2/6. Приостановка фонового обновления и автоматизации…");SetTask(UpdaterTask,updaterEnabled==null?null:false);SetTask(WorkerTask,workerEnabled==null?null:false);
            CheckUpdaterIdle();gate=OpenMaintenanceLock(Path.Combine(Root,"operation.lock"));if(!Idle()||VersionAt(Path.Combine(Root,"bin"))!=previous||VersionAt(Agent)!=previous)throw new IOException("Активные процессы F5 или версия изменилась во время подготовки");
            Stage(2,"3/6. Остановка службы…");await StopService();
            Stage(3,"4/6. Замена компонентов с резервированием…");
            await Task.Run(()=>{foreach(var part in parts)DirectorySwap.Apply(part.Live,Path.Combine(stage,part.Name),Path.Combine(backup,part.Name));if(p.LegacyAutomation)Directory.Move(Path.Combine(Root,"automation-bin"),Path.Combine(backup,"automation-bin"));Protect(Agent,true);if(hasUpdater)WriteVersion(p.Target);});
            File.Delete(Path.Combine(Root,"service-health.json"));gate.Dispose();gate=null;
            Stage(4,"5/6. Запуск службы и проверка связи…");await StartService();await WaitVersion(p.Target);
            Stage(5,"6/6. Завершение перехода…");SetTask(UpdaterTask,updaterEnabled);File.Delete(MigrationMarker);progress.Value=6;ComponentEventSpool.Add(Root,"updater","migration-completed");Say("Готово. Резервные бинарники: "+backup+". Запустите агент в обычном сеансе; Worker настройте заново при необходимости.");
        }catch(Exception e){ComponentEventSpool.Add(Root,"updater","migration-review");Say("Переход не подтверждён: "+e.GetType().Name+". Журнал сохранён. Выполните «Восстановить прерванную миграцию» после проверки, что нет активных задач.");throw;}finally{gate?.Dispose();}
    }
    static void WriteVersion(string value){var tmp=UpdaterVersion+".migration.tmp";using(var stream=new FileStream(tmp,FileMode.Create,FileAccess.Write,FileShare.None)){var bytes=System.Text.Encoding.UTF8.GetBytes(value);stream.Write(bytes);stream.Flush(true);}File.Move(tmp,UpdaterVersion,true);}
    async Task RecoverMigration(){
        RequireAdmin();RequireExternalKit();if(!File.Exists(MigrationMarker)){Say("Незавершённый переход не найден.");return;}
        using var migrationLock=OpenMaintenanceLock(Path.Combine(Root,"migration.lock"));var p=JsonSerializer.Deserialize<UpgradePlan>(File.ReadAllText(MigrationMarker))??throw new InvalidDataException("Некорректный журнал");CheckMigrationPaths(p);
        if(!Idle()||!await Confirm("Восстановить прежние компоненты "+p.Previous+" из резервной копии? Закройте агент и Worker, завершите задания."))return;
        SetTask(UpdaterTask,p.UpdaterEnabled==null?null:false);SetTask(WorkerTask,p.WorkerEnabled==null?null:false);
        using var runLock=p.HasUpdater?OpenMaintenanceLock(Path.Combine(UpdaterRoot,"run.lock")):null;CheckUpdaterIdle();
        using(var gate=OpenMaintenanceLock(Path.Combine(Root,"operation.lock"))){if(!Idle())throw new IOException("Активные процессы F5");Say("Остановка службы и восстановление прежних файлов…");await StopService();var backup=BackupOf(p);
            await Task.Run(()=>{foreach(var part in UpgradeParts(p).Reverse())DirectorySwap.Restore(part.Live,Path.Combine(backup,part.Name),Path.Combine(backup,"failed-"+part.Name));if(p.LegacyAutomation){var old=Path.Combine(backup,"automation-bin");if(Directory.Exists(old)){if(Directory.Exists(Path.Combine(Root,"automation-bin")))throw new IOException("Конфликт старой автоматизации");Directory.Move(old,Path.Combine(Root,"automation-bin"));}}Protect(Agent,true);if(p.HasUpdater)WriteVersion(File.ReadAllText(Path.Combine(backup,"version.old")));});File.Delete(Path.Combine(Root,"service-health.json"));}
        Say("Проверка связи прежней версии…");await StartService();await WaitVersion(p.Previous);SetTask(WorkerTask,p.WorkerEnabled);SetTask(UpdaterTask,p.UpdaterEnabled);File.Delete(MigrationMarker);ComponentEventSpool.Add(Root,"updater","migration-restored");Say("Прежняя версия восстановлена; heartbeat подтверждён.");
    }
}
