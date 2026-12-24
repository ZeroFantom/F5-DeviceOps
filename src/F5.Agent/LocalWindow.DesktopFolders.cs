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
            throw new DesktopReadError("Истёк срок передачи папок или изменился сеанс Windows.");
    }
    async Task<DesktopFolderArchive> UploadFolders(DesktopTask task,DesktopGrid grid,DesktopIcon[] folders,CancellationToken ct){
        var path=NewArchiveFile();
        try{
            var archive=DesktopFolderStage.Capture(task.Id,path,folders,ct);
            if(!archive.Valid(grid))throw new DesktopReadError("Проверьте имена и размер папок.");
            using var file=File.OpenRead(path);
            while(file.Position<archive.Bytes){
                ContinueTransfer(task,ct);
                var chunk=new DesktopArchiveChunk(task.Id,file.Position,
                    new byte[(int)Math.Min(DesktopFolderArchive.ChunkBytes,archive.Bytes-file.Position)]);
                await file.ReadExactlyAsync(chunk.Data!,ct);
                using var sent=await Send(HttpMethod.Post,"desktop/archive/upload",chunk);
                if(!sent.IsSuccessStatusCode)throw new DesktopReadError("Сервер отклонил часть архива. Предыдущий эталон сохранён.");
            }
            return archive;
        }finally{RemoveTemporary(path);}
    }
    async Task<DesktopFolderStage> DownloadFolders(DesktopTask task,DesktopFolderArchive archive,CancellationToken ct){
        var path=NewArchiveFile();
        try{
            using(var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                while(output.Position<archive.Bytes){
                    ContinueTransfer(task,ct);
                    var request=new DesktopArchiveChunk(task.Id,output.Position);
                    using var response=await Send(HttpMethod.Post,"desktop/archive/read",request);
                    if(!response.IsSuccessStatusCode||
                       await response.Content.ReadFromJsonAsync<DesktopArchiveChunk>(cancellationToken:ct) is not {Data:not null} chunk||
                       chunk.JobId!=task.Id||chunk.Offset!=output.Position||
                       chunk.Data.Length!=Math.Min(DesktopFolderArchive.ChunkBytes,archive.Bytes-output.Position))
                        throw new DesktopReadError("Не удалось получить архив папок. Рабочий стол не изменён.");
                    await output.WriteAsync(chunk.Data,ct);
                }
            }
            ContinueTransfer(task,ct);
            return DesktopFolderStage.Prepare(task.Id,folder,path,archive,ct);
        }finally{RemoveTemporary(path);}
    }
    async Task<string> ApplyReference(DesktopTask task){
        var ct=lifetime.Token;
        var archive=task.Archive;
        var stage=archive==null?null:await Task.Run(()=>DownloadFolders(task,archive,ct),ct);
        if(!RemoteReady||!DesktopShell.CommandReady())throw new DesktopReadError("Сеанс изменился. Рабочий стол не изменён.");
        var result=await DesktopContentTransfer.OnDesktopThread(()=>DesktopContentTransfer.Synchronize(task,folder,ct,stage));
        return archive==null?result:result+$" Папок · {archive.Folders.Length}. Файлов · {archive.FileCount}. Исключено из эталона · {archive.Excluded}.";
    }
}
