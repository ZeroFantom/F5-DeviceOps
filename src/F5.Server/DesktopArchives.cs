using F5.Shared;
using System.Security.Cryptography;

sealed partial class DesktopLayouts {
    string ArchivePath(string id){
        if(!Guid.TryParseExact(id,"N",out _))throw new InvalidDataException();
        return Path.Combine(database.ArchiveDirectory,id+".bin");
    }
    bool ArchivePresent(DesktopFolderArchive archive){
        try{
            var file=new FileInfo(ArchivePath(archive.Id));
            return file.Exists&&file.Length==archive.Bytes&&!file.Attributes.HasFlag(FileAttributes.ReparsePoint);
        }catch(IOException){return false;}catch(UnauthorizedAccessException){return false;}
    }
    bool SealArchive(DesktopFolderArchive archive){
        if(!ArchivePresent(archive))return false;
        try{
            using var file=File.OpenRead(ArchivePath(archive.Id));
            return Convert.ToHexString(SHA256.HashData(file)).Equals(archive.Sha256,StringComparison.OrdinalIgnoreCase);
        }catch(IOException){return false;}catch(UnauthorizedAccessException){return false;}
    }
    void PruneArchives(){
        try{
            if(!Directory.Exists(database.ArchiveDirectory)||File.GetAttributes(database.ArchiveDirectory).HasFlag(FileAttributes.ReparsePoint))return;
            var keep=profiles.Values.Select(p=>p.Archive?.Id).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach(var job in jobs.Values.Where(e=>e.State is "queued" or "delivered")){
                if(job.Task.IncludeFolders)keep.Add(job.Task.Id);
                if(job.Task.Archive!=null)keep.Add(job.Task.Archive.Id);
            }
            foreach(var path in Directory.EnumerateFiles(database.ArchiveDirectory,"*.bin")){
                var key=Path.GetFileNameWithoutExtension(path);
                if(Guid.TryParseExact(key,"N",out _)&&!keep.Contains(key)&&!File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                    File.Delete(path);
            }
        }catch(IOException){}catch(UnauthorizedAccessException){}
    }
    async Task<IResult> ArchiveRequest(HttpContext c,string id,Func<HttpContext,string> bearer,bool upload){
        if(!store.Auth(id,bearer(c)))return Results.Unauthorized();
        var request=await ReadAdmin<DesktopArchiveChunk>(c,512*1024);
        return ArchiveChunk(id,request,upload);
    }
    IResult ArchiveChunk(string id,DesktopArchiveChunk? request,bool upload){
        if(request==null||!Guid.TryParseExact(request.JobId,"N",out _)||request.Offset<0||
            request.Offset>=DesktopFolderArchive.MaxBytes||request.Offset%DesktopFolderArchive.ChunkBytes!=0||
            (upload?request.Data is not {Length:>0 and <=DesktopFolderArchive.ChunkBytes}:request.Data!=null))
            return Results.BadRequest();
        lock(gate){
            if(!jobs.TryGetValue(request.JobId,out var e)||e.AgentId!=id||e.State!="delivered"||
                e.Task.ExpiresAt<=DateTimeOffset.UtcNow||store.ClubOf(id)!=e.Club)return Results.NotFound();
            try{
                if(upload){
                    if(!e.Task.IncludeFolders||e.Task.Kind!="capture-content")return Results.Conflict();
                    var bytes=request.Data!;
                    var path=ArchivePath(e.Task.Id);
                    if(request.Offset==0){
                        if(Directory.CreateDirectory(database.ArchiveDirectory).Attributes.HasFlag(FileAttributes.ReparsePoint))return Results.Conflict();
                        PruneArchives();
                    }
                    if(File.Exists(path)&&File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))return Results.Conflict();
                    using var file=new FileStream(path,request.Offset==0?FileMode.CreateNew:FileMode.Open,FileAccess.Write,FileShare.None);
                    if(file.Length!=request.Offset||file.Length+bytes.Length>DesktopFolderArchive.MaxBytes)return Results.Conflict();
                    file.Position=request.Offset;
                    file.Write(bytes);
                    return Results.NoContent();
                }
                if(e.Task.Kind is not ("apply-content-exact" or "apply-content-exact-edited")||e.Task.Archive is not {} archive||
                   request.Offset>=archive.Bytes||!ArchivePresent(archive))return Results.Conflict();
                using var input=File.OpenRead(ArchivePath(archive.Id));
                input.Position=request.Offset;
                var data=new byte[(int)Math.Min(DesktopFolderArchive.ChunkBytes,archive.Bytes-request.Offset)];
                input.ReadExactly(data);
                return Results.Ok(request with{Data=data});
            }catch(IOException){return Results.Conflict();}catch(UnauthorizedAccessException){return Results.Conflict();}
        }
    }
    void ArchiveSelfTest(string source,string target,DesktopGrid grid){
        static void Expect(IResult result,int status){
            if((result as IStatusCodeHttpResult)?.StatusCode!=status)throw new Exception("Desktop folder status expected "+status);
        }
        Expect(Capture(new(source,IncludeFolders:true)),400);
        Expect(Capture(new(source,true,true,IncludeFolders:true)),204);
        if((Poll(source,true,true,true,true) as IValueHttpResult)?.Value is not DesktopTask {IncludeFolders:true} capture)
            throw new Exception("Folder capture missing");
        byte[] data=new byte[DesktopFolderArchive.ChunkBytes+17];RandomNumberGenerator.Fill(data);
        var part=new DesktopArchiveChunk(capture.Id,0,data[..DesktopFolderArchive.ChunkBytes]);
        Expect(ArchiveChunk(target,part,true),404);
        Expect(ArchiveChunk(source,part with{Offset=-1},true),400);
        Expect(ArchiveChunk(source,part,true),204);
        Expect(ArchiveChunk(source,part with{Offset=DesktopFolderArchive.ChunkBytes,Data=data[^17..]},true),204);
        var archive=new DesktopFolderArchive(capture.Id,data.Length,Convert.ToHexString(SHA256.HashData(data)),2,0,[new("Tools",90,90)]);
        if(!archive.Valid(grid)||SealArchive(archive with{Sha256=new string('0',64)})||(archive with{Folders=[new("..",0,0)]}).Valid(grid))
            throw new Exception("Desktop archive validation");
        Expect(Complete(source,new(capture.Id,true,"Folders",grid,new([]),IncompleteGrid:false,Archive:archive)),204);
        Expect(ArchiveChunk(source,part,true),404);
        var saved=profiles[source];
        var moved=archive.Edit(grid,[new("Tools",20,300)]);
        if(moved.Folders[0].Y!=300||archive.Folders[0].Y==300)throw new Exception("Folder edit");
        Expect(Schedule(new([target],true,source,saved.CapturedAt,true,Exact:true)),204);
        if((Poll(target,true,true,true,true) as IValueHttpResult)?.Value is not DesktopTask {Archive:not null} apply)
            throw new Exception("Folder delivery missing");
        var read=new DesktopArchiveChunk(apply.Id,DesktopFolderArchive.ChunkBytes);
        Expect(ArchiveChunk(source,read,false),404);
        if((ArchiveChunk(target,read,false) as IValueHttpResult)?.Value is not DesktopArchiveChunk tail||!tail.Data!.SequenceEqual(data[^17..]))
            throw new Exception("Folder download");
        Expect(Complete(target,new(apply.Id,true,"Verified")),204);
        Expect(ArchiveChunk(target,read,false),404);
        Console.WriteLine("PASS: desktop folders, per-station archive binding, chunks, revision edits and SHA-256");
    }
}
