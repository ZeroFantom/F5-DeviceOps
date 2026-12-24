using F5.Shared;
using System.Text;

namespace F5.AgentInternal;

internal static partial class DesktopContentTransfer {
    internal static bool ExactRequest(DesktopTask job){
        if(job.Kind is not ("apply-content-exact" or "apply-content-exact-edited")||
           !Guid.TryParseExact(job.Id,"N",out _)||job.Background!=null||job.CaptureBackgrounds!=null||
           job.Grid is not {Icons.Length:>0,Programs:null} grid||!DesktopLayout.ShortcutsOnly(grid)||
           !DesktopLayout.ValidRenames(grid,job.Renames)||!DesktopContentRules.Valid(job.Content)||
           job.Archive!=null&&!job.Archive.Valid(grid))return false;
        var icons=grid.Icons.ToDictionary(i=>i.Key,LinkNames);
        return job.Content!.Entries.All(e=>icons.TryGetValue(e.Path,out var i)&&
            (i.OriginalTarget==null||LinkNames.Equals(Path.GetFileName(i.OriginalTarget),e.Exe)&&
                LinkNames.Equals(Path.GetFileName(Path.GetDirectoryName(i.OriginalTarget)),e.Parent)));
    }

    // Preserve a working installation on another drive when it matches the source executable.
    // A selected override always wins. Never choose among equally plausible matches.
    static string? ResolvePath(string key,string? preferred,string? current,string exe,string parent,
        Func<string,bool> usable,Func<IEnumerable<string>> candidates,Func<(string? Path,bool Absent)> lookup){
        bool Match(string path)=>LinkNames.Equals(Path.GetFileName(path),exe)&&
            DesktopAppearance.ValidTarget(key,path)&&usable(path);
        static DesktopReadError Ambiguous()=>new("Не удалось однозначно определить путь к программе. Проверьте установку или укажите цель вручную.");
        if(preferred!=null&&Match(preferred))return preferred;
        if(current!=null&&Match(current)&&LinkNames.Equals(Path.GetFileName(Path.GetDirectoryName(current)),parent))return current;
        var all=candidates().Where(Match).Distinct(LinkNames).ToArray();
        var sameParent=all.Where(p=>LinkNames.Equals(Path.GetFileName(Path.GetDirectoryName(p)),parent)).ToArray();
        if(sameParent.Length!=0)return sameParent.Length==1?sameParent[0]:throw Ambiguous();
        if(all.Length!=0)return all.Length==1?all[0]:throw Ambiguous();
        var (found,absent)=lookup();
        if(found==null&&absent)return null;
        return found!=null&&Match(found)?found:throw Ambiguous();
    }

    // A station can legitimately have fewer installed programs. Do not change positions
    // of the remaining icons or allow a missing library to empty the entire desktop.
    static DesktopGrid InstalledGrid(DesktopGrid source,HashSet<string> unavailable){
        var icons=source.Icons.Where(i=>!unavailable.Contains(i.Key)).ToArray();
        if(icons.Length==0)throw new DesktopReadError("Нет доступных ярлыков эталона. Рабочий стол оставлен без изменений.");
        return source with{Icons=icons};
    }

    // Only scan once per task, and only when neither the reference location, matching
    // drive, active shortcut nor program registrations provide a usable installation.
    // Do not classify a timed-out or inaccessible installation tree as an absent app.
    static Dictionary<string,List<string>> InstalledFiles(IEnumerable<string> roots,HashSet<string> wanted,Action check){
        var found=new Dictionary<string,List<string>>(LinkNames);
        var stack=new Stack<string>(roots.Distinct(LinkNames));
        var limit=DateTime.UtcNow.AddSeconds(30);
        int visited=0;
        var protectedNames=new HashSet<string>(["WindowsApps","WpSystem","ModifiableWindowsApps"],LinkNames);
        var options=new EnumerationOptions{IgnoreInaccessible=false,
            AttributesToSkip=FileAttributes.ReparsePoint|FileAttributes.Offline|FileAttributes.System};
        while(stack.TryPop(out var directory)){
            if(++visited>100000||DateTime.UtcNow>=limit||!DesktopShortcutRepair.NoLinks(directory))
                throw new DesktopReadError("Поиск установленных программ не завершён. Ярлыки не изменены.");
            if(visited%64==0)check();
            foreach(var entry in new DirectoryInfo(directory).EnumerateFileSystemInfos("*",options)){
                if((entry.Attributes&FileAttributes.Directory)!=0){
                    if(!protectedNames.Contains(entry.Name))stack.Push(entry.FullName);
                    continue;
                }
                if(!wanted.Contains(entry.Name)||!UsableTarget("program.lnk",entry.FullName))continue;
                if(!found.TryGetValue(entry.Name,out var paths))found.Add(entry.Name,paths=[]);
                paths.Add(entry.FullName);
            }
        }
        return found;
    }
    static IEnumerable<string> ProgramRoots(){
        foreach(var drive in DriveInfo.GetDrives().Where(d=>d.DriveType==DriveType.Fixed&&d.IsReady))
            foreach(var root in DesktopAppearance.ProgramRoots){
                var path=Path.Combine(drive.RootDirectory.FullName,root);
                if(Directory.Exists(path)&&DesktopShortcutRepair.NoLinks(path))yield return path;
            }
    }

    // Shell namespaces, Windows settings, links with arguments and arbitrary URLs do not have
    // transferable launch data. Keep the local link intact instead of inventing a replacement.
    static string? ReadTarget(object shell,string file){
        if(file.EndsWith(".url",StringComparison.OrdinalIgnoreCase))return ReadUrl(file).Target;
        object item=((dynamic)shell).CreateShortcut(file);
        try{return Environment.ExpandEnvironmentVariables((string?)((dynamic)item).TargetPath??"").Trim().Trim('"');}
        finally{Release(item);}
    }
    static void PrepareFile(object shell,string folder,DesktopIcon icon,string? existing,string? current,string? target,string stage){
        if(existing!=null)File.Copy(existing,stage,false);
        if(existing!=null&&!icon.Customized&&(target==null||LinkNames.Equals(current,target)))return; // rename only
        var iconPath=icon.IconPng==null?null:DesktopImages.Save(icon.IconPng,folder,true);
        if(icon.Key.EndsWith(".url",StringComparison.OrdinalIgnoreCase)){
            if(target==null)throw new DesktopReadError("Для интернет-ярлыка нет разрешённой цели Steam.");
            var image=iconPath==null?"":"\r\nIconIndex=0\r\nIconFile="+iconPath;
            File.WriteAllText(stage,"[InternetShortcut]\r\nURL="+target+image+"\r\n",Encoding.Unicode);
        }else{
            object item=((dynamic)shell).CreateShortcut(stage);
            try{
                dynamic link=item;
                if(target!=null&&!LinkNames.Equals(current,target)){
                    if(!string.IsNullOrWhiteSpace((string?)link.Arguments)&&
                       !LinkNames.Equals(Path.GetFileName(current),Path.GetFileName(target)))
                        throw new DesktopReadError("Нельзя безопасно перенести аргументы на другую программу.");
                    link.TargetPath=target;
                    link.WorkingDirectory=Path.GetDirectoryName(target);
                }
                if(iconPath!=null)link.IconLocation=iconPath+",0";
                else if(icon.UseTargetIcon==true)link.IconLocation="";
                link.Save();
            }finally{Release(item);}
        }
    }

    internal static Task<T> OnDesktopThread<T>(Func<T> run){
        var completion=new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread=new Thread(()=>{
            try{completion.SetResult(run());}
            catch(Exception e){completion.SetException(e);}
        }){IsBackground=true,Name="F5 desktop sync"};
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }
    internal static string Synchronize(DesktopTask job,string folder,CancellationToken token,DesktopFolderStage? folders=null){
        if(!ExactRequest(job)||(job.Archive!=null)!=(folders!=null))throw new InvalidDataException();
        var deadline=DateTime.UtcNow.AddSeconds(folders==null?70:14*60);
        void Check(){
            token.ThrowIfCancellationRequested();
            ClearSession();
            if(DateTime.UtcNow>=deadline||job.ExpiresAt<=DateTimeOffset.UtcNow)
                throw new DesktopReadError("Истекло время проверки ярлыков.");
        }
        Check();
        try{DesktopShell.RequireManualLayout();}
        catch(InvalidOperationException){throw new DesktopReadError("Отключите автоматическое упорядочивание значков в Проводнике.");}
        var original=DesktopShell.Capture(out var skipped);
        var originalFolders=folders==null?null:DesktopShell.CaptureFolders(original);
        var roots=Desktops();
        var files=Inventory(roots);
        if(skipped>0||!SameKeys(original,files))
            throw new DesktopReadError("Проводник и папки рабочего стола показывают разный состав ярлыков. Изменения не внесены.");
        var grid=job.Grid!;
        var unavailable=new HashSet<string>(LinkNames);
        var metadata=job.Content!.Entries.ToDictionary(e=>e.Path,LinkNames);
        var aliases=(job.Renames??[]).ToLookup(a=>a.To,a=>a.From,LinkNames);
        var tx=new Transaction(folder,job.Id,roots);
        var programs=new Lazy<DesktopProgram[]>(DesktopPrograms.Collect);
        var catalog=new Lazy<Dictionary<string,List<string>>>(()=>InstalledFiles(ProgramRoots(),
            grid.Icons.Select(i=>Path.GetFileName(i.Target??i.OriginalTarget)??metadata.GetValueOrDefault(i.Key)?.Exe)
                .OfType<string>().ToHashSet(LinkNames),Check));
        var targets=new Dictionary<string,string>(LinkNames);
        var kept=new Dictionary<string,string>(LinkNames);
        var originalDigests=files.ToDictionary(p=>p.Key,p=>Fingerprint(p.Value),LinkNames);
        int created=0,repaired=0,renamed=0,removed=0,notInstalled=0;
        bool placed=false,folderCommit=false;
        var shell=Shell();
        try{
            foreach(var icon in grid.Icons){
                Check();
                var key=icon.Key;
                var file=files.GetValueOrDefault(key);
                var existing=file;
                if(file==null){
                    var old=aliases[key].Where(files.ContainsKey).ToArray();
                    if(old.Length>1)throw new DesktopReadError("Неоднозначное переименование ярлыка.");
                    if(old.Length==1)existing=files[old[0]];
                }
                var target=icon.Target??icon.OriginalTarget;
                string? current=null;
                if(existing!=null)try{current=ReadTarget(shell,existing);}
                catch(System.Runtime.InteropServices.COMException)when(target==null&&!metadata.ContainsKey(key)&&!icon.Customized){
                    // Some registered shell applications expose no WScript TargetPath.
                    // Preserve their on-station shortcut byte for byte and count it as unverified.
                }
                if(key.EndsWith(".url",StringComparison.OrdinalIgnoreCase))target??=current;
                else{
                    var info=metadata.GetValueOrDefault(key);
                    // An opaque reference cannot authorize replacing a station-specific command.
                    if(target==null&&info==null&&current!=null&&UsableTarget(key,current))target=current;
                    if(target!=null||info!=null){
                        var exe=target==null?info!.Exe!:Path.GetFileName(target);
                        var parent=target==null?info!.Parent!:Path.GetFileName(Path.GetDirectoryName(target))!;
                        IEnumerable<string> Candidates(){
                            if(current!=null)yield return current;
                            if(target!=null)foreach(var d in DriveInfo.GetDrives())
                                if(d.DriveType==DriveType.Fixed&&d.IsReady)yield return Path.Combine(d.RootDirectory.FullName,target[3..]);
                            foreach(var program in programs.Value)yield return program.Target;
                        }
                        target=ResolvePath(key,target,current,exe,parent,p=>UsableTarget(key,p),Candidates,()=>{
                            var found=DesktopShortcutRepair.Resolve(exe,parent,([],true),out var absent);
                            if(found==null&&absent){
                                var paths=catalog.Value.GetValueOrDefault(exe);
                                if(paths!=null)found=DesktopShortcutRepair.Resolve(exe,parent,(paths.ToArray(),true),out absent);
                            }
                            return (found,absent);
                        });
                        if(target==null){
                            if(current!=null&&LinkNames.Equals(Path.GetFileName(current),exe)&&
                               DesktopShortcutRepair.Local(current)&&DesktopShortcutRepair.NoLinks(current)&&File.Exists(current))
                                throw new DesktopReadError("У ярлыка есть местная цель вне доступных папок. Уточните путь к программе.");
                            unavailable.Add(key);
                            notInstalled++;
                            continue;
                        }
                    }
                }
                if(target==null&&existing==null){unavailable.Add(key);continue;}
                if(file==null){if(existing!=null)renamed++;else created++;}
                if(target!=null)targets.Add(key,target);
                var fix=target!=null&&!LinkNames.Equals(current,target);
                if(existing!=null&&fix)repaired++;
                if(file!=null&&!fix&&icon.IconPng==null&&icon.UseTargetIcon!=true){
                    kept.Add(file,originalDigests[key]);
                    continue;
                }
                var stage=tx.Stage(key);
                PrepareFile(shell,folder,icon,existing,current,target,stage);
                if(target!=null&&!LinkNames.Equals(ReadTarget(shell,stage),target))
                    throw new DesktopReadError("Не удалось подтвердить путь в подготовленном ярлыке.");
                var destination=file??Under(existing==null?roots[0]:Path.GetDirectoryName(existing)!,key);
                tx.Plan(destination,file==null?null:originalDigests[key],stage);
            }
            grid=InstalledGrid(grid,unavailable);
            var names=grid.Icons.Select(i=>i.Key).ToHashSet(LinkNames);
            foreach(var (key,path) in files.Where(p=>!names.Contains(p.Key))){
                tx.Plan(path,originalDigests[key],null);removed++;
            }
            Check();
            folderCommit=folders!=null;
            folders?.Commit();
            tx.Commit(original,Check);
            void Verify(){
                Check();
                folders?.Verify();
                var actual=Inventory(roots);
                if(!SameKeys(grid,actual))throw new DesktopReadError("Состав ярлыков отличается от эталона.");
                tx.Verify();
                foreach(var (file,digest) in kept)RequireFile(file,digest);
                foreach(var (key,target) in targets)
                    if(!UsableTarget(key,target)||!LinkNames.Equals(ReadTarget(shell,actual[key]),target))
                        throw new DesktopReadError("Не удалось подтвердить все пути ярлыков.");
            }
            Verify();
            if(tx.Modified||folderCommit)Thread.Sleep(1500);
            Check();
            var result=DesktopShell.Apply(grid,folder,job.Id,exact:true,folders:job.Archive?.Folders);
            placed=true;
            Verify();
            return $"По эталону · {names.Count} из {job.Grid!.Icons.Length}. Нет программы · {notInstalled}. Нет местного ярлыка · {unavailable.Count-notInstalled}. "+
                $"Создано · {created}. Переименовано · {renamed}. Убрано в резерв · {removed-renamed}. "+
                $"Проверено целей · {targets.Count}. Исправлено путей · {repaired}. Сохранено без проверки цели · {names.Count-targets.Count}. "+result;
        }catch(Exception e)when(tx.Modified||placed||folderCommit){
            var restored=tx.Undo();
            if(folders!=null)restored&=folders.Undo();
            if(restored)try{
                Thread.Sleep(1500);
                ClearSession();
                DesktopShell.Restore(original,originalFolders);
            }catch{restored=false;}
            throw new DesktopReadError(DesktopRead.Describe(e,true)+(restored?" Изменения отменены.":
                " Не удалось подтвердить полный откат. Проверьте резерв desktop-exact и manifest.json."));
        }finally{Release(shell);}
    }
}
