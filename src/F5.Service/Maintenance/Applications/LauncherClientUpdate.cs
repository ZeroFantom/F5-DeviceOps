using F5.Shared;

// Service dispatch: new workers only, local approved profile, fresh observation before and after.
static class LauncherClientUpdate {
    internal static bool WorkerReady(){
        try{
            var marker=Path.Combine(Operations.Root,"automation","launcher-workflow-ready.json");
            return InteractiveInstall.FreshMarker(marker,DateTimeOffset.UtcNow)&&InteractiveInstall.State()=="ready";
        }catch{return false;}
    }
    static string Observe(LauncherWorkflow.Profile profile){
        var item=LauncherInventory.Collect(profile).Single(x=>x.Key==profile.Key);
        var local=LauncherWorkflow.VersionOf(profile);
        if(!LauncherLocation.Candidate(item)||local==null||item.Version!=local)throw new InvalidDataException("Не удалось определить единственную копию лаунчера на C: или D: и её версию.");
        return local;
    }
    internal static async Task<string> Run(Job job,CentralClient central,Action<string> progress,CancellationToken cancel){
        if(job.Origin!=F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin)throw new InvalidOperationException("Требуется явно подтверждённое задание администратора.");
        var product=LauncherWorkflow.FromKind(job.Kind)??throw new InvalidDataException("Unknown launcher");
        if(product.Key=="tlauncher")
            throw new InvalidOperationException("TLauncher · версия работающего Java-клиента не подтверждена. Установка и переустановка заблокированы. Откройте инструкцию издателя.");
        if(!WorkerReady())throw new InvalidOperationException("Новый FlaUI Worker не готов.");
        var (profile,digest)=LauncherWorkflow.ReadProfile(Operations.Root,product.Key);
        var before=Observe(profile);
        var resultPath=Path.Combine(Operations.Root,"automation",job.Id+".launcher-result.json");
        if(File.Exists(resultPath))throw new InvalidOperationException("Обнаружена прежняя запись результата. Повтор запрещён.");
        if(profile.TargetClientVersion is {} target){
            if(LauncherWorkflow.CompareVersions(product.Key,before,target)<0)throw new InvalidOperationException("Установлен более новый клиент. Откат отключён.");
        }
        var file=LauncherWorkflow.ApprovedPackage(Operations.Root,profile);
        if(profile.TargetClientVersion!=before&&profile.AllowReinstall&&profile.PackageBytes is {} bytes&&!File.Exists(file)){
            var folder=Path.GetDirectoryName(file)!;
            Directory.CreateDirectory(folder);
            if(File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint))throw new InvalidDataException("Недопустимый каталог пакетов.");
            progress("Получение утверждённого установщика из кеша клуба или с NAS");
            try{
                await central.Download(job.Kind,job.Id,null,file,progress,new("",profile.PackageSha256,bytes),cancel);
            }catch(HttpRequestException) when(profile.AllowCli||profile.AllowUi){
                progress("NAS недоступен. Проверяем штатное обновление клиента.");
            }
        }
        if(LauncherWorkflow.ReadProfile(Operations.Root,product.Key).Digest!=digest)throw new InvalidDataException("Профиль изменён при подготовке.");
        await InteractiveInstall.Run(job.Kind,job.Id,profile.PackageSha256.ToUpperInvariant(),progress,digest,before,cancel);
        var result=InstallerProtocol.Read<LauncherWorkflow.ExecutionResult>(resultPath);
        if(LauncherWorkflow.ReadProfile(Operations.Root,product.Key).Digest!=digest)throw new InvalidOperationException("Профиль изменён во время обслуживания.");
        var after=Observe(profile);
        if(result.Before!=before||result.After!=after||!LauncherWorkflow.TerminalSuccess(result.State)||
            result.State=="Updated"&&!LauncherWorkflow.ConfirmedIncrease(profile,before,after)||
            result.State is ("Current" or "Reinstalled")&&(after!=before||profile.TargetClientVersion!=after))
            throw new InvalidOperationException("Обслуживание не подтверждено: "+result.State+". "+before+" → "+after+".");
        File.Delete(resultPath);
        return $"{product.Name}: {before} → {after}; {result.State}. Версия клиента подтверждена; запуск игр не проверялся.";
    }
}
