using F5.Shared;
// Steam uses the vendor bootstrapper with an administrator-recorded scenario only.
// A changed client manifest, not an installer exit alone, is required for success.
static class SteamUpdate {
    static long Current(){
        var item=LauncherInventory.Collect().Single(x=>x.Key=="steam");
        if(item.State!="installed"||item.Evidence!="Steam client manifest"||item.Version is not {Length:10}||!long.TryParse(item.Version,out var build))throw new InvalidOperationException("Steam: установленный клиент и его номер сборки не подтверждены. Используйте официальный источник вручную.");
        return build;
    }
    public static async Task<string> Run(string id,CentralClient central,Action<string> progress){
        var before=Current();InteractiveInstall.RequireReady();
        // If Steam is in use, do not stop it or start a competing installer.
        var running=System.Diagnostics.Process.GetProcessesByName("steam");
        try{if(running.Length>0)throw new InvalidOperationException("Steam запущен. Закройте его штатно перед обслуживанием.");}finally{foreach(var p in running)p.Dispose();}
        var dir=Path.Combine(Operations.Root,"packages",id);Directory.CreateDirectory(dir);
        try{
            var sha=await central.Download("update-steam",id,new Uri("https://cdn.fastly.steamstatic.com/client/installer/SteamSetup.exe"),Path.Combine(dir,"installer.exe"),progress);
            await central.FetchScenario("update-steam",id,sha,dir,progress);
            var local=Path.Combine(Operations.Root,"scenarios","update-steam-"+sha.ToUpperInvariant()+".json");
            if(!File.Exists(local)&&!File.Exists(Path.Combine(dir,"central-scenario.json")))throw new InvalidOperationException("Steam: нет утверждённого сценария для скачанного SHA-256. Установка не запускалась. SHA-256: "+sha);
            progress("Steam: проверка подписи и выполнение утверждённого сценария");
            var summary=await InteractiveInstall.Run("update-steam",id,sha,progress);
            progress("Steam: проверка номера сборки клиента");
            var after=Current();if(after<=before)throw new IOException($"Steam: {before} → {after}; обновление не подтверждено. "+summary);
            return $"Steam: {before} → {after}. "+summary;
        }finally{if(!InteractiveInstall.HasPending(id)){try{Directory.Delete(dir,true);}catch{}}}
    }
}
