using F5.Shared;

// Service dispatch: new workers only, local approved profile, fresh observation before and after.
static class LauncherClientUpdate {
    internal static bool WorkerReady(){
        try{
            var marker=Path.Combine(Operations.Root,"automation","launcher-workflow-ready.json");
            var at=InstallerProtocol.Read<DateTimeOffset>(marker);
            return at<=DateTimeOffset.UtcNow.AddSeconds(5)&&DateTimeOffset.UtcNow-at<=TimeSpan.FromSeconds(15)&&InteractiveInstall.IsReady();
        }catch{return false;}
    }
    static string Observe(LauncherWorkflow.Profile profile){
        var item=LauncherInventory.Collect(profile).Single(x=>x.Key==profile.Key);
        var local=LauncherWorkflow.VersionOf(profile);
        if(!LauncherLocation.Candidate(item)||local==null||item.Version!=local)throw new InvalidDataException("Однозначная установка лаунчера на C: и версия клиента не подтверждены.");
        return local;
    }
    internal static async Task<string> Run(Job job,Action<string> progress){
        if(job.Origin!="admin-api")throw new InvalidOperationException("Требуется явно подтверждённое задание администратора.");
        var product=LauncherWorkflow.FromKind(job.Kind)??throw new InvalidDataException("Unknown launcher");
        if(!WorkerReady())throw new InvalidOperationException("Новый FlaUI Worker не готов.");
        var (profile,digest)=LauncherWorkflow.ReadProfile(Operations.Root,product.Key);
        var before=Observe(profile);
        var resultPath=Path.Combine(Operations.Root,"automation",job.Id+".launcher-result.json");
        if(File.Exists(resultPath))throw new InvalidOperationException("Обнаружена прежняя запись результата. Повтор запрещён.");
        await InteractiveInstall.Run(job.Kind,job.Id,profile.PackageSha256.ToUpperInvariant(),progress,digest,before);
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
