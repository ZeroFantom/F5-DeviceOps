using System.Diagnostics;
using System.Text.Json;
using Microsoft.Win32;
using F5.Shared;

static class Operations {
    internal static readonly string Root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"F5-DeviceOps-Service");
    internal static async Task<JobResult> Run(Job j,CentralClient central,Action<string> progress,Func<Task<string>> refreshSoftware) {
        if(!MaintenanceJobs.Privileged(j.Kind)||!MaintenanceJobs.Valid(j.Kind,j.Color)||!Guid.TryParseExact(j.Id,"N",out _))return new("declined","Недопустимое или устаревшее задание.");
        if(File.Exists(Path.Combine(Root,"automation","studio.claim")))return new("declined","Выполняется запись сценария или требуется ручная проверка.");
        if(MaintenanceJobs.Restart(j.Kind))return await RestartOperation.Run(j,progress);
        var dir=Path.Combine(Root,"journal");Directory.CreateDirectory(dir);var f=Path.Combine(dir,j.Id+".json");
        if(File.Exists(f))return JsonSerializer.Deserialize<JobResult>(File.ReadAllText(f))??new("failed","Прерванное задание.");
        if(DateTimeOffset.UtcNow-j.Created>TimeSpan.FromMinutes(30)||j.Created>DateTimeOffset.UtcNow.AddMinutes(2))return new("declined","Срок начала задания истёк.");
        // Durable marker before side effects: never replay an interrupted installation.
        using(var stream=new FileStream(f,FileMode.CreateNew,FileAccess.Write,FileShare.None)){JsonSerializer.Serialize(stream,new JobResult("failed","Предыдущее выполнение прервано. Проверьте компьютер вручную."));stream.Flush(true);}
        JobResult result;
        try { var summary=j.Kind switch {
            "update-software-scan"=>await refreshSoftware(),
            "update-steam"=>await SteamUpdate.Run(j.Id,central,progress),
            "browser-normal"=>Browser(0),"browser-private"=>Browser(2),"browser-no-private"=>Browser(1),
            "update-ghub" or "update-nvidia-app" or "update-nvidia-driver" or "update-nvidia-check"=>await VendorUpdates.Run(j.Kind,j.Id,central,progress),
            _=>throw new InvalidOperationException("Unknown operation")};result=new("completed",summary); }
        catch(Exception e){result=new("failed",e.Message.Length>4000?e.Message[..4000]:e.Message);}
        File.WriteAllText(f+".tmp",JsonSerializer.Serialize(result));File.Move(f+".tmp",f,true);return result;
    }
    static string Browser(int mode){
        using var h=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64);
        var paths=new[]{(@"SOFTWARE\Policies\Google\Chrome","IncognitoModeAvailability"),(@"SOFTWARE\Policies\Microsoft\Edge","InPrivateModeAvailability")};
        var before=new List<(string Path,string Name,object? Value,RegistryValueKind Kind)>();
        try{
            foreach(var (path,name) in paths){using var k=h.CreateSubKey(path,true);var old=k.GetValue(name,null,RegistryValueOptions.DoNotExpandEnvironmentNames);before.Add((path,name,old,old==null?RegistryValueKind.DWord:k.GetValueKind(name)));k.SetValue(name,mode,RegistryValueKind.DWord);if(k.GetValue(name) is not int v||v!=mode)throw new IOException("Ошибка чтения после записи: "+path);}
        }catch(Exception e){var failures=new List<string>();foreach(var old in before){try{using var k=h.CreateSubKey(old.Path,true);if(old.Value==null)k.DeleteValue(old.Name,false);else k.SetValue(old.Name,old.Value,old.Kind);}catch(Exception r){failures.Add(r.Message);}}throw new IOException(e.Message+(failures.Count==0?"; прежние значения восстановлены.":"; ошибка отката: "+string.Join("; ",failures)));}
        return $"Chrome/Edge: политика {mode} записана и прочитана. Проверьте chrome://policy и edge://policy после обычного перезапуска браузеров. История, пароли и автозаполнение не изменялись.";
    }
}
