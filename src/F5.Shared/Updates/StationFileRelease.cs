using System.Diagnostics;
namespace F5.Shared;

// A stopped SCM entry alone doesn't guarantee that the old executable and DLLs can be replaced.
/// <summary>Контролирует освобождение исполняемых файлов перед обновлением установленной станции.</summary>
public static class StationFileRelease {
    /// <summary>Ожидает остановки компонентов и доступности файлов для замены в пределах заданного срока.</summary>
    public static Task WaitAsync(string serviceBin,string agent,string? updaterBin,Func<bool> stopped){
        var files=new List<string>();
        foreach(var (folder,name) in new[]{(serviceBin,"F5.Service"),(agent,"F5.Agent"),(updaterBin,"F5.Updater")}){
            if(folder==null)continue;
            foreach(var file in new[]{name+".exe",name+".dll","F5.Shared.dll"})files.Add(Path.Combine(folder,file));
        }
        return WaitAsync(files,stopped,TimeSpan.FromSeconds(10));
    }
    static async Task WaitAsync(IEnumerable<string> files,Func<bool> stopped,TimeSpan limit){
        var timer=Stopwatch.StartNew();
        while(true){
            if(!stopped())throw new InstallationFailure("Клиент F5 снова запущен. Замена файлов остановлена.");
            string? blocked=null;
            foreach(var file in files){
                try{
                    if((File.GetAttributes(file)&FileAttributes.ReparsePoint)!=0)
                        throw new InstallationFailure("Обнаружена ссылка вместо файла клиента F5.");
                    using var probe=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.None);
                }catch(FileNotFoundException){}catch(DirectoryNotFoundException){}
                catch(IOException e) when((e.HResult&65535) is 32 or 33){blocked=Path.GetFileName(file);break;}
            }
            if(blocked==null){
                if(!stopped())throw new InstallationFailure("Клиент F5 снова запущен. Замена файлов остановлена.");
                return;
            }
            if(timer.Elapsed>=limit)throw new InstallationFailure("Windows не освободила "+blocked+". Замена остановлена.");
            await Task.Delay(250);
        }
    }

    /// <summary>Проверяет ожидание освобождения файла и поведение при превышении тайм-аута.</summary>
    public static async Task SelfTestAsync(){
        var root=Directory.CreateTempSubdirectory("f5-station-lock-");
        try{
            var file=Path.Combine(root.FullName,"F5.Agent.dll");
            File.WriteAllText(file,"previous");
            await WaitAsync(root.FullName,root.FullName,null,()=>true);
            try{await WaitAsync([file],()=>false,TimeSpan.Zero);throw new Exception("Client restart overlooked");}
            catch(InstallationFailure){}
            int checks=0;
            try{await WaitAsync([file],()=>++checks==1,TimeSpan.Zero);throw new Exception("Client restart during file checks overlooked");}
            catch(InstallationFailure){}
            // Unix flock and Windows sharing violations have different error codes.
            if(OperatingSystem.IsWindows()){
                Task waiting;
                using(var held=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.None)){
                    try{await WaitAsync([file],()=>true,TimeSpan.Zero);throw new Exception("Busy file accepted");}
                    catch(InstallationFailure e) when(e.Message.Contains("F5.Agent.dll")){}
                    waiting=WaitAsync([file],()=>true,TimeSpan.FromSeconds(4));
                    if(waiting.IsCompleted)throw new Exception("Did not wait for locked file");
                }
                await waiting;
            }
            if(File.ReadAllText(file)!="previous")throw new Exception("File probe changed the installation");
            Console.WriteLine("PASS: station file release, restart detection and read-only file checks");
        }finally{root.Delete(true);}
    }
}
