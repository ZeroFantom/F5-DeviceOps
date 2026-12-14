using System.Runtime.InteropServices;
using F5.Shared;

namespace F5.AgentInternal;
internal static class DesktopContentTransfer {
    static string Desktop(){
        var root=Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        if(!DesktopShortcutRepair.Local(root)||!DesktopShortcutRepair.NoLinks(root))throw new DesktopReadError("Для копирования нужен локальный рабочий стол без перенаправлений. Можно снять только сетку.");
        return root;
    }
    static string Under(string root,string relative){
        if(!DesktopContentRules.Relative(relative))throw new InvalidDataException("Недопустимый путь рабочего стола.");
        var path=Path.GetFullPath(Path.Combine(root,relative.Replace('/',Path.DirectorySeparatorChar)));
        if(!path.StartsWith(Path.TrimEndingDirectorySeparator(root)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new IOException("Выход за рабочий стол.");
        return path;
    }
    static void ClearSession(){if(!DesktopShell.Idle())throw new DesktopReadError("ПК стал занят. Повторите после двух минут бездействия.");}
    static byte[] ReadStable(Func<Stream> open,long total,Action retry){
        for(int attempt=0;;attempt++){
            try{
                using var stream=open();
                var length=stream.Length;
                if(length>DesktopContentRules.MaxFile||total+length>DesktopContentRules.MaxBytes)
                    throw new DesktopReadError("Лимит полного эталона составляет 2 МиБ на файл и 4 МиБ суммарно. Уберите крупные файлы или выберите «Только сетка».");
                var bytes=new byte[(int)length];stream.ReadExactly(bytes);
                if(stream.ReadByte()!=-1)throw new DesktopReadError("Во время чтения файл изменился. Дождитесь окончания записи и повторите.");
                return bytes;
            }catch(IOException ex) when(attempt<2&&ex.HResult is unchecked((int)0x80070020) or unchecked((int)0x80070021)){
                retry();
            }
        }
    }
    internal static void CaptureSelfTest(){
        int calls=0,retries=0;
        Stream Open()=>++calls<3?throw new IOException("PRIVATE",unchecked((int)0x80070020)):new MemoryStream([1,2,3]);
        if(!ReadStable(Open,0,()=>retries++).SequenceEqual(new byte[]{1,2,3})||retries!=2)throw new Exception("Desktop retry");
        try{ReadStable(Open,DesktopContentRules.MaxBytes,()=>retries++);throw new Exception("Unbounded read");}catch(DesktopReadError){}
        try{ReadStable(()=>throw new IOException("PRIVATE",unchecked((int)0x80070021)),0,()=>retries++);throw new Exception("Locked file accepted");}
        catch(IOException ex) when(retries==4&&!DesktopRead.Describe(ex,true).Contains("PRIVATE")){}
    }
    static void Release(object? value){if(value!=null&&Marshal.IsComObject(value))Marshal.ReleaseComObject(value);}
    internal static (DesktopContent Content,int Skipped) Capture(){
        var root=Desktop();var entries=new List<DesktopContentEntry>();long total=0;int skipped=0;var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);var visited=0;var deadline=DateTime.UtcNow.AddSeconds(40);
        var shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell",true)!)!;
        try{
            void Walk(string dir,string prefix){
                foreach(var path in Directory.EnumerateFileSystemEntries(dir)){
                    ClearSession();
                    if(++visited>2000||DateTime.UtcNow>deadline)throw new DesktopReadError("Превышен лимит обхода папок. Уменьшите число файлов или снимите только сетку.");
                    var name=Path.GetFileName(path);var rel=prefix+name;
                    if(!DesktopContentRules.Relative(rel)||!DesktopShortcutRepair.NoLinks(path)){skipped++;continue;}
                    var attrs=File.GetAttributes(path);
                    if((attrs&(FileAttributes.Hidden|FileAttributes.System|FileAttributes.Offline))!=0){skipped++;continue;}
                    if(!seen.Add(rel)){
                        if(Directory.Exists(path)&&entries.Any(e=>e.Kind=="directory"&&e.Path.Equals(rel,StringComparison.OrdinalIgnoreCase)))Walk(path,rel+"/");
                        else skipped++;
                        continue;
                    }
                    if(entries.Count>=DesktopContentRules.MaxEntries)throw new DesktopReadError("В полном эталоне может быть до 500 объектов. Выберите «Только сетка» или уберите лишние файлы.");
                    if(Directory.Exists(path)){entries.Add(new(rel,"directory"));Walk(path,rel+"/");continue;}
                    if(name.EndsWith(".lnk",StringComparison.OrdinalIgnoreCase)){
                        object? item=null;
                        try{
                            dynamic link=item=((dynamic)shell).CreateShortcut(path);
                            var target=Environment.ExpandEnvironmentVariables((string)link.TargetPath);
                            var exe=Path.GetFileName(target);var parent=Path.GetFileName(Path.GetDirectoryName(target));
                            // Never replay command lines, remote paths or executable bytes.
                            if(!DesktopShortcutRepair.Local(target)||!DesktopContentRules.Segment(exe)||!exe.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)||!DesktopContentRules.Segment(parent)||!string.IsNullOrWhiteSpace((string)link.Arguments)){skipped++;continue;}
                            entries.Add(new(rel,"shortcut",Exe:exe,Parent:parent));
                        }catch{skipped++;}finally{Release(item);}
                        continue;
                    }
                    if(!DesktopContentRules.Ordinary(name)){skipped++;continue;}
                    var bytes=ReadStable(()=>{
                        if(!DesktopShortcutRepair.NoLinks(path))throw new DesktopReadError("Путь к файлу изменился или недоступен. Проверьте содержимое рабочего стола.");
                        return new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
                    },total,()=>{Thread.Sleep(160);ClearSession();});
                    total+=bytes.Length;entries.Add(new(rel,"file",bytes));
                }
            }
            Walk(root,"");
            var common=Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);
            if(DesktopShortcutRepair.Local(common)&&DesktopShortcutRepair.NoLinks(common)&&Directory.Exists(common))
                Walk(common,"");
            var content=new DesktopContent(entries.ToArray());
            if(!DesktopContentRules.Valid(content))throw new DesktopReadError("Содержимое рабочего стола не соответствует ограничениям эталона.");
            return(content,skipped);
        }finally{Release(shell);}
    }
    internal static int Rename(DesktopGrid grid,DesktopRename[] aliases){
        if(!DesktopLayout.ValidRenames(grid,aliases))throw new InvalidDataException("Список переименований отклонён.");
        var roots=new[]{Desktop(),Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory)}.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if(roots.Any(root=>!DesktopShortcutRepair.Local(root)||!DesktopShortcutRepair.NoLinks(root)))throw new IOException("Недоступен рабочий стол.");
        var files=roots.SelectMany(root=>Directory.EnumerateFileSystemEntries(root)).ToLookup(x=>Path.GetFileName(x),StringComparer.OrdinalIgnoreCase);
        var plan=new List<(string From,string To)>();
        foreach(var group in aliases.GroupBy(r=>r.To,StringComparer.OrdinalIgnoreCase)){
            var matches=group.SelectMany(r=>files[r.From]).Concat(files[group.Key]).ToArray();
            if(matches.Length>1)throw new IOException("Неоднозначное имя ярлыка.");
            if(matches.Length==0)continue;
            var old=matches[0];
            if(!DesktopShortcutRepair.NoLinks(old)||(File.GetAttributes(old)&(FileAttributes.Hidden|FileAttributes.System|FileAttributes.Offline|FileAttributes.Directory))!=0)
                throw new IOException("Нельзя переименовать этот объект.");
            if(!Path.GetFileName(old).Equals(group.Key,StringComparison.OrdinalIgnoreCase))
                plan.Add((old,Under(Path.GetDirectoryName(old)!,group.Key)));
        }
        var completed=new Stack<(string From,string To)>();
        try{
            foreach(var pair in plan){
                ClearSession();
                if(!DesktopShortcutRepair.NoLinks(pair.From))throw new IOException();
                File.Move(pair.From,pair.To,false);
                completed.Push(pair);
            }
            return completed.Count;
        }catch{
            foreach(var pair in completed)try{File.Move(pair.To,pair.From,false);}catch(IOException){}catch(UnauthorizedAccessException){}
            throw;
        }
    }
    internal static string Apply(DesktopContent content,string folder,string jobId){
        if(!DesktopContentRules.Valid(content))throw new InvalidDataException("Недопустимое содержимое рабочего стола.");
        var root=Desktop();var common=Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);
        if(!DesktopShortcutRepair.Local(common)||!DesktopShortcutRepair.NoLinks(common))throw new IOException("Общий рабочий стол недоступен.");
        var marker=Path.Combine(folder,"desktop-content-jobs",jobId+".json");Directory.CreateDirectory(Path.GetDirectoryName(marker)!);
        using(var f=new FileStream(marker,FileMode.CreateNew,FileAccess.Write,FileShare.None)){f.WriteByte(1);f.Flush(true);}
        int files=0,dirs=0,links=0,existing=0,unresolved=0;var blocked=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell",true)!)!;
        var cache=new Dictionary<(string,string),string?>();
        try{
            foreach(var e in content.Entries.OrderBy(e=>e.Path.Count(c=>c=='/')).ThenBy(e=>e.Path,StringComparer.OrdinalIgnoreCase)){
                ClearSession();
                var path=Under(root,e.Path);var other=Under(common,e.Path);
                if(blocked.Any(b=>e.Path.StartsWith(b+"/",StringComparison.OrdinalIgnoreCase))){existing++;continue;}
                var parent=Path.GetDirectoryName(path)!;
                if(!DesktopShortcutRepair.NoLinks(parent)){blocked.Add(e.Path);existing++;continue;}
                bool Exists(string p){try{_=File.GetAttributes(p);return true;}catch(FileNotFoundException){return false;}catch(DirectoryNotFoundException){return false;}}
                if(Exists(other)){blocked.Add(e.Path);existing++;continue;}
                if(Exists(path)){
                    if(e.Kind=="directory"&&Directory.Exists(path)&&DesktopShortcutRepair.NoLinks(path)){existing++;continue;}
                    blocked.Add(e.Path);existing++;continue;
                }
                if(e.Kind=="directory"){Directory.CreateDirectory(path);dirs++;continue;}
                if(e.Kind=="file"){
                    using var stream=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);stream.Write(e.Data!);stream.Flush(true);files++;continue;
                }
                var key=(e.Exe!,e.Parent!);if(!cache.TryGetValue(key,out var target))cache[key]=target=DesktopShortcutRepair.Resolve(key.Item1,key.Item2);
                if(target==null){unresolved++;continue;}
                ClearSession();if(!DesktopShortcutRepair.NoLinks(parent)||Exists(path)||Exists(other)){existing++;continue;}
                // Build in the Agent's private staging directory, then move without overwrite.
                var temp=Path.Combine(Path.GetDirectoryName(marker)!,Guid.NewGuid().ToString("N")+".lnk");object? item=null;
                try{
                    dynamic link=item=((dynamic)shell).CreateShortcut(temp);
                    link.TargetPath=target;link.WorkingDirectory=Path.GetDirectoryName(target);link.Save();
                    File.Move(temp,path,false);links++;
                }finally{Release(item);if(File.Exists(temp))File.Delete(temp);}
            }
        }finally{Release(shell);}
        return $"Создано файлов: {files}, папок: {dirs}, ярлыков: {links}; существующие сохранены: {existing}; цели ярлыков не подтверждены: {unresolved}.";
    }
}
