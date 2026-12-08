using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using F5.Shared;

namespace F5.AgentInternal.Setup;
sealed partial class SetupForm {
    static string UpdaterRepairMarker=>Path.Combine(UpdaterRoot,"self-repair.json");
    sealed record UpdaterRepairPlan(string Id,string Previous,string Target,string PreviousHash,string TargetHash,bool Enabled);
    static string UpdaterHash(string directory){
        CheckTree(directory);using var sha=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach(var file in Directory.EnumerateFiles(directory,"*",SearchOption.AllDirectories).OrderBy(x=>Path.GetRelativePath(directory,x),StringComparer.Ordinal)){
            sha.AppendData(System.Text.Encoding.UTF8.GetBytes(Path.GetRelativePath(directory,file).Replace('\\','/')+"\0"));
            using var stream=File.OpenRead(file);sha.AppendData(SHA256.HashData(stream));
        }
        return Convert.ToHexString(sha.GetHashAndReset());
    }
    static string UpdaterBuild(string dir){
        CheckTree(dir);var version=VersionAt(dir);
        foreach(var file in new[]{"F5.Updater.exe","F5.Updater.dll","F5.Updater.deps.json","F5.Updater.runtimeconfig.json","coreclr.dll","hostfxr.dll","hostpolicy.dll"})if(!File.Exists(Path.Combine(dir,file)))throw new IOException("Неполный комплект Updater: "+file);
        if(AssemblyName.GetAssemblyName(Path.Combine(dir,"F5.Updater.dll")).Version?.ToString(3)!=version)throw new IOException("Несогласованная версия Updater");
        return version;
    }
    static async Task TestUpdater(string directory){
        var info=new ProcessStartInfo(Path.Combine(directory,"F5.Updater.exe")){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=directory};info.ArgumentList.Add("--self-test");
        using var child=Process.Start(info)??throw new IOException("Не запущен самотест Updater");using var stop=new CancellationTokenSource(TimeSpan.FromMinutes(2));try{await child.WaitForExitAsync(stop.Token);}catch(OperationCanceledException){try{child.Kill(true);}catch{}throw new TimeoutException("Самотест Updater не завершился.");}
        if(child.ExitCode!=0)throw new IOException("Самотест Updater: "+child.ExitCode);
    }
    static bool VerifiedUpdaterTask(){
        dynamic? task=ExistingTask(UpdaterTask);if(task==null)throw new IOException("Задача Updater не найдена.");
        dynamic def=task.Definition;if((int)def.Actions.Count!=1||(int)def.Principal.LogonType!=5)throw new IOException("Не подтверждена задача SYSTEM Updater.");
        var principal=(string)def.Principal.UserId;var sid=principal.Equals("SYSTEM",StringComparison.OrdinalIgnoreCase)||principal.Equals("NT AUTHORITY\\SYSTEM",StringComparison.OrdinalIgnoreCase)||principal=="S-1-5-18";
        dynamic action=def.Actions.Item(1);var path=((string)action.Path).Trim('"');
        if(!sid||!path.Equals(Path.Combine(UpdaterRoot,"bin","F5.Updater.exe"),StringComparison.OrdinalIgnoreCase)||!string.IsNullOrWhiteSpace((string)action.Arguments))throw new IOException("Задача Updater изменена, требуется ручная проверка.");
        return (bool)task.Enabled;
    }
    static string RepairFolder(UpdaterRepairPlan plan){
        if(!Guid.TryParseExact(plan.Id,"N",out _)||!SupportedPrevious(plan.Previous)||!SupportedPrevious(plan.Target)||plan.PreviousHash is not {Length:64}||plan.TargetHash is not {Length:64}||!plan.PreviousHash.All(Uri.IsHexDigit)||!plan.TargetHash.All(Uri.IsHexDigit))throw new InvalidDataException("Недопустимый журнал восстановления Updater.");
        return Path.Combine(UpdaterRoot,"repair-"+plan.Id);
    }
    static void CheckUpdaterHash(string dir,string version,string hash){if(UpdaterBuild(dir)!=version||UpdaterHash(dir)!=hash)throw new IOException("Файлы Updater не соответствуют журналу.");}
    async Task RepairUpdater(){
        RequireAdmin();RequireExternalKit();CheckNoMigration();CheckUpdaterIdle();
        if(File.Exists(UpdaterRepairMarker))throw new IOException("Сначала восстановите прерванную замену Updater.");
        CheckTree(UpdaterRoot);var live=Path.Combine(UpdaterRoot,"bin");var source=Path.Combine(Kit,"updater");
        _=ReleaseTrust.PublicKey(File.ReadAllText(Path.Combine(UpdaterRoot,"release-public.xml")));
        var previous=UpdaterBuild(live);var target=UpdaterBuild(source);if(!SupportedPrevious(previous)||target!=ReleaseVersion.Current||Version.Parse(target)<Version.Parse(previous))throw new IOException("Версия комплекта не подходит.");
        var enabled=VerifiedUpdaterTask();if(!await Confirm("Обновить только Updater "+previous+" → "+target+" из доверенного комплекта? Служба, агент, настройки и ключ выпуска останутся без изменений."))return;
        using var gate=OpenMaintenanceLock(Path.Combine(UpdaterRoot,"run.lock"));CheckUpdaterIdle();
        if(File.Exists(UpdaterRepairMarker)||File.Exists(MigrationMarker))throw new IOException("Есть незавершённое обслуживание.");
        var plan=new UpdaterRepairPlan(Guid.NewGuid().ToString("N"),previous,target,UpdaterHash(live),UpdaterHash(source),enabled);
        var dir=RepairFolder(plan);Directory.CreateDirectory(dir);Protect(dir);var stage=Path.Combine(dir,"stage");
        await Task.Run(()=>CopyTree(source,stage));CheckUpdaterHash(stage,target,plan.TargetHash);await TestUpdater(stage);
        WriteMigration(UpdaterRepairMarker,plan);
        try{SetTask(UpdaterTask,false);CheckUpdaterIdle();CheckUpdaterHash(live,previous,plan.PreviousHash);
            DirectorySwap.Apply(live,stage,Path.Combine(dir,"backup"));CheckUpdaterHash(live,target,plan.TargetHash);await TestUpdater(live);
            SetTask(UpdaterTask,enabled);File.Delete(UpdaterRepairMarker);Say("Updater заменён; самотест пройден. Прежние файлы: "+dir);
        }catch{Say("Замена не подтверждена. Используйте восстановление Updater; задача приостановлена, если журнал сохранён.");throw;}
    }
    async Task RecoverUpdaterRepair(){
        RequireAdmin();RequireExternalKit();CheckNoMigration();if(!File.Exists(UpdaterRepairMarker)){Say("Нет незавершённой замены Updater.");return;}
        var plan=JsonSerializer.Deserialize<UpdaterRepairPlan>(File.ReadAllText(UpdaterRepairMarker))??throw new InvalidDataException("Нет журнала");var dir=RepairFolder(plan);
        if(!await Confirm("Восстановить предыдущие файлы Updater?"))return;
        using var gate=OpenMaintenanceLock(Path.Combine(UpdaterRoot,"run.lock"));CheckUpdaterIdle();_=VerifiedUpdaterTask();SetTask(UpdaterTask,false);CheckTree(dir);
        var live=Path.Combine(UpdaterRoot,"bin");var old=Path.Combine(dir,"backup");
        CheckUpdaterHash(Directory.Exists(old)?old:live,plan.Previous,plan.PreviousHash);
        DirectorySwap.Restore(live,old,Path.Combine(dir,"failed"));CheckUpdaterHash(live,plan.Previous,plan.PreviousHash);await TestUpdater(live);
        SetTask(UpdaterTask,plan.Enabled);File.Delete(UpdaterRepairMarker);Say("Предыдущий Updater восстановлен.");
    }
}
