using System.Net.Http.Json;
using F5.Shared;

namespace F5.AgentInternal;
internal sealed partial class LocalWindow {
    string NewArchiveFile(){
        if(!DesktopShortcutRepair.NoLinks(folder))throw new DesktopReadError("Хранилище Agent недоступно.");
        return Path.Combine(folder,"desktop-"+Guid.NewGuid().ToString("N")+".zip");
    }
    static void RemoveTemporary(string path){
        try{if(DesktopShortcutRepair.NoLinks(path))File.Delete(path);}
        catch(IOException){}catch(UnauthorizedAccessException){}
    }
    static void ContinueTransfer(DesktopTask task,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        if(task.ExpiresAt<=DateTimeOffset.UtcNow||!DesktopShell.CommandReady())
            throw new DesktopReadError("Истёк срок передачи эталона или изменился сеанс Windows.");
    }
    async Task<DesktopFolderArchive> UploadFolders(DesktopTask task,DesktopGrid grid,DesktopIcon[] folders,CancellationToken ct){
        var path=NewArchiveFile();
        try{
            var archive=DesktopFolderStage.Capture(task.Id,path,folders,ct);
            if(!archive.Valid(grid))throw new DesktopReadError("Проверьте имена и размер папок.");
            using var file=File.OpenRead(path);
            await UploadDesktopStream(task,file,null,ct);
            return archive;
        }finally{RemoveTemporary(path);}
    }
    async Task<DesktopFolderStage> DownloadFolders(DesktopTask task,DesktopFolderArchive archive,CancellationToken ct){
        var path=NewArchiveFile();
        try{
            using(var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                await DownloadDesktopStream(task,output,archive.Bytes,null,ct);
            return DesktopFolderStage.Prepare(task.Id,folder,path,archive,ct);
        }finally{RemoveTemporary(path);}
    }
    async Task<DesktopTaskResult> ApplyReference(DesktopTask task){
        var ct=lifetime.Token;
        var archive=task.Archive;
        var stage=archive==null?null:await Task.Run(()=>DownloadFolders(task,archive,ct),ct);
        if(!RemoteReady||!DesktopShell.CommandReady())throw new DesktopReadError("Сеанс изменился. Рабочий стол не изменён.");
        var result=await DesktopContentTransfer.OnDesktopThread(()=>DesktopContentTransfer.Synchronize(task,folder,ct,stage));
        var summary=result.Summary;
        if(archive!=null)summary+=$" Папок · {archive.Folders.Length}. Файлов · {archive.FileCount}. Исключено из эталона · {archive.Excluded}.";
        return new(task.Id,true,summary,Partial:result.Partial);
    }
}
