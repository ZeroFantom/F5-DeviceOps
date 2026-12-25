using System.Security.Cryptography;
using System.Text.Json;
using F5.Shared;

namespace F5.AgentInternal;

internal static partial class DesktopContentTransfer {
    static readonly StringComparer LinkNames=StringComparer.OrdinalIgnoreCase;
    static string[] Desktops()=>new[]{Desktop(),Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory)}
        .Distinct(LinkNames).ToArray();

    // Require agreement between Explorer and both physical desktops. Unreadable, duplicated or
    // ambiguous items must never turn a partial capture into an instruction to remove shortcuts.
    static Dictionary<string,string> Inventory(string[] roots){
        var result=new Dictionary<string,string>(LinkNames);
        foreach(var root in roots){
            if(!DesktopShortcutRepair.NoLinks(root))throw new DesktopReadError("Недоступна личная или общая папка рабочего стола.");
            foreach(var path in Directory.EnumerateFiles(root,"*",SearchOption.TopDirectoryOnly)){
                var key=Path.GetFileName(path);
                if(!DesktopLayout.Shortcut(key))continue;
                if((File.GetAttributes(path)&(FileAttributes.Hidden|FileAttributes.System))!=0)continue;
                if(!Safe(path)||new FileInfo(path).Length>1024*1024||result.Count>=500||!result.TryAdd(key,path))
                    throw new DesktopReadError("Проверьте доступность и повторяющиеся имена ярлыков на личном и общем рабочих столах.");
            }
        }
        return result;
    }
    /// <summary>Сравнивает только видимые ярлыки. При равном качестве оставляет личную копию.</summary>
    static string[] DuplicateShortcuts(string[] roots,DesktopTask job,Action check){
        var files=new List<string>();
        foreach(var root in roots){
            if(!DesktopShortcutRepair.NoLinks(root))throw new DesktopReadError("Недоступна папка рабочего стола.");
            foreach(var path in Directory.EnumerateFiles(root,"*",SearchOption.TopDirectoryOnly)){
                var key=Path.GetFileName(path);
                if(!DesktopLayout.Shortcut(key))continue;
                if((File.GetAttributes(path)&(FileAttributes.Hidden|FileAttributes.System))!=0)continue;
                if(!Safe(path)||new FileInfo(path).Length>1024*1024)throw new DesktopReadError("Недоступен один из ярлыков.");
                files.Add(path);
                if(files.Count>500)throw new DesktopReadError("Слишком много ярлыков.");
            }
        }
        var groups=files.GroupBy(p=>Path.GetFileName(p),LinkNames).Where(g=>g.Count()>1).ToArray();
        if(groups.Length==0)return [];
        var shell=Shell();
        try{
            var duplicates=new List<string>();
            foreach(var group in groups){
                check();
                var icon=job.Grid!.Icons.FirstOrDefault(i=>LinkNames.Equals(i.Key,group.Key));
                var entry=job.Content!.Entries.FirstOrDefault(e=>LinkNames.Equals(e.Path,group.Key));
                duplicates.AddRange(group.OrderByDescending(file=>DuplicateRank(shell,file,icon,entry)).Skip(1));
            }
            return duplicates.ToArray();
        }finally{Release(shell);}
    }

    /// <summary>Предпочитает действующую цель эталона или проверенный локальный способ запуска. Файлы не запускаются.</summary>
    static int DuplicateRank(object shell,string file,DesktopIcon? icon,DesktopContentEntry? entry){
        var key=Path.GetFileName(file);
        try{
            if(entry?.Recipe!=null&&key.EndsWith(".lnk",StringComparison.OrdinalIgnoreCase))
                return ReadRecipe(shell,file)==entry.Recipe?3:0;
            var target=ReadTarget(shell,file);
            if(target==null||!UsableTarget(key,target))return 0;
            var expected=icon?.Target??icon?.OriginalTarget;
            if(LinkNames.Equals(target,expected))return 3;
            var exe=entry?.Exe??ExeFile(expected);
            var parent=entry?.Parent??ExeParent(expected);
            return exe!=null&&LinkNames.Equals(ExeFile(target),exe)&&SameParent(target,parent)?2:1;
        }catch(System.Runtime.InteropServices.COMException){return 0;}
    }

    /// <summary>Создаёт резерв для выбранных дубликатов с проверкой хешей и возможностью полного отката.</summary>
    static Transaction ReserveDuplicateShortcuts(string folder,string[] roots,DesktopGrid original,string[] duplicates,Action check){
        var tx=new Transaction(folder,Guid.NewGuid().ToString("N"),roots);
        foreach(var path in duplicates){check();tx.Plan(path,Fingerprint(path),null);}
        try{tx.Commit(original,check);tx.Verify();return tx;}
        catch{
            if(!tx.Undo())throw new DesktopReadError("Не удалось восстановить все дубликаты. Проверьте резерв desktop-exact.");
            throw;
        }
    }
    static bool SameKeys(DesktopGrid grid,Dictionary<string,string> links)=>
        grid.Icons.Length==links.Count&&grid.Icons.All(i=>links.ContainsKey(i.Key));
    internal static bool CompleteInventory(DesktopGrid grid){
        try{return SameKeys(grid,Inventory(Desktops()));}
        catch(Exception e)when(e is IOException or UnauthorizedAccessException or ArgumentException){return false;}
    }

    static string Fingerprint(string file){
        if(!Safe(file))throw new DesktopReadError("Ярлык недоступен или перенаправлен.");
        using var input=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(input.Length>1024*1024)throw new DesktopReadError("Ярлык превышает допустимый размер.");
        return Convert.ToHexString(SHA256.HashData(input));
    }
    static void RequireFile(string path,string digest){
        if(Fingerprint(path)!=digest)throw new DesktopReadError("Ярлык изменился во время операции. Повторите синхронизацию.");
    }
    sealed record Change(string Destination,string? Before,string? Backup,string? Staged,string? After);
    sealed class Transaction {
        readonly string[] roots;
        readonly string archive;
        readonly List<Change> changes=[];
        readonly Stack<(string Current,string Restore,string Digest)> rollback=new();
        internal bool Modified=>rollback.Count>0;
        internal Transaction(string folder,string id,string[] roots){
            this.roots=roots;
            if(!Guid.TryParseExact(id,"N",out _)||!DesktopShortcutRepair.NoLinks(folder))throw new IOException();
            var parent=Path.Combine(folder,"desktop-exact");
            Directory.CreateDirectory(parent);
            if(!DesktopShortcutRepair.NoLinks(parent))throw new IOException();
            archive=Path.Combine(parent,id);
            if(Directory.Exists(archive))throw new DesktopReadError("Операция уже запускалась. Проверьте локальный резерв.");
            Directory.CreateDirectory(archive);
            if(!DesktopShortcutRepair.NoLinks(archive))throw new IOException();
        }
        internal string Stage(string key){
            if(!DesktopLayout.Shortcut(key)||!DesktopShortcutRepair.NoLinks(archive))throw new IOException();
            return Path.Combine(archive,Guid.NewGuid().ToString("N")+Path.GetExtension(key));
        }
        internal void Plan(string destination,string? before,string? staged){
            var key=Path.GetFileName(destination);
            if(!DesktopLayout.Shortcut(key)||!roots.Any(r=>LinkNames.Equals(Under(r,key),destination))||
               staged==null&&before==null||staged!=null&&!LinkNames.Equals(Path.GetDirectoryName(staged),archive)||
               changes.Any(x=>LinkNames.Equals(x.Destination,destination)))throw new IOException();
            var backup=before==null?null:Path.Combine(archive,$"original-{changes.Count:D3}{Path.GetExtension(key)}");
            changes.Add(new(destination,before,backup,staged,staged==null?null:Fingerprint(staged)));
        }
        void Move(string from,string to,string digest){
            if(!DesktopShortcutRepair.NoLinks(Path.GetDirectoryName(to)!))throw new IOException();
            RequireFile(from,digest);
            File.Move(from,to,false);
            rollback.Push((to,from,digest));
            RequireFile(to,digest);
        }
        internal void Commit(DesktopGrid original,Action check){
            if(!DesktopShortcutRepair.NoLinks(archive))throw new IOException();
            // Durable, local-only undo data precedes the first mutation. No raw shortcut leaves this PC.
            using(var output=new FileStream(Path.Combine(archive,"manifest.json"),FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                JsonSerializer.Serialize(output,new{Original=original,Changes=changes});output.Flush(true);
            }
            foreach(var c in changes){
                check();
                try{
                    if(c.Before!=null)Move(c.Destination,c.Backup!,c.Before);
                    if(c.Staged!=null)Move(c.Staged,c.Destination,c.After!);
                }catch(UnauthorizedAccessException){
                    throw new DesktopReadError(LinkNames.Equals(roots[0],Path.GetDirectoryName(c.Destination))
                        ?"Нет прав на изменение личного рабочего стола.":"Нет прав на изменение общего рабочего стола.");
                }
            }
        }
        internal void Verify(){
            foreach(var c in changes){
                if(c.Before!=null)RequireFile(c.Backup!,c.Before);
                if(c.After!=null)RequireFile(c.Destination,c.After);
                else if(File.Exists(c.Destination))throw new DesktopReadError("Лишний ярлык появился снова.");
            }
        }
        internal bool Undo(){
            bool restored=true;
            while(rollback.TryPop(out var step)){
                try{
                    RequireFile(step.Current,step.Digest);
                    if(!DesktopShortcutRepair.NoLinks(Path.GetDirectoryName(step.Restore)!))throw new IOException();
                    File.Move(step.Current,step.Restore,false);
                    RequireFile(step.Restore,step.Digest);
                }catch(Exception e)when(e is IOException or UnauthorizedAccessException){restored=false;}
            }
            return restored;
        }
    }
}
