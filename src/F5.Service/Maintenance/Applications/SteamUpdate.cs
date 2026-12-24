using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using F5.Shared;
// Steam uses the vendor bootstrapper with an administrator-recorded scenario only.
// A changed client manifest, not an installer exit alone, is required for success.
static class SteamUpdate {
    static (long Build,string Path) Current(){
        string? path=null;
        var item=LauncherInventory.Collect(resolved:(name,file)=>{if(name=="steam")path=file;}).Single(x=>x.Key=="steam");
        if(path==null||!LauncherLocation.Candidate(item)||item.Evidence!="Steam client manifest"||item.Version is not {Length:10}||!long.TryParse(item.Version,out var build))throw new InvalidOperationException("Не удалось определить единственную копию Steam на C: или D: и её версию. Используйте официальный источник вручную.");
        return (build,path);
    }
    static void RequireStopped(){
        foreach(var name in new[]{"steam","steamwebhelper","steamerrorreporter"}){
            var running=System.Diagnostics.Process.GetProcessesByName(name);
            try{if(running.Length>0)throw new InvalidOperationException("Steam или его пользовательский процесс запущен. Закройте клиент штатно перед обслуживанием.");}finally{foreach(var p in running)p.Dispose();}
        }
    }
    public static async Task<string> Run(string id,CentralClient central,Action<string> progress,CancellationToken cancel){
        var before=Current();InteractiveInstall.RequireReady();
        // If Steam is in use, do not stop it or start a competing installer.
        RequireStopped();
        var dir=Path.Combine(Operations.Root,"packages",id);Directory.CreateDirectory(dir);
        try{
            var sha=await central.Download(CommandId.UpdateSteam,id,new Uri("https://cdn.fastly.steamstatic.com/client/installer/SteamSetup.exe"),Path.Combine(dir,"installer.exe"),progress,cancel:cancel);
            await central.FetchScenario(CommandId.UpdateSteam,id,sha,dir,progress,cancel);
            var local=Path.Combine(Operations.Root,"scenarios","update-steam-"+sha.ToUpperInvariant()+".json");
            if(!File.Exists(local)&&!File.Exists(Path.Combine(dir,"central-scenario.json")))throw new InvalidOperationException("Steam: нет утверждённого сценария для скачанного SHA-256. Установка не запускалась. SHA-256: "+sha);
            // Downloading can take time: repeat the local observation immediately before the installer.
            RequireStopped();
            if(Current()!=before)throw new InvalidOperationException("Steam: сборка клиента изменилась во время подготовки. Повторное решение сотрудника обязательно.");
            progress("Steam: проверка подписи и выполнение утверждённого сценария");
            var summary=await InteractiveInstall.Run(CommandId.UpdateSteam,id,sha,progress,cancel:cancel);
            progress("Steam: проверка номера сборки клиента");
            var after=Current();
            if(after.Build<=before.Build||!after.Path.Equals(before.Path,StringComparison.OrdinalIgnoreCase))
                throw new IOException($"Steam: {before.Build} → {after.Build}. Проверьте версию и каталог клиента. "+summary);
            return $"Steam: {before.Build} → {after.Build}. "+summary;
        }finally{if(!InteractiveInstall.HasPending(id)){try{Directory.Delete(dir,true);}catch{}}}
    }
}
