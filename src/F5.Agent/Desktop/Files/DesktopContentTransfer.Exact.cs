using F5.Shared;
using System.IO.Enumeration;
using System.Text;

namespace F5.AgentInternal;

internal static partial class DesktopContentTransfer {
    /// <summary>Извлекает имя файла из переносимых метаданных Windows независимо от платформы проверки.</summary>
    static string? ExeFile(string? path)=>Path.GetFileName(path?.Replace('\\',Path.DirectorySeparatorChar));
    /// <summary>Определяет ближайший каталог программы для сравнения одноимённых исполняемых файлов.</summary>
    static string? ExeParent(string? path)=>Path.GetFileName(Path.GetDirectoryName(path?.Replace('\\',Path.DirectorySeparatorChar)));

    /// <summary>Допускает точное применение только полного валидного задания с согласованными метаданными.</summary>
    internal static bool ExactRequest(DesktopTask job){
        if(job.Kind is not ("apply-content-exact" or "apply-content-exact-edited")||
           !Guid.TryParseExact(job.Id,"N",out _)||job.Background!=null||job.CaptureBackgrounds!=null||
           job.Grid is not {Icons.Length:>0,Programs:null} grid||!DesktopLayout.ShortcutsOnly(grid)||
           job.AlignToGrid==false&&grid.RawCoordinates!=true||
           !DesktopLayout.ValidRenames(grid,job.Renames)||!DesktopContentRules.Valid(job.Content)||
           job.Archive!=null&&!job.Archive.Valid(grid))return false;
        var icons=grid.Icons.ToDictionary(i=>i.Key,LinkNames);
        return job.Content!.Entries.All(e=>icons.TryGetValue(e.Path,out var i)&&
            (i.OriginalTarget==null||e.Recipe==null&&LinkNames.Equals(ExeFile(i.OriginalTarget),e.Exe)&&
                LinkNames.Equals(ExeParent(i.OriginalTarget),e.Parent)));
    }

    // ICCup and HoYoPlay both use Launcher.exe. Never substitute one product for
    // another merely because an unrelated launcher survived on this station.
    static bool RequireParent(string exe,IEnumerable<DesktopContentEntry> entries)=>
        LinkNames.Equals(exe,"Launcher.exe")||entries.Where(x=>LinkNames.Equals(x.Exe,exe))
            .Select(x=>x.Parent).Distinct(LinkNames).Skip(1).Any();
    static bool SameParent(string? path,string? parent)=>LinkNames.Equals(ExeParent(path),parent);

    // Preserve a working installation on another drive when it matches the source executable.
    // A selected override always wins. Never choose among equally plausible matches.
    static string? ResolvePath(string key,string? preferred,string? current,string exe,string parent,
        Func<string,bool> usable,Func<IEnumerable<string>> candidates,Func<(string? Path,bool Absent)> lookup,bool requireParent=false){
        bool Match(string path)=>LinkNames.Equals(ExeFile(path),exe)&&
            (!requireParent||SameParent(path,parent))&&DesktopAppearance.ValidTarget(key,path)&&usable(path);
        static DesktopReadError Ambiguous()=>new("Не удалось однозначно определить путь к программе. Проверьте установку или укажите цель вручную.");
        if(preferred!=null&&Match(preferred))return preferred;
        if(current!=null&&Match(current)&&SameParent(current,parent))return current;
        var all=candidates().Where(Match).Distinct(LinkNames).ToArray();
        var sameParent=all.Where(p=>SameParent(p,parent)).ToArray();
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

    // Epic and EA commonly keep a stable .lnk pointing through a version-directory
    // link. Stop at that link. Never dereference it, copy it to another station or
    // count its destination as verified. A genuinely missing file is different.
    enum Location { File, Missing, Redirected, Unknown }
    static Location InspectLocation(string path,Func<string,FileAttributes> attributes){
        if(!DesktopShortcutRepair.Local(path))return Location.Unknown;
        try{
            var chain=new Stack<string>();
            for(string? q=path;q!=null;q=Path.GetDirectoryName(q))chain.Push(q);
            while(chain.TryPop(out var part)){
                var flags=attributes(part);
                if((flags&FileAttributes.ReparsePoint)!=0)return Location.Redirected;
                if((flags&FileAttributes.Offline)!=0)return Location.Unknown;
                if(((flags&FileAttributes.Directory)!=0)!=(chain.Count>0))return Location.Missing;
            }
            return Location.File;
        }catch(Exception e)when(e is FileNotFoundException or DirectoryNotFoundException){return Location.Missing;}
        catch(Exception e)when(e is IOException or UnauthorizedAccessException){return Location.Unknown;}
    }
    static bool PreserveRedirected(string? target,string? current,Func<string,FileAttributes> attributes)=>
        target!=null&&LinkNames.Equals(target,current)&&InspectLocation(target,attributes)==Location.Redirected;

    // Only scan once per task, and only when neither the reference location, matching
    // drive, active shortcut nor program registrations provide a usable installation.
    // Do not classify a timed-out or inaccessible installation tree as an absent app.
    sealed record SearchResult(Dictionary<string,List<string>> Found,bool Complete);
    static SearchResult InstalledFiles(IEnumerable<string> roots,HashSet<string> wanted,Action check,int maxFolders=200000){
        var found=new Dictionary<string,List<string>>(LinkNames);
        var stack=new Stack<string>(roots.Distinct(LinkNames).Where(DesktopShortcutRepair.NoLinks));
        var timer=System.Diagnostics.Stopwatch.StartNew();
        int visited=0;bool complete=true;
        // Do not inspect MSIX or Defender policy trees for replacement launchers.
        var protectedNames=new HashSet<string>(["WindowsApps","WpSystem","ModifiableWindowsApps",
            "Windows Defender Advanced Threat Protection"],LinkNames);
        var options=new EnumerationOptions{IgnoreInaccessible=false,
            AttributesToSkip=FileAttributes.ReparsePoint|FileAttributes.Offline|FileAttributes.System};
        // Filter in the enumerator. A game library can contain millions of assets.
        // Avoid allocating FileSystemInfo for every asset or rechecking the same
        // drive and ancestors for every directory. Recheck every target before use.
        var excluded=protectedNames.GetAlternateLookup<ReadOnlySpan<char>>();
        var names=wanted.GetAlternateLookup<ReadOnlySpan<char>>();
        bool Include(ref FileSystemEntry row)=>row.IsDirectory
            ?!excluded.Contains(row.FileName)
            :row.FileName.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)&&
                names.Contains(row.FileName);
        while(stack.TryPop(out var directory)){
            if(++visited>maxFolders||timer.ElapsedMilliseconds>=15000){complete=false;break;}
            if(visited%256==1)check();
            try{
                if((File.GetAttributes(directory)&FileAttributes.ReparsePoint)!=0){complete=false;continue;}
                var entries=new FileSystemEnumerable<(string Path,bool Folder)>(directory,
                    (ref FileSystemEntry row)=>(row.ToFullPath(),row.IsDirectory),options){ShouldIncludePredicate=Include};
                foreach(var (entry,subfolder) in entries){
                    if(subfolder){stack.Push(entry);continue;}
                    if(!UsableTarget("program.lnk",entry))continue;
                    var name=Path.GetFileName(entry);
                    if(!found.TryGetValue(name,out var paths))found.Add(name,paths=[]);
                    paths.Add(entry);
                }
            }catch(Exception e)when(e is IOException or UnauthorizedAccessException){complete=false;}
        }
        return new(found,complete);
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
    static void PrepareFile(object shell,string folder,DesktopIcon icon,string? existing,string? current,string? target,string stage,bool requireParent=false){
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
                       (!LinkNames.Equals(Path.GetFileName(current),Path.GetFileName(target))||
                        requireParent&&!SameParent(current,Path.GetFileName(Path.GetDirectoryName(target)))))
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
    /// <summary>Сверяет эталон с личным и общим рабочими столами, сохраняет лишние ярлыки в резерв и проверяет результат.</summary>
    internal static DesktopTransferResult Synchronize(DesktopTask job,string folder,CancellationToken token,DesktopFolderStage? folders=null){
        if(!ExactRequest(job)||(job.Archive!=null)!=(folders!=null))throw new DesktopReadError("Проверьте состав эталона и наличие архива папок.");
        var deadline=DateTime.UtcNow.AddSeconds(folders==null?70:14*60);
        void Check(){
            token.ThrowIfCancellationRequested();
            ClearSession();
            if(DateTime.UtcNow>=deadline||job.ExpiresAt<=DateTimeOffset.UtcNow)
                throw new DesktopReadError("Истекло время проверки ярлыков.");
        }
        Check();
        // Strict mode must prove native placement before any duplicate reservation can touch files.
        if(job.AlignToGrid==false)DesktopShell.RequireManualLayout(false);
        var duplicateRoots=Desktops();
        var duplicates=DuplicateShortcuts(duplicateRoots,job,Check);
        var duplicateCount=duplicates.Length;
        Transaction? duplicateReserve=null;
        try{
        if(duplicateCount>0){
            var beforeCleanup=DesktopShell.Capture(out _);
            duplicateReserve=ReserveDuplicateShortcuts(folder,duplicateRoots,beforeCleanup,duplicates,Check);
            Thread.Sleep(1500);
        }
        try{DesktopShell.RequireManualLayout(job.AlignToGrid);}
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
        var catalog=new Lazy<SearchResult>(()=>InstalledFiles(ProgramRoots(),
            grid.Icons.Select(i=>Path.GetFileName(i.Target??i.OriginalTarget)??metadata.GetValueOrDefault(i.Key)?.Exe)
                .OfType<string>().ToHashSet(LinkNames),Check));
        var targets=new Dictionary<string,string>(LinkNames);
        var launches=new Dictionary<string,DesktopLocalLaunch>(LinkNames);
        var kept=new Dictionary<string,string>(LinkNames);
        var originalDigests=files.ToDictionary(p=>p.Key,p=>Fingerprint(p.Value),LinkNames);
        int created=0,repaired=0,renamed=0,removed=0,notInstalled=0,redirected=0,incomplete=0;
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
                bool requireParent=false;
                string? current=null;
                var info=metadata.GetValueOrDefault(key);
                var recipe=target==null?info?.Recipe:null;
                if(target==null&&info==null){
                    if(existing==null)recipe=LegacyRecipe(shell,key);
                    else if(icon.UseTargetIcon==true&&key.EndsWith(".lnk",StringComparison.OrdinalIgnoreCase))
                        recipe=ReadRecipe(shell,existing);
                }
                if(recipe!=null){
                    var launch=DesktopLocalLaunch.Resolve(recipe);
                    if(launch!=null){
                        launches.Add(key,launch);
                        if(file!=null&&icon.IconPng==null&&MatchesLaunch(shell,file,launch,true)){
                            kept.Add(file,originalDigests[key]);
                            continue;
                        }
                        var localStage=tx.Stage(key);
                        WriteLaunch(shell,folder,icon,launch,localStage);
                        var localDestination=file??Under(existing==null?roots[0]:Path.GetDirectoryName(existing)!,key);
                        tx.Plan(localDestination,file==null?null:originalDigests[key],localStage);
                        if(file==null){if(existing!=null)renamed++;else created++;}
                        else repaired++;
                        continue;
                    }
                    // Lack of access or an unverified publisher cannot authorize removal of a local shortcut.
                    if(existing==null){unavailable.Add(key);continue;}
                    if(file!=null)kept.Add(file,originalDigests[key]);
                    else{
                        var copy=tx.Stage(key);
                        File.Copy(existing,copy,false);
                        tx.Plan(Under(Path.GetDirectoryName(existing)!,key),null,copy);
                        renamed++;
                    }
                    continue;
                }
                if(existing!=null)try{current=ReadTarget(shell,existing);}
                catch(System.Runtime.InteropServices.COMException)when(target==null&&info==null&&!icon.Customized){
                    // Some registered shell applications expose no WScript TargetPath.
                    // Preserve their on-station shortcut byte for byte and count it as unverified.
                }
                if(key.EndsWith(".url",StringComparison.OrdinalIgnoreCase))target??=current;
                else{
                    // An opaque reference cannot authorize replacing a station-specific command.
                    if(target==null&&info==null&&current!=null&&UsableTarget(key,current))target=current;
                    if(PreserveRedirected(target,current,File.GetAttributes)){
                        target=null;
                        redirected++;
                    }else if(target!=null||info!=null){
                        var exe=target==null?info!.Exe!:Path.GetFileName(target);
                        var parent=target==null?info!.Parent!:Path.GetFileName(Path.GetDirectoryName(target))!;
                        requireParent=RequireParent(exe,metadata.Values);
                        IEnumerable<string> Candidates(){
                            if(current!=null)yield return current;
                            if(target!=null)foreach(var d in DriveInfo.GetDrives())
                                if(d.DriveType==DriveType.Fixed&&d.IsReady)yield return Path.Combine(d.RootDirectory.FullName,target[3..]);
                            foreach(var program in programs.Value)yield return program.Target;
                        }
                        bool partial=false;
                        target=ResolvePath(key,target,current,exe,parent,p=>UsableTarget(key,p),Candidates,()=>{
                            var found=DesktopShortcutRepair.Resolve(exe,parent,([],true),out var absent);
                            if(requireParent&&found!=null&&!SameParent(found,parent)){found=null;absent=true;}
                            if(found==null&&absent){
                                var search=catalog.Value;
                                var paths=search.Found.GetValueOrDefault(exe);
                                if(requireParent&&paths!=null){
                                    paths=paths.Where(p=>SameParent(p,parent)).ToList();
                                    if(paths.Count==0)paths=null;
                                }
                                if(!search.Complete){
                                    // A partial match cannot safely authorize retargeting. Only
                                    // quarantine a demonstrably dead link with no local match.
                                    if(paths!=null||existing!=null&&(current==null||
                                       !LinkNames.Equals(Path.GetFileName(current),exe)||
                                       InspectLocation(current,File.GetAttributes)!=Location.Missing))
                                        throw new DesktopReadError("Не удалось проверить местную цель ярлыка. Укажите путь к программе в эталоне.");
                                    partial=true;
                                    return (null,true);
                                }
                                if(paths!=null&&requireParent)return (paths.Count==1?paths[0]:null,false);
                                if(paths!=null)found=DesktopShortcutRepair.Resolve(exe,parent,(paths.ToArray(),true),out absent);
                            }
                            return (found,absent);
                        },requireParent);
                        if(target==null){
                            if(current!=null&&LinkNames.Equals(Path.GetFileName(current),exe)&&
                               DesktopShortcutRepair.Local(current)&&DesktopShortcutRepair.NoLinks(current)&&File.Exists(current))
                                throw new DesktopReadError("У ярлыка есть местная цель вне доступных папок. Уточните путь к программе.");
                            unavailable.Add(key);
                            if(partial)incomplete++;else notInstalled++;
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
                var staged=fix&&icon.IconPng==null&&icon.UseTargetIcon!=true
                    ?icon with{IconPng=icon.OriginalIconPng}:icon;
                PrepareFile(shell,folder,staged,existing,current,target,stage,requireParent);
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
            if(job.AlignToGrid==false)DesktopShell.RequireManualLayout(false);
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
                foreach(var (key,launch) in launches)
                    if(!DesktopShortcutRepair.NoLinks(launch.Target)||!File.Exists(launch.Target)||
                       !MatchesLaunch(shell,actual[key],launch,false))
                        throw new DesktopReadError("Не удалось подтвердить локальный ярлык "+key+".");
                foreach(var (key,target) in targets)
                    if(!UsableTarget(key,target)||!LinkNames.Equals(ReadTarget(shell,actual[key]),target))
                        throw new DesktopReadError("Не удалось подтвердить все пути ярлыков.");
            }
            Verify();
            if(tx.Modified||folderCommit)Thread.Sleep(1500);
            Check();
            var result=DesktopShell.Arrange(grid,folder,job.Id,exact:true,folders:job.Archive?.Folders,alignToGrid:job.AlignToGrid);
            placed=true;
            Verify();
            var unverified=names.Where(k=>!targets.ContainsKey(k)&&!launches.ContainsKey(k)).ToArray();
            var summary=$"По эталону · {names.Count} из {job.Grid!.Icons.Length}. "+
                (unavailable.Count>0?$"Пропущено · {unavailable.Count}{ReferenceNames(unavailable)}. Нет программы · {notInstalled}. Нет подтверждённого местного ярлыка · {unavailable.Count-notInstalled-incomplete}. ":"")+
                (redirected>0?$"Сохранены совпадающие цели с перенаправлением без проверки · {redirected}. ":"")+
                (incomplete>0?$"Цель отсутствует, поиск замены неполный · {incomplete}. ":"")+
                $"Создано · {created}. Переименовано · {renamed}. Убрано в резерв · {removed-renamed}. Дубликатов убрано · {duplicateCount}. "+
                $"Проверено целей · {targets.Count+launches.Count}. Исправлено путей · {repaired}. "+
                (unverified.Length>0?$"Сохранено без проверки цели · {unverified.Length}{ReferenceNames(unverified)}. ":"")+result.Summary;
            return new(summary,result.Partial||unavailable.Count>0||unverified.Length>0);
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
        }catch{
            if(duplicateReserve!=null&&!duplicateReserve.Undo())throw new DesktopReadError("Не удалось восстановить все дубликаты. Проверьте резерв desktop-exact.");
            throw;
        }
    }
}
