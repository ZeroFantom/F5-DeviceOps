using System.Runtime.InteropServices;
using System.Drawing;
using System.Drawing.Imaging;
using System.Text;
using F5.Shared;

namespace F5.AgentInternal;
internal static class DesktopContentTransfer {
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
    static void ClearSession(){if(!DesktopShell.Idle())throw new DesktopReadError("ПК стал занят. Повторите после двух минут бездействия.");}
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
    static string? SteamUrl(string path){
        if(new FileInfo(path).Length>16384)return null;
        var urls=File.ReadLines(path).Where(x=>x.StartsWith("URL=",StringComparison.OrdinalIgnoreCase)).ToArray();
        return urls.Length==1&&DesktopAppearance.ValidTarget("game.url",urls[0][4..])?urls[0][4..]:null;
    }
    [DllImport("shell32.dll",CharSet=CharSet.Unicode)]
    static extern uint ExtractIconEx(string file,int index,out IntPtr large,IntPtr small,uint count);
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr hIcon);
    static byte[]? ReadIcon(string? location,string? target){
        var path=(location??"").Trim();
        int index=0;
        var comma=path.LastIndexOf(',');
        if(comma>=0&&int.TryParse(path[(comma+1)..],out index))path=path[..comma];
        path=Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
        if(path.Length==0){path=target??"";index=0;}
        if(!DesktopShortcutRepair.Local(path)||Path.GetExtension(path).ToLowerInvariant() is not (".ico" or ".exe" or ".dll")||
            !File.Exists(path)||!Safe(path))return null;
        if(ExtractIconEx(path,index,out var h,IntPtr.Zero,1)!=1||h==IntPtr.Zero)return null;
        try{
            using var icon=Icon.FromHandle(h);
            using var bitmap=icon.ToBitmap();
            using var stream=new MemoryStream();
            bitmap.Save(stream,ImageFormat.Png);
            var png=stream.ToArray();
            return DesktopAppearance.ValidIcon(png)?png:null;
        }finally{DestroyIcon(h);}
    }
    static T Retry<T>(Func<T> read,Action delay){
        for(int attempt=0;;attempt++){
            try{return read();}
            catch(Exception e)when(attempt<2&&e.HResult is unchecked((int)0x80070020) or unchecked((int)0x80070021)){delay();}
        }
    }
    internal static void CaptureSelfTest(){
        int calls=0;
        if(Retry(()=>++calls<3?throw new IOException("PRIVATE",unchecked((int)0x80070020)):calls,()=>{})!=3)
            throw new Exception("Desktop retry");
        if(DesktopLayout.Shortcut("photo.jpg")||DesktopLayout.Shortcut(@"folder\game.lnk")||
            !DesktopLayout.Shortcut("game.lnk")||!DesktopLayout.Shortcut("game.URL"))
            throw new Exception("Desktop shortcut scope");
    }
    // Inputs are the top-level shortcut names supplied by Explorer. Never enumerate subdirectories.
    internal static (DesktopGrid Grid,DesktopContent Links) Capture(DesktopGrid grid){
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
                string? target=null,location=null;
                byte[]? png=null;
                try{
                    Retry(()=>{
                        if(!Safe(path))throw new DesktopReadError("Ярлык недоступен.");
                        if(path.EndsWith(".url",StringComparison.OrdinalIgnoreCase)){
                            target=SteamUrl(path);
                            if(target!=null)location=File.ReadLines(path).FirstOrDefault(l=>l.StartsWith("IconFile=",StringComparison.OrdinalIgnoreCase))?[9..];
                        }else{
                            shell??=Shell();
                            object item=((dynamic)shell).CreateShortcut(path);
                            try{
                                dynamic link=item;
                                string full=Environment.ExpandEnvironmentVariables((string)link.TargetPath);
                                location=link.IconLocation;
                                // A target with arguments cannot be safely recreated as a plain shortcut.
                                if(DesktopAppearance.ValidTarget(icon.Key,full)&&DesktopShortcutRepair.Local(full)&&string.IsNullOrWhiteSpace((string)link.Arguments)){
                                    target=full;
                                    entries.Add(new(icon.Key,"shortcut",Exe:Path.GetFileName(full),Parent:Path.GetFileName(Path.GetDirectoryName(full))));
                                }
                            }finally{Release(item);}
                        }
                        return true;
                    },()=>{Thread.Sleep(160);ClearSession();});
                    if(available>0&&ReadIcon(location,target) is {} image&&image.Length<=available){png=image;available-=image.Length;}
                }catch(Exception e)when(e is IOException or UnauthorizedAccessException or ExternalException or ArgumentException){ }
                icons.Add(icon with{OriginalTarget=target,OriginalIconPng=png});
            }
            if(icons.Count==0)throw new DesktopReadError("Не нашлось доступных ярлыков .lnk или .url. Проверьте показ значков в Проводнике.");
            return(grid with{Icons=icons.ToArray()},new(entries.ToArray()));
        }finally{Release(shell);}
    }
    static bool UsableTarget(string key,string target)=>DesktopAppearance.ValidTarget(key,target)&&
        (key.EndsWith(".url",StringComparison.OrdinalIgnoreCase)||DesktopShortcutRepair.Local(target)&&
        string.Equals(Path.GetFullPath(target),target,StringComparison.OrdinalIgnoreCase)&&File.Exists(target)&&DesktopShortcutRepair.NoLinks(target));

    internal static string Apply(DesktopTask job,string folder){
        var grid=job.Grid!;
        if(!DesktopLayout.ShortcutsOnly(grid)||job.Content!=null&&!DesktopContentRules.Valid(job.Content))throw new InvalidDataException();
        int created=0,changed=0,skipped=0;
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
                if(file==null&&target==null){
                    target=icon.OriginalTarget;
                    if(!url){
                        if(links==null||!links.TryGetValue(key,out var entry)){skipped++;continue;}
                        if(target==null||!UsableTarget(key,target)){
                            var pair=(entry.Exe!,entry.Parent!);
                            if(!cache.TryGetValue(pair,out target))cache[pair]=target=DesktopShortcutRepair.Resolve(pair.Item1,pair.Item2);
                        }
                    }
                    if(target==null){skipped++;continue;}
                }
                if(target!=null&&!UsableTarget(key,target)){skipped++;continue;}
                var temp=Path.Combine(stage,Guid.NewGuid().ToString("N")+Path.GetExtension(key));
                try{
                    ClearSession();
                    if(!DesktopShortcutRepair.NoLinks(root)||!DesktopShortcutRepair.NoLinks(stage))throw new IOException();
                    if(file!=null)File.Copy(file,temp);
                    var iconPath=icon.IconPng==null?null:DesktopImages.Save(icon.IconPng,folder,true);
                    if(url){
                        var current=file==null?null:SteamUrl(file);
                        if(file!=null&&current==null){skipped++;continue;}
                        var image=iconPath==null?"":"\r\nIconIndex=0\r\nIconFile="+iconPath;
                        File.WriteAllText(temp,"[InternetShortcut]\r\nURL="+(target??current)+image+"\r\n",Encoding.Unicode);
                    }else{
                        shell??=Shell();
                        object item=((dynamic)shell).CreateShortcut(temp);
                        try{
                            dynamic link=item;
                            if(target!=null){
                                if(!string.IsNullOrWhiteSpace((string)link.Arguments)){skipped++;continue;}
                                link.TargetPath=target;link.WorkingDirectory=Path.GetDirectoryName(target);
                            }
                            if(iconPath!=null)link.IconLocation=iconPath+",0";
                            else if(icon.UseTargetIcon==true)link.IconLocation="";
                            link.Save();
                        }finally{Release(item);}
                    }
                    ClearSession();
                    if(LocalLink(key)!=file)throw new IOException();
                    if(file==null){File.Move(temp,Under(root,key),false);created++;}
                    else{File.Replace(temp,file,Path.Combine(stage,key));changed++;}
                }finally{if(File.Exists(temp))File.Delete(temp);}
            }
        }finally{Release(shell);}
        return $"Создано ярлыков · {created}. Изменено · {changed}. Цель не подтверждена · {skipped}. ";
    }
}
