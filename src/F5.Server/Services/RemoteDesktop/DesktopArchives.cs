using F5.Shared;
using System.Security.Cryptography;

sealed partial class DesktopLayouts {
    /// <summary>Разделяет архив папок и наборы кадров одного задания по фиксированным именам.</summary>
    string ArchivePath(string id,string? screen=null){
        if(!Guid.TryParseExact(id,"N",out _)||screen is not (null or "desktop" or "lock"))throw new InvalidDataException();
        return Path.Combine(database.ArchiveDirectory,screen==null?id+".bin":id+"."+screen+".bin");
    }
    bool ArchivePresent(DesktopFolderArchive archive)=>ArchivePresent(archive.Id,null,archive.Bytes);
    bool ArchivePresent(string id,string? screen,long bytes){
        try{
            var file=new FileInfo(ArchivePath(id,screen));
            return file.Exists&&file.Length==bytes&&!file.Attributes.HasFlag(FileAttributes.ReparsePoint)&&
                !File.GetAttributes(database.ArchiveDirectory).HasFlag(FileAttributes.ReparsePoint);
        }catch(IOException){return false;}catch(UnauthorizedAccessException){return false;}
    }
    bool SealArchive(DesktopFolderArchive archive){
        if(!ArchivePresent(archive))return false;
        try{
            using var file=File.OpenRead(ArchivePath(archive.Id));
            return Convert.ToHexString(SHA256.HashData(file)).Equals(archive.Sha256,StringComparison.OrdinalIgnoreCase);
        }catch(IOException){return false;}catch(UnauthorizedAccessException){return false;}
    }
    /// <summary>Допускает к записи профиля только полностью загруженные в текущем задании слайдшоу.</summary>
    bool SealSlides(string jobId,string screen,DesktopSlideshow? slides,byte[]? preview){
        if(slides==null)return true;
        if(slides.Id!=jobId||preview==null||!slides.Valid(screen)||!ArchivePresent(jobId,screen,slides.Bytes))return false;
        try{
            using var input=File.OpenRead(ArchivePath(jobId,screen));
            return slides.Verify(input,screen,preview,CancellationToken.None);
        }catch(IOException){return false;}catch(UnauthorizedAccessException){return false;}
    }

    /// <summary>Сохраняет файлы действующих профилей и всех ещё не завершённых заданий, включая старые версии.</summary>
    void PruneArchives(){
        try{
            if(!Directory.Exists(database.ArchiveDirectory)||File.GetAttributes(database.ArchiveDirectory).HasFlag(FileAttributes.ReparsePoint))return;
            var keep=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var p in profiles.Values){
                if(p.Archive!=null)keep.Add(ArchivePath(p.Archive.Id));
                if(p.SlideshowId is not {} id)continue;
                if(p.DesktopSlideCount>0)keep.Add(ArchivePath(id,"desktop"));
                if(p.LockSlideCount>0)keep.Add(ArchivePath(id,"lock"));
            }
            foreach(var job in jobs.Values.Where(e=>e.State is "queued" or "delivered")){
                var task=job.Task;
                if(task.IncludeFolders)keep.Add(ArchivePath(task.Id));
                if(task.Archive!=null)keep.Add(ArchivePath(task.Archive.Id));
                if(task.CaptureBackgrounds is "desktop" or "both")keep.Add(ArchivePath(task.Id,"desktop"));
                if(task.CaptureBackgrounds is "lock" or "both")keep.Add(ArchivePath(task.Id,"lock"));
                if(task.Background is {Slideshow:{} slides} bg)keep.Add(ArchivePath(slides.Id,bg.Target));
            }
            foreach(var path in Directory.EnumerateFiles(database.ArchiveDirectory,"*.bin")){
                var parts=Path.GetFileNameWithoutExtension(path).Split('.');
                if((parts.Length==1||parts.Length==2&&parts[1] is "desktop" or "lock")&&
                   Guid.TryParseExact(parts[0],"N",out _)&&!keep.Contains(path)&&
                   !File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))File.Delete(path);
            }
        }catch(IOException){}catch(UnauthorizedAccessException){}
    }
    async Task<IResult> ArchiveRequest(HttpContext c,string id,Func<HttpContext,string> bearer,bool upload){
        if(!store.Auth(id,bearer(c)))return Results.Unauthorized();
        var request=await ReadAdmin<DesktopArchiveChunk>(c,512*1024);
        return ArchiveChunk(id,request,upload);
    }
    IResult ArchiveChunk(string id,DesktopArchiveChunk? request,bool upload){
        long maxBytes=request?.Screen==null?DesktopFolderArchive.MaxBytes:DesktopSlideshow.MaxBytes;
        if(request==null||request.Screen is not (null or "desktop" or "lock")||
            !Guid.TryParseExact(request.JobId,"N",out _)||request.Offset<0||
            request.Offset>=maxBytes||request.Offset%DesktopFolderArchive.ChunkBytes!=0||
            (upload?request.Data is not {Length:>0 and <=DesktopFolderArchive.ChunkBytes}:request.Data!=null))
            return Results.BadRequest();
        lock(gate){
            if(!jobs.TryGetValue(request.JobId,out var e)||e.AgentId!=id||e.State!="delivered"||
                e.Task.ExpiresAt<=DateTimeOffset.UtcNow||store.ClubOf(id)!=e.Club)return Results.NotFound();
            try{
                if(upload){
                    if(request.Screen==null){
                        if(!e.Task.IncludeFolders||e.Task.Kind!="capture-content")return Results.Conflict();
                    }else if(e.Task.Kind is not ("capture" or "capture-content")||
                        e.Task.CaptureBackgrounds!="both"&&e.Task.CaptureBackgrounds!=request.Screen)return Results.Conflict();
                    var bytes=request.Data!;
                    var path=ArchivePath(e.Task.Id,request.Screen);
                    if(request.Offset==0){
                        if(Directory.CreateDirectory(database.ArchiveDirectory).Attributes.HasFlag(FileAttributes.ReparsePoint))return Results.Conflict();
                        PruneArchives();
                    }
                    if(File.GetAttributes(database.ArchiveDirectory).HasFlag(FileAttributes.ReparsePoint)||
                        File.Exists(path)&&File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))return Results.Conflict();
                    using var file=new FileStream(path,request.Offset==0?FileMode.CreateNew:FileMode.Open,FileAccess.Write,FileShare.None);
                    if(file.Length!=request.Offset||file.Length+bytes.Length>maxBytes)return Results.Conflict();
                    file.Position=request.Offset;
                    file.Write(bytes);
                    return Results.NoContent();
                }
                string archiveId;
                long length;
                if(request.Screen==null){
                    if(e.Task.Kind is not ("apply-content-exact" or "apply-content-exact-edited")||
                        e.Task.Archive is not {} archive)return Results.Conflict();
                    archiveId=archive.Id;
                    length=archive.Bytes;
                }else{
                    if(e.Task.Background is not {Slideshow:{} slides} bg||bg.Target!=request.Screen||
                       e.Task.Kind!="wallpaper-"+request.Screen)return Results.Conflict();
                    archiveId=slides.Id;
                    length=slides.Bytes;
                }
                if(request.Offset>=length||!ArchivePresent(archiveId,request.Screen,length))return Results.Conflict();
                using var input=File.OpenRead(ArchivePath(archiveId,request.Screen));
                input.Position=request.Offset;
                var data=new byte[(int)Math.Min(DesktopFolderArchive.ChunkBytes,length-request.Offset)];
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
        Expect(DeleteReference(new(source,saved.CapturedAt,true)),204);
        if(profiles.ContainsKey(source)||!ArchivePresent(archive))
            throw new Exception("Reference deletion must retain a queued immutable archive");
        Expect(Schedule(new([target],true,source,saved.CapturedAt,true,Exact:true)),404);
        if((Poll(target,true,true,true,true) as IValueHttpResult)?.Value is not DesktopTask {Archive:not null} apply)
            throw new Exception("Folder delivery missing");
        var read=new DesktopArchiveChunk(apply.Id,DesktopFolderArchive.ChunkBytes);
        Expect(ArchiveChunk(source,read,false),404);
        if((ArchiveChunk(target,read,false) as IValueHttpResult)?.Value is not DesktopArchiveChunk tail||!tail.Data!.SequenceEqual(data[^17..]))
            throw new Exception("Folder download");
        Expect(Complete(target,new(apply.Id,true,"Verified")),204);
        Expect(ArchiveChunk(target,read,false),404);
        if(ArchivePresent(archive))throw new Exception("Deleted reference archive was retained after its final job completed");
        if(!store.Exists(source)||!store.Exists(target)||jobs[apply.Id].State!="completed")
            throw new Exception("Reference deletion altered station registration or history");
        Console.WriteLine("PASS: desktop folders, per-station archive binding, chunks, revision edits and SHA-256");
    }
}
