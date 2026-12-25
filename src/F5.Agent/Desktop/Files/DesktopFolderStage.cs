using System.IO.Compression;
using System.Security.Cryptography;
using F5.Shared;

namespace F5.AgentInternal;

// Only the explicitly selected, unambiguous desktop folders participate.
// Ordinary files in nested folders, including EXEs, are transferred as data only.
// The agent never executes their contents or follows filesystem links.
internal sealed partial class DesktopFolderStage {
    static readonly StringComparer Names=StringComparer.OrdinalIgnoreCase;
    const FileAttributes Skip=FileAttributes.Hidden|FileAttributes.System|FileAttributes.ReparsePoint|FileAttributes.Device;
    const int Depth=48;
    static string[] Desktops()=>new[]{Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
        Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory)}.Distinct(Names).ToArray();
    /// <summary>Возвращает только фиксированную причину отказа, без локальных путей и содержимого архива.</summary>
    static void Require(bool ok,string? reason=null){
        if(!ok)throw new DesktopReadError(reason??"Проверка состава папок не пройдена. Обновите эталон и проверьте доступ к папкам.");
    }
    static void DirectoryOk(string path)=>Require(DesktopShortcutRepair.NoLinks(path)&&Directory.Exists(path),"Нет доступа к папке или папка перенаправлена. Проверьте личный и общий рабочие столы.");
    static bool Segment(string key)=>DesktopContentRules.Segment(key)&&key==key.Trim()&&
        !key.Any(c=>char.GetUnicodeCategory(c)==System.Globalization.UnicodeCategory.Format)&&
        !System.Text.RegularExpressions.Regex.IsMatch(key,@"\A(?:CONIN\$|CONOUT\$|CON|PRN|AUX|NUL|COM[0-9¹²³]|LPT[0-9¹²³]) *(?:\.|\z)",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase|System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    static bool Reserved(string key)=>key.Equals("enrollment.json",StringComparison.OrdinalIgnoreCase)||
        key.StartsWith("F5-enrollment",StringComparison.OrdinalIgnoreCase)||
        key.StartsWith("F5-Club-Updater",StringComparison.OrdinalIgnoreCase)&&key.EndsWith(".zip",StringComparison.OrdinalIgnoreCase);
    static void CheckFolders(DesktopIcon[] folders){
        Require(folders.Length<=500&&folders.All(f=>f!=null&&DesktopFolderArchive.FolderName(f.Key)&&Segment(f.Key)&&
            !Reserved(f.Key)&&!f.Customized&&f.OriginalTarget==null&&f.OriginalIconPng==null)&&
            folders.Select(f=>f.Key).Distinct(Names).Count()==folders.Length);
    }
    static string? Find(string[] roots,string key){
        string? match=null;
        foreach(var root in roots){
            DirectoryOk(root);
            foreach(var path in Directory.EnumerateFileSystemEntries(root)){
                if(!Names.Equals(Path.GetFileName(path),key))continue;
                Require(match==null,"Папка эталона есть и на личном, и на общем рабочем столе. Оставьте одну копию.");
                var flags=File.GetAttributes(path);
                Require((flags&FileAttributes.Directory)!=0,"Вместо папки эталона на рабочем столе найден одноимённый файл.");
                Require((flags&Skip)==0,"Папка назначения скрыта, системная или является ссылкой. Перенос отменён.");
                DirectoryOk(path);
                match=path;
            }
        }
        return match;
    }
    static string Subdirectory(string parent,string key,bool fresh){
        DirectoryOk(parent);
        Require(Segment(key));
        var path=Path.Combine(parent,key);
        if(fresh)Require(!Directory.Exists(path)&&!File.Exists(path),"Резерв или файл уже существует. Проверьте прошлое задание и запустите новое.");
        Directory.CreateDirectory(path);
        DirectoryOk(path);
        return path;
    }
    static string Digest(Stream source,CancellationToken token,Stream? destination=null,long? expected=null){
        using var sha=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer=new byte[81920];
        long length=0;
        while(true){
            token.ThrowIfCancellationRequested();
            var read=source.Read(buffer);
            if(read==0)break;
            length+=read;
            Require(length<=(expected??DesktopFolderArchive.MaxBytes));
            sha.AppendData(buffer,0,read);
            destination?.Write(buffer,0,read);
        }
        Require(expected==null||length==expected);
        return Convert.ToHexString(sha.GetHashAndReset());
    }
    // Check the central directory even when the ZIP was renamed. Unknown or
    // invalid ZIPs fail closed. Never unpack nested archives into a user directory.
    static bool ZipHeader(Stream stream){
        Span<byte> header=stackalloc byte[4];
        if(stream.ReadAtLeast(header,4,throwOnEndOfStream:false)!=4)return false;
        return header is [(byte)'P',(byte)'K',3,4] or [(byte)'P',(byte)'K',5,6] or
            [(byte)'P',(byte)'K',7,8] or [(byte)'P',(byte)'K',6,6];
    }
    static bool ProtectedZip(Stream source,string name,CancellationToken token){
        long remaining=32L*1024*1024;
        int entries=DesktopFolderArchive.MaxEntries;
        return ProtectedZip(source,name,token,0,ref remaining,ref entries);
    }
    static bool ProtectedZip(Stream source,string name,CancellationToken token,int depth,ref long remaining,ref int entries){
        if(Reserved(name))return true;
        try{
            var tail=new byte[(int)Math.Min(source.Length,65557)];
            source.Position=source.Length-tail.Length;
            source.ReadExactly(tail);
            source.Position=0;
            if(!name.EndsWith(".zip",StringComparison.OrdinalIgnoreCase)&&
               tail.AsSpan().IndexOf("PK\u0005\u0006"u8)<0&&!ZipHeader(source))return false;
            source.Position=0;
            using var zip=new ZipArchive(source,ZipArchiveMode.Read,leaveOpen:true);
            if(zip.Entries.Count>entries)return true;
            entries-=zip.Entries.Count;
            foreach(var entry in zip.Entries){
                token.ThrowIfCancellationRequested();
                var key=entry.FullName.Replace('\\','/').Split('/').Last().Trim(' ','.');
                if(Reserved(key))return true;
                // A backup can itself contain a renamed club bundle. Inspect
                // nested ZIPs in a bounded buffer and decline unverifiable ones.
                // A member's extension is not authoritative. Read only the
                // signature before reserving space for a nested archive.
                using(var peek=entry.Open()){
                    if(!ZipHeader(peek)&&!key.EndsWith(".zip",StringComparison.OrdinalIgnoreCase))continue;
                }
                if(depth>=4||entry.Length<0||entry.Length>remaining)return true;
                remaining-=entry.Length;
                using var child=entry.Open();
                using var copy=new MemoryStream((int)entry.Length);
                Digest(child,token,copy,entry.Length);
                copy.Position=0;
                if(ProtectedZip(copy,key,token,depth+1,ref remaining,ref entries))return true;
            }
            return false;
        }catch(Exception e)when(e is IOException or InvalidDataException or NotSupportedException or ArgumentException){
            return true;
        }finally{source.Position=0;}
    }

    internal static DesktopFolderArchive Capture(string id,string zipPath,DesktopIcon[] folders,CancellationToken token)=>
        CaptureAt(id,zipPath,folders,Desktops(),token);

    static DesktopFolderArchive CaptureAt(string id,string zipPath,DesktopIcon[] folders,string[] roots,CancellationToken token){
        Require(Guid.TryParseExact(id,"N",out _));
        CheckFolders(folders);
        var paths=folders.Select(f=>Find(roots,f.Key)??throw new InvalidDataException("Папка не найдена на рабочем столе.")).ToArray();
        DirectoryOk(Path.GetDirectoryName(zipPath)!);
        Require(!roots.Any(root=>Within(zipPath,root)));
        token.ThrowIfCancellationRequested();
        using var output=new FileStream(zipPath,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None);
        int visited=0,files=0,excluded=0;
        long total=0;
        var all=new HashSet<string>(Names);
        void Add(ZipArchive zip,string path,string relative,int level){
            token.ThrowIfCancellationRequested();
            Require(++visited<=DesktopFolderArchive.MaxEntries&&level<=Depth&&all.Add(relative));
            var key=Path.GetFileName(path);
            var attrs=File.GetAttributes(path);
            if((attrs&Skip)!=0||!Segment(key)||Reserved(key)){Require(level>1);excluded++;return;}
            Require(DesktopShortcutRepair.NoLinks(path));
            if((attrs&FileAttributes.Directory)!=0){
                zip.CreateEntry(relative+"/").ExternalAttributes=(int)FileAttributes.Directory;
                foreach(var child in Directory.EnumerateFileSystemEntries(path))
                    Add(zip,child,relative+"/"+Path.GetFileName(child),level+1);
                return;
            }
            using var source=File.OpenRead(path);
            if(ProtectedZip(source,key,token)){excluded++;return;}
            Require(source.Length<=DesktopFolderArchive.MaxBytes-total);
            total+=source.Length;
            var entry=zip.CreateEntry(relative,CompressionLevel.Fastest);
            entry.ExternalAttributes=(int)FileAttributes.Normal;
            using var data=entry.Open();
            Digest(source,token,data,source.Length);
            files++;
        }
        using(var zip=new ZipArchive(output,ZipArchiveMode.Create,leaveOpen:true)){
            for(int i=0;i<folders.Length;i++)Add(zip,paths[i],folders[i].Key,1);
        }
        output.Flush(true);
        Require(output.Length is >0 and <=DesktopFolderArchive.MaxBytes);
        output.Position=0;
        return new(id,output.Length,Digest(output,token),files,excluded,folders);
    }

    static bool Within(string file,string root)=>Names.Equals(file,root)||
        file.StartsWith(Path.TrimEndingDirectorySeparator(root)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);

    sealed record Plan(string Key,string Destination,string Stage,string Backup,
        Dictionary<string,string> Expected,Dictionary<string,string>? Original);
    readonly List<Plan> plans=[];
    readonly Stack<(string From,string To,Dictionary<string,string> Contents)> undo=[];
    readonly CancellationToken token;
    readonly string[] roots;
    bool started;
    DesktopFolderStage(string[] roots,CancellationToken token){this.roots=roots;this.token=token;}

    internal static DesktopFolderStage Prepare(string jobId,string folder,string zipPath,DesktopFolderArchive archive,CancellationToken token)=>
        PrepareAt(jobId,folder,zipPath,archive,Desktops(),token);

    static DesktopFolderStage PrepareAt(string jobId,string folder,string zipPath,DesktopFolderArchive archive,string[] roots,CancellationToken token){
        token.ThrowIfCancellationRequested();
        Require(Guid.TryParseExact(jobId,"N",out _)&&archive.Valid(new DesktopGrid(32768,32768,76,100,[])));
        CheckFolders(archive.Folders);
        DirectoryOk(folder);
        foreach(var root in roots){DirectoryOk(root);Require(!Within(folder,root));}
        Require(DesktopShortcutRepair.NoLinks(zipPath));
        using var input=File.OpenRead(zipPath);
        Require(input.Length==archive.Bytes,"Размер архива папок не совпадает. Повторите передачу эталона.");
        Require(Names.Equals(Digest(input,token),archive.Sha256),"Контрольная сумма архива папок не совпадает. Повторите передачу эталона.");
        input.Position=0;
        using var zip=new ZipArchive(input,ZipArchiveMode.Read,leaveOpen:true);
        Require(zip.Entries.Count<=DesktopFolderArchive.MaxEntries);
        var store=Subdirectory(Subdirectory(folder,"desktop-folders",false),jobId,true);
        var stage=Subdirectory(store,"stage",true);
        var backup=Subdirectory(store,"backup",true);
        var result=new DesktopFolderStage(roots,token);
        var expected=archive.Folders.ToDictionary(f=>f.Key,_=>new Dictionary<string,string>(StringComparer.Ordinal),StringComparer.Ordinal);
        var all=new HashSet<string>(Names);
        var dirs=new HashSet<string>(StringComparer.Ordinal);
        long bytes=0;
        int files=0;
        foreach(var entry in zip.Entries){
            token.ThrowIfCancellationRequested();
            bool directory=entry.FullName.EndsWith('/');
            var relative=directory?entry.FullName[..^1]:entry.FullName;
            var parts=relative.Split('/');
            var kind=(entry.ExternalAttributes>>16)&0xf000;
            var attrs=(FileAttributes)(entry.ExternalAttributes&0xffff);
            Require(parts.Length<=Depth&&parts.All(s=>Segment(s)&&!Reserved(s))&&expected.ContainsKey(parts[0])&&
                all.Add(relative)&&(directory||parts.Length>1)&&(attrs&Skip)==0&&
                (directory||(attrs&FileAttributes.Directory)==0)&&(kind==0||kind==(directory?0x4000:0x8000)));
            var parent=parts.Length==1?"":relative[..relative.LastIndexOf('/')];
            Require(parent==""||dirs.Contains(parent));
            var root=parent==""?stage:Path.Combine(stage,parent.Replace('/',Path.DirectorySeparatorChar));
            DirectoryOk(root);
            var manifest=expected[parts[0]];
            if(directory){
                Require(entry.Length==0);
                Subdirectory(root,parts[^1],true);
                dirs.Add(relative);
                if(parts.Length>1)manifest.Add(relative[(parts[0].Length+1)..],"");
            }else{
                Require(entry.Length>=0&&entry.Length<=DesktopFolderArchive.MaxBytes-bytes);
                bytes+=entry.Length;
                string path=Path.Combine(root,parts[^1]);
                using var file=new FileStream(path,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None);
                using var data=entry.Open();
                var digest=Digest(data,token,file,entry.Length);
                file.Flush(true);
                Require(!ProtectedZip(file,parts[^1],token),"Вложенный архив содержит служебные данные или не прошёл проверку.");
                manifest.Add(relative[(parts[0].Length+1)..],digest);
                files++;
            }
        }
        Require(files==archive.FileCount&&expected.Keys.All(dirs.Contains));
        foreach(var (key,manifest) in expected){
            var original=Find(roots,key);
            var destination=original??Path.Combine(roots[0],key);
            Require(Names.Equals(Path.GetPathRoot(destination),Path.GetPathRoot(stage)),"Папка назначения и резерв агента на разных дисках. Для безопасного отката нужен один том.");
            var staged=Path.Combine(stage,key);
            result.plans.Add(new(key,destination,staged,Path.Combine(backup,key),manifest,
                original==null?null:Snapshot(original,token)));
        }
        return result;
    }
    static Dictionary<string,string> Snapshot(string root,CancellationToken token){
        DirectoryOk(root);
        var snapshot=new Dictionary<string,string>(StringComparer.Ordinal);
        long total=0;
        void Walk(string path,string prefix,int depth){
            Require(depth<=Depth);
            DirectoryOk(path);
            foreach(var file in Directory.EnumerateFileSystemEntries(path)){
                token.ThrowIfCancellationRequested();
                Require(snapshot.Count<DesktopFolderArchive.MaxEntries&&DesktopShortcutRepair.NoLinks(file));
                var key=prefix+Path.GetFileName(file);
                var attrs=File.GetAttributes(file);
                Require((attrs&(FileAttributes.ReparsePoint|FileAttributes.Device))==0);
                if((attrs&FileAttributes.Directory)!=0){
                    snapshot.Add(key,"");
                    Walk(file,key+"/",depth+1);
                }else{
                    using var stream=File.OpenRead(file);
                    Require(stream.Length<=DesktopFolderArchive.MaxBytes-total,"Папка на ПК превышает 1 ГиБ. Не удалось подготовить локальный резерв.");
                    total+=stream.Length;
                    snapshot.Add(key,Digest(stream,token,null,stream.Length));
                }
            }
        }
        Walk(root,"",1);
        return snapshot;
    }
    static void Match(string path,Dictionary<string,string> expected,CancellationToken token){
        var observed=Snapshot(path,token);
        Require(observed.Count==expected.Count&&observed.All(p=>expected.TryGetValue(p.Key,out var hash)&&hash==p.Value),"Состав папки изменился во время синхронизации. Проверьте открытые файлы.");
    }
    void Move(string from,string to,Dictionary<string,string> contents){
        Match(from,contents,token);
        DirectoryOk(Path.GetDirectoryName(to)!);
        token.ThrowIfCancellationRequested();
        Directory.Move(from,to);
        undo.Push((to,from,contents));
    }
    internal void Commit(){
        Require(!started);
        started=true;
        try{
            foreach(var p in plans){
                token.ThrowIfCancellationRequested();
                Require(Names.Equals(Find(roots,p.Key),p.Original==null?null:p.Destination));
                // Keep the entire original tree, including local-only tickets, in
                // the station backup. Never merge excluded files into the payload.
                if(p.Original!=null)Move(p.Destination,p.Backup,p.Original);
                Move(p.Stage,p.Destination,p.Expected);
            }
        }catch{Undo();throw;}
    }
    internal void Verify(){
        Require(started);
        foreach(var p in plans){
            token.ThrowIfCancellationRequested();
            Require(Names.Equals(Find(roots,p.Key),p.Destination));
            Match(p.Destination,p.Expected,token);
            if(p.Original!=null)Match(p.Backup,p.Original,token);
        }
    }
    internal bool Undo(){
        // A cancelled operation must still be able to undo its own moves. Never
        // overwrite a new folder or move a folder edited after the operation.
        var pending=new Stack<(string From,string To,Dictionary<string,string> Contents)>();
        while(undo.TryPop(out var move)){
            try{
                Match(move.From,move.Contents,CancellationToken.None);
                DirectoryOk(Path.GetDirectoryName(move.To)!);
                Directory.Move(move.From,move.To);
            }catch(Exception e) when(e is not OutOfMemoryException){pending.Push(move);}
        }
        while(pending.TryPop(out var item))undo.Push(item);
        return undo.Count==0;
    }
}
