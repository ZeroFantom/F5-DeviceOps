using System.Runtime.InteropServices;
using F5.Shared;

namespace F5.AgentInternal;
internal static partial class DesktopContentTransfer {
    static string Desktop(){
        var root=Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        if(!DesktopShortcutRepair.Local(root)||!DesktopShortcutRepair.NoLinks(root))throw new DesktopReadError("Нужен локальный рабочий стол без перенаправлений.");
        return root;
    }
    static string Under(string root,string relative){
        if(!DesktopLayout.Shortcut(relative))throw new InvalidDataException("Недопустимый путь рабочего стола.");
        var path=Path.GetFullPath(Path.Combine(root,relative.Replace('/',Path.DirectorySeparatorChar)));
        if(!path.StartsWith(Path.TrimEndingDirectorySeparator(root)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new IOException("Выход за рабочий стол.");
        return path;
    }
    static void ClearSession(){if(!DesktopShell.CommandReady())throw new DesktopReadError("ПК стал занят. Повторите на доступном рабочем столе.");}
    internal static int Rename(DesktopGrid grid,DesktopRename[] aliases){
        if(!DesktopLayout.ValidRenames(grid,aliases))throw new InvalidDataException("Список переименований отклонён.");
        var roots=new[]{Desktop(),Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory)}.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if(roots.Any(root=>!DesktopShortcutRepair.Local(root)||!DesktopShortcutRepair.NoLinks(root)))throw new IOException("Недоступен рабочий стол.");
        var files=aliases.SelectMany(a=>new[]{a.From,a.To}).Distinct(StringComparer.OrdinalIgnoreCase)
            .SelectMany(key=>roots.Select(root=>Under(root,key))).Where(File.Exists)
            .ToLookup(x=>Path.GetFileName(x),StringComparer.OrdinalIgnoreCase);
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
    static object Shell()=>Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell",true)!)!;
    static void Release(object? value){if(value!=null&&Marshal.IsComObject(value))Marshal.ReleaseComObject(value);}
    static bool Safe(string path)=>DesktopShortcutRepair.Local(path)&&DesktopShortcutRepair.NoLinks(path)&&
        (File.GetAttributes(path)&(FileAttributes.Hidden|FileAttributes.System|FileAttributes.Offline|FileAttributes.Directory))==0;
    static string? LocalLink(string key){
        var matches=new[]{Desktop(),Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory)}
            .Where(d=>!string.IsNullOrEmpty(d)&&DesktopShortcutRepair.Local(d)&&DesktopShortcutRepair.NoLinks(d))
            .Select(d=>Under(d,key)).Distinct(StringComparer.OrdinalIgnoreCase).Where(File.Exists).ToArray();
        if(matches.Length==0)return null;
        if(matches.Length!=1||!Safe(matches[0])||new FileInfo(matches[0]).Length>1024*1024)
            throw new DesktopReadError("Неоднозначный или недоступный ярлык.");
        return matches[0];
    }
    static (string? Target,string? Location) UrlFields(string[] lines){
        string? Value(string key){
            var matches=lines.Where(l=>l.StartsWith(key+"=",StringComparison.OrdinalIgnoreCase)).ToArray();
            return matches.Length==1?matches[0][(key.Length+1)..].Trim():null;
        }
        var target=Value("URL");
        var file=Value("IconFile");
        int.TryParse(Value("IconIndex"),out var index);
        // Even a web shortcut can have a local icon. Never send its address unless it's a Steam game.
        return (DesktopAppearance.ValidTarget("game.url",target)?target:null,file==null?null:file+","+index);
    }
    static (string? Target,string? Location) ReadUrl(string path)=>
        new FileInfo(path).Length<=16384?UrlFields(File.ReadAllLines(path)):default;
    static T Retry<T>(Func<T> read,Action delay){
        for(int attempt=0;;attempt++){
            try{return read();}
            catch(Exception e)when(attempt<2&&e.HResult is unchecked((int)0x80070020) or unchecked((int)0x80070021)){delay();}
        }
    }
    internal static void CaptureSelfTest(){
        IconCandidateSelfTest();
        int calls=0;
        if(Retry(()=>++calls<3?throw new IOException("PRIVATE",unchecked((int)0x80070020)):calls,()=>{})!=3)
            throw new Exception("Desktop retry");
        if(DesktopLayout.Shortcut("photo.jpg")||DesktopLayout.Shortcut(@"folder\game.lnk")||
            !DesktopLayout.Shortcut("game.lnk")||!DesktopLayout.Shortcut("game.URL"))
            throw new Exception("Desktop shortcut scope");
        var web=UrlFields(["URL=https://example.com","IconFile=\"D:\\Games\\Example, Inc\\game.exe\"","IconIndex=-42"]);
        if(web.Target!=null||IconSource(web.Location)!=(@"D:\Games\Example, Inc\game.exe",-42)||
           UrlFields(["URL=steam://rungameid/730"]).Target!="steam://rungameid/730"||
           UrlFields(["URL=steam://rungameid/730","URL=steam://rungameid/730"]).Target!=null)
            throw new Exception("Shortcut icon and URL separation");
        if(OperatingSystem.IsWindows()){
            var exe=Environment.ProcessPath!;
            if(!DesktopAppearance.ValidIcon(ReadIcon(",0",exe))||
               !DesktopAppearance.ValidIcon(ReadIcon(@"C:\missing-f5-icon-62b2f6d2.ico,0",exe))||
               ReadIcon(@"\\server\icon.ico",null)!=null)throw new Exception("Local shortcut icon fallback");
            IconNativeSelfTest();
        }
    }
    // Inputs are the top-level shortcut names supplied by Explorer. Never enumerate subdirectories.
    internal static (DesktopGrid Grid,DesktopContent Links) Capture(DesktopGrid grid,bool allowEmpty=false){
        int available=1024*1024;
        var entries=new List<DesktopContentEntry>();
        var icons=new List<DesktopIcon>();
        object? shell=null;
        try{
            foreach(var icon in grid.Icons){
                if(!DesktopLayout.Shortcut(icon.Key))continue;
                string? path;
                try{path=LocalLink(icon.Key);}catch(Exception e)when(e is IOException or UnauthorizedAccessException){continue;}
                if(path==null)continue;
                string? target=null,location=null,iconFallback=null,knownIcon=null;
                bool recipeWrapper=false;
                byte[]? png=null;
                try{
                    Retry(()=>{
                        if(!Safe(path))throw new DesktopReadError("Ярлык недоступен.");
                        if(path.EndsWith(".url",StringComparison.OrdinalIgnoreCase)){
                            (target,location)=ReadUrl(path);
                        }else{
                            shell??=Shell();
                            object item=((dynamic)shell).CreateShortcut(path);
                            try{
                                dynamic link=item;
                                try{location=link.IconLocation;}catch(COMException){location=null;}
                                string full=Environment.ExpandEnvironmentVariables((string?)link.TargetPath??"").Trim().Trim('"');
                                iconFallback=full;
                                string? args=link.Arguments;
                                var recipe=DesktopLocalLaunch.Recognize(full,args,Environment.SystemDirectory,DiscordInstallation.Root);
                                if(recipe!=null){
                                    entries.Add(new(icon.Key,"shortcut",Recipe:recipe));
                                    recipeWrapper=!string.IsNullOrWhiteSpace(args);
                                    knownIcon=DesktopLocalLaunch.IconSource(recipe);
                                }else if(DesktopAppearance.ValidTarget(icon.Key,full)&&DesktopShortcutRepair.Local(full)&&string.IsNullOrWhiteSpace(args)){
                                    target=full;
                                    entries.Add(new(icon.Key,"shortcut",Exe:Path.GetFileName(full),Parent:Path.GetFileName(Path.GetDirectoryName(full))));
                                }
                            }finally{Release(item);}
                        }
                        return true;
                    },()=>{Thread.Sleep(160);ClearSession();});
                }catch(Exception e)when(e is IOException or UnauthorizedAccessException or ExternalException or ArgumentException){ }
                // An EXE with arguments is still a valid *icon* source, never a transferable command.
                if(available>0){
                    var image=ReadIcon(location,iconFallback,knownIcon,recipeWrapper)??CachedShellIcon(path)??ReadIcon(null,ControlIcon(icon.Key));
                    if(image!=null&&image.Length<=available){png=image;available-=image.Length;}
                }
                icons.Add(icon with{OriginalTarget=target,OriginalIconPng=png});
            }
            if(icons.Count==0&&!allowEmpty)throw new DesktopReadError("Не нашлось доступных ярлыков .lnk или .url. Проверьте показ значков в Проводнике.");
            return(grid with{Icons=icons.ToArray(),Programs=DesktopPrograms.Collect()},new(entries.ToArray()));
        }finally{Release(shell);}
    }
    static bool UsableTarget(string key,string target)=>DesktopAppearance.ValidTarget(key,target)&&
        (key.EndsWith(".url",StringComparison.OrdinalIgnoreCase)||DesktopShortcutRepair.Local(target)&&
        string.Equals(Path.GetFullPath(target),target,StringComparison.OrdinalIgnoreCase)&&DesktopShortcutRepair.NoLinks(target)&&File.Exists(target));

    /// <summary>Добавляет недостающие ярлыки и применяет правки, не перемещая остальные объекты в резерв.</summary>
    internal static DesktopTransferResult Apply(DesktopTask job,string folder){
        var grid=job.Grid!;
        if(job.AlignToGrid.HasValue||!DesktopLayout.ShortcutsOnly(grid)||job.Content!=null&&!DesktopContentRules.Valid(job.Content))throw new InvalidDataException();
        int created=0,changed=0;
        var skipped=new List<string>();
        var root=Desktop();
        var stage=Path.Combine(folder,"desktop-content-jobs",job.Id);
        if(Directory.Exists(stage))throw new DesktopReadError("Эта операция уже выполнялась. Проверьте состояние ярлыков.");
        Directory.CreateDirectory(stage);
        var links=job.Content?.Entries.ToDictionary(e=>e.Path,StringComparer.OrdinalIgnoreCase);
        var cache=new Dictionary<(string,string),string?>();
        var deadline=DateTime.UtcNow.AddSeconds(50);
        object? shell=null;
        try{
            foreach(var icon in grid.Icons){
                ClearSession();
                if(DateTime.UtcNow>=deadline)throw new DesktopReadError("Проверка целей заняла больше 50 секунд. Проверьте позиции ярлыков.");
                var key=icon.Key;
                var file=LocalLink(key);
                if(file==null&&links==null||file!=null&&!icon.Customized)continue;
                var url=key.EndsWith(".url",StringComparison.OrdinalIgnoreCase);
                var target=icon.Target;
                DesktopLocalLaunch? launch=null;
                var entry=links?.GetValueOrDefault(key);
                if(file!=null&&target==null&&!url&&icon.UseTargetIcon==true){
                    var local=ReadRecipe(shell??=Shell(),file);
                    if(entry?.Recipe!=null&&entry.Recipe!=local){skipped.Add(key);continue;}
                    if(local!=null){
                        launch=DesktopLocalLaunch.Resolve(local);
                        if(launch==null){skipped.Add(key);continue;}
                    }
                }
                if(file==null&&target==null){
                    target=icon.OriginalTarget;
                    var recipe=target==null?entry?.Recipe:null;
                    if(!url&&target==null&&entry==null)recipe=LegacyRecipe(shell??=Shell(),key);
                    if(recipe!=null){
                        launch=DesktopLocalLaunch.Resolve(recipe);
                    }else if(!url){
                        if(entry?.Exe==null||entry.Parent==null){skipped.Add(key);continue;}
                        if(target==null||!UsableTarget(key,target)){
                            var pair=(entry.Exe,entry.Parent);
                            if(!cache.TryGetValue(pair,out target))cache[pair]=target=DesktopShortcutRepair.Resolve(pair.Item1,pair.Item2);
                        }
                    }
                    if(target==null&&launch==null){skipped.Add(key);continue;}
                }
                if(target!=null&&!UsableTarget(key,target)){skipped.Add(key);continue;}
                var temp=Path.Combine(stage,Guid.NewGuid().ToString("N")+Path.GetExtension(key));
                try{
                    ClearSession();
                    if(!DesktopShortcutRepair.NoLinks(root)||!DesktopShortcutRepair.NoLinks(stage))throw new IOException();
                    shell??=Shell();
                    if(launch!=null)WriteLaunch(shell,folder,icon,launch,temp);
                    else{
                        var current=file==null||!url&&target==null?null:ReadTarget(shell,file);
                        if(url&&file!=null&&current==null){skipped.Add(key);continue;}
                        if(file!=null&&target!=null&&!url){
                            object shortcut=((dynamic)shell).CreateShortcut(file);
                            try{
                                if(!string.IsNullOrWhiteSpace((string?)((dynamic)shortcut).Arguments)){skipped.Add(key);continue;}
                            }finally{Release(shortcut);}
                        }
                        PrepareFile(shell,folder,icon,file,current,target??current,temp);
                    }
                    ClearSession();
                    if(LocalLink(key)!=file)throw new IOException();
                    if(file==null){File.Move(temp,Under(root,key),false);created++;}
                    else{File.Replace(temp,file,Path.Combine(stage,key));changed++;}
                }finally{if(File.Exists(temp))File.Delete(temp);}
            }
        }finally{Release(shell);}
        return new($"Создано ярлыков · {created}. Изменено · {changed}. Цель не подтверждена · {skipped.Count}{ReferenceNames(skipped)}. ",skipped.Count>0);
    }
}
