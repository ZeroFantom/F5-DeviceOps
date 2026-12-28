using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using static F5.Shared.GtaSaveArchive;

namespace F5.Shared;

/// <summary>Explicit handling of the one native slot shared by personal and club saves.</summary>
public enum GtaSaveChoice {
    /// <summary>Combine distinct or byte-identical slots; a different shared slot requires a choice.</summary>
    Merge,
    /// <summary>Keep the existing personal slot if it conflicts with the starter.</summary>
    Personal,
    /// <summary>Use the club starter only without publishing any personal progress.</summary>
    Club
}

/// <summary>One exclusive station session. Only the active profile's story slots are swapped.</summary>
public sealed partial class GtaSaveSlots : IDisposable {
    const string Profile="0009000000000001", Configuration="00000000-0000-0000-0000-00007952987a";
    readonly string live,work;
    readonly FileStream lease;
    readonly Dictionary<string,byte[]> baseline;
    Dictionary<string,byte[]>? initial;
    Dictionary<string,byte[]>? personalOriginal;
    bool clubOnly;
    bool disposed;

    /// <summary>Вычисляет каталог активного игрового профиля внутри каталога данных лаунчера.</summary>
    public static string SaveDirectory(string dataDirectory)=>
        Path.Combine(dataDirectory,"7952987A","saves",Profile,Configuration);

    /// <summary>Hold a cross-process file lease until disposal, including while the game is running.</summary>
    public GtaSaveSlots(byte[] clubBase,string saveDirectory){
        baseline=ReadBase(clubBase);
        live=Path.TrimEndingDirectorySeparator(saveDirectory);
        if(!Path.IsPathFullyQualified(live)||Path.GetFullPath(live)!=live||
           OperatingSystem.IsWindows()&&(live.Length<3||!char.IsAsciiLetter(live[0])||live[1]!=':'||
               live.IndexOf(':',2)>=0||new DriveInfo(live[..3]).DriveType!=DriveType.Fixed))
            throw new InvalidDataException();
        var profile=new DirectoryInfo(live);
        // Keep the staging area out of VODKA's discovery, import and backup tree.
        var parent=profile.Name==Configuration&&profile.Parent?.Name==Profile&&profile.Parent.Parent?.Name=="saves"
            ?profile.Parent.Parent.Parent:profile.Parent;
        work=Path.Combine(parent?.FullName??throw new InvalidDataException(),".f5-gta6");
        CheckDirectory(work,true);
        var path=Path.Combine(work,"session.lock");
        lease=OpenRegular(path,true);
    }

    /// <summary>Проверяет доступ к существующей блокировке без захвата сеанса, создания каталогов и чтения слотов.</summary>
    public static bool? IsLocked(string dataDirectory){
        try{
            var work=Path.Combine(dataDirectory,"7952987A",".f5-gta6");
            CheckDirectory(work);
            using var file=OpenRegular(Path.Combine(work,"session.lock"));
            return false;
        }
        catch(FileNotFoundException){return false;}
        catch(DirectoryNotFoundException){return false;}
        catch(IOException e) when(OperatingSystem.IsWindows()&&(e.HResult&65535)==32){return true;}
        catch(Exception e) when(e is IOException or InvalidDataException or UnauthorizedAccessException){return null;}
    }

    [StructLayout(LayoutKind.Sequential)]
    struct FileStandardInfo { public long Allocated,Length; public uint Links; public byte DeletePending,Directory; }
    [DllImport("kernel32.dll",ExactSpelling=true)]
    static extern bool GetFileInformationByHandleEx(SafeFileHandle file,int kind,out FileStandardInfo info,uint size);
    [StructLayout(LayoutKind.Explicit,Size=256)]
    struct Stat { [FieldOffset(16)] public uint Links; [FieldOffset(28)] public ushort Mode; }
    [DllImport("libc")]
    static extern int statx(int dir,string path,int flags,uint mask,out Stat stat);

    /// <summary>Проверяет всю цепочку каталогов на перенаправления и при необходимости создаёт недостающие уровни.</summary>
    static void CheckDirectory(string path,bool create=false){
        var chain=new Stack<string>();
        for(string? p=path;p!=null;p=Path.GetDirectoryName(p))chain.Push(p);
        while(chain.TryPop(out var dir)){
            FileAttributes attr;
            try{attr=File.GetAttributes(dir);}
            catch(FileNotFoundException) when(create){
                Directory.CreateDirectory(dir);
                attr=File.GetAttributes(dir);
            }
            if((attr&(FileAttributes.Directory|FileAttributes.ReparsePoint|FileAttributes.Device))!=FileAttributes.Directory)
                throw new InvalidDataException("Перенаправление каталога сохранений GTA 6.");
        }
    }

    /// <summary>Открывает обычный файл после проверки типа и числа ссылок. Для блокировки сеанса запрашивает исключительный доступ.</summary>
    static FileStream OpenRegular(string path,bool exclusive=false){
        try{
            if((File.GetAttributes(path)&(FileAttributes.ReparsePoint|FileAttributes.Directory|FileAttributes.Device))!=0||
               OperatingSystem.IsLinux()&&(statx(-100,path,0x100,0x7ff,out var s)!=0||
                   (s.Mode&0xf000)!=0x8000||s.Links!=1))
                throw new InvalidDataException();
        }catch(FileNotFoundException) when(exclusive){
            return new(path,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None);
        }
        var file=new FileStream(path,FileMode.Open,FileAccess.Read,exclusive?FileShare.None:FileShare.Read);
        var handle=file.SafeFileHandle;
        // Check the open object too. A hard-linked blob could expose unrelated local files.
        if(OperatingSystem.IsWindows()&&GetFileInformationByHandleEx(handle,1,out var info,(uint)Marshal.SizeOf<FileStandardInfo>())&&
               info is {Links:1,Directory:0,DeletePending:0}||
           OperatingSystem.IsLinux()&&statx((int)handle.DangerousGetHandle(),"",0x1000,0x7ff,out var st)==0&&
               (st.Mode&0xf000)==0x8000&&st.Links==1)
            return file;
        file.Dispose();
        throw new InvalidDataException();
    }

    /// <summary>Считывает имена элементов каталога с ограничением на их число.</summary>
    static string[] Entries(string folder){
        var items=Directory.EnumerateFileSystemEntries(folder).Take(MaxEntries+1).ToArray();
        if(items.Length>MaxEntries)throw new InvalidDataException();
        return items;
    }

    /// <summary>Собирает каталоги сюжетных слотов, отделяя их от настроек игрока и временных файлов.</summary>
    string[] CurrentSlots(){
        CheckDirectory(live);
        return Entries(live).Where(path=>{
            string name=Path.GetFileName(path);
            if(!name.StartsWith("SARC",StringComparison.OrdinalIgnoreCase)||name.Contains('.'))return false;
            if(!Slot(name)&&!Legacy(name))throw new InvalidDataException();
            CheckDirectory(path);
            return true;
        }).ToArray();
    }

    // Only the newest committed version may leave the station. A torn or suspicious
    // save fails closed instead of silently publishing an older copy to the account.
    /// <summary>Читает последнюю завершённую версию каждого слота и проверяет целостность набора до передачи за пределы станции.</summary>
    Dictionary<string,byte[]> Capture(bool exact=false){
        var files=new Dictionary<string,byte[]>(StringComparer.Ordinal);
        int budget=MaxExpandedBytes;
        foreach(string path in CurrentSlots()){
            string slot=Path.GetFileName(path);
            if(!Slot(slot))throw new InvalidDataException();
            var items=Entries(path);
            if(exact&&items.Length!=1)throw new InvalidDataException();
            string version=items.MaxBy(p=>VersionNumber(Path.GetFileName(p)))??throw new InvalidDataException();
            string number=Path.GetFileName(version);
            if(VersionNumber(number)==0)throw new InvalidDataException();
            CheckDirectory(version);
            var members=Entries(version);
            if(members.Length==0)throw new InvalidDataException();
            foreach(string item in members){
                string name=Path.GetFileName(item);
                int max=FileLimit(name);
                if(max==0||files.Count>=MaxEntries)throw new InvalidDataException();
                using var input=OpenRegular(item);
                long length=input.Length;
                if(length<=0||length>budget||length>max)throw new InvalidDataException();
                var data=new byte[(int)length];
                input.ReadExactly(data);
                if(input.ReadByte()!=-1)throw new InvalidDataException();
                budget-=data.Length;
                files.Add(slot+"/"+number+"/"+name,data);
            }
        }
        CheckContents(files);
        return files;
    }

    /// <summary>Сравнивает наборы по относительным путям и содержимому всех файлов.</summary>
    static bool Same(Dictionary<string,byte[]> left,Dictionary<string,byte[]> right)=>
        left.Count==right.Count&&left.All(pair=>right.TryGetValue(pair.Key,out var b)&&pair.Value.AsSpan().SequenceEqual(b));

    /// <summary>Проверяет полное совпадение текущих слотов со стартовым набором, чтобы сохранить неизвестный прогресс перед заменой.</summary>
    bool IsBaseline(){
        try{return Same(Capture(true),baseline);}
        catch(Exception e) when(e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException){
            return false; // Preserve unrecognized, partial and legacy saves intact.
        }
    }

    /// <summary>Перемещает подготовленные слоты на место старых и при ошибке пытается отменить перемещения в обратном порядке.</summary>
    void Exchange(string[] old,string previous,string staged,IEnumerable<string> names){
        var moves=new Stack<(string From,string To)>();
        void Move(string source,string parent){
            string target=Path.Combine(parent,Path.GetFileName(source));
            Directory.Move(source,target);
            moves.Push((source,target));
        }
        try{
            foreach(var path in old)Move(path,previous);
            foreach(var name in names)Move(Path.Combine(staged,name),live);
        }catch{
            // Unpublish new slots first, then put every original back. Never
            // remove the rollback set if a concurrent modification prevents this.
            while(moves.TryPop(out var move))Directory.Move(move.To,move.From);
            Directory.Delete(previous);
            throw;
        }
    }

    /// <summary>Подготавливает файлы в отдельном каталоге и заменяет слоты с сохранением исходного прогресса при первом открытии.</summary>
    void Install(Dictionary<string,byte[]> replacement,bool preparing){
        CheckDirectory(work);
        CheckDirectory(live,true);
        var old=CurrentSlots();
        bool preserve=preparing&&old.Length!=0&&!IsBaseline();
        string id=Guid.NewGuid().ToString("N");
        string previous=Path.Combine(work,(preserve?"original-":"previous-")+id);
        string staged=Path.Combine(work,"stage-"+id);
        CheckDirectory(staged,true);
        try{
            foreach(var (name,data) in replacement){
                var path=Path.Combine(staged,name);
                CheckDirectory(Path.GetDirectoryName(path)!,true);
                using var file=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
                file.Write(data);
                file.Flush(true);
            }
            CheckDirectory(previous,true);
            Exchange(old,previous,staged,replacement.Keys.Select(n=>n[..25]).Distinct());
            initial=preparing?replacement:null;
            if(!preserve)Directory.Delete(previous,true);
        }finally{
            Directory.Delete(staged,true);
        }
    }

    static Dictionary<string,byte[]> SlotFiles(Dictionary<string,byte[]> files,string slot)=>
        files.Where(pair=>pair.Key.StartsWith(slot+"/",StringComparison.Ordinal)).ToDictionary(pair=>pair.Key,pair=>pair.Value,StringComparer.Ordinal);
    static bool Collision(Dictionary<string,byte[]> starter,Dictionary<string,byte[]> personal){
        var shared=SlotFiles(personal,starter.Keys.First()[..25]);
        return shared.Count!=0&&!Same(starter,shared);
    }
    /// <summary>Validate both archives and detect a native slot collision without writing local files.</summary>
    public static bool HasClubCollision(byte[] clubBase,byte[]? personal)=>personal!=null&&Collision(ReadBase(clubBase),Read(personal));
    static void CheckCombined(Dictionary<string,byte[]> files){
        if(files.Count>MaxEntries||files.Values.Sum(value=>(long)value.Length)>MaxExpandedBytes)throw new InvalidDataException();
        CheckContents(files);
        _=Pack(files); // Include the wire ZIP size in the preflight, before publishing any local files.
    }
    /// <summary>Apply distinct club and personal slots atomically; conflicting versions require an explicit choice.</summary>
    public void Prepare(byte[]? personal,GtaSaveChoice choice=GtaSaveChoice.Merge){
        ObjectDisposedException.ThrowIf(disposed,this);
        if(initial!=null)throw new InvalidOperationException();
        if(!Enum.IsDefined(choice))throw new ArgumentException(nameof(choice));
        var original=personal==null?new Dictionary<string,byte[]>(StringComparer.Ordinal):Read(personal);
        bool collision=Collision(baseline,original);
        if(collision&&choice==GtaSaveChoice.Merge)throw new InvalidDataException("Клубный и личный слоты совпадают по имени, но различаются содержимым.");
        if(!collision&&choice!=GtaSaveChoice.Merge)throw new InvalidOperationException("Выбор требуется только при конфликте слотов.");
        var combined=new Dictionary<string,byte[]>(choice==GtaSaveChoice.Club?baseline:original,StringComparer.Ordinal);
        if(!collision)foreach(var pair in baseline)combined.TryAdd(pair.Key,pair.Value);
        CheckCombined(combined);
        Install(combined,true);
        personalOriginal=original;
        clubOnly=choice==GtaSaveChoice.Club;
    }

    /// <summary>Читает текущие данные слотов только для предварительно подготовленного сеанса.</summary>
    Dictionary<string,byte[]> Active(){
        if(initial==null)throw new InvalidOperationException();
        return Capture();
    }

    /// <summary>Возвращает архив текущих слотов подготовленного сеанса без отправки на сервер.</summary>
    public byte[] Snapshot()=>Pack(Active());
    /// <summary>Сравнивает содержимое слотов с началом текущего сеанса.</summary>
    public bool HasChanges()=>!Same(Active(),initial!);
    /// <summary>Читает слоты один раз и возвращает архив только при наличии изменений.</summary>
    public byte[]? SnapshotIfChanged(){
        var current=Active();
        if(clubOnly||Same(current,initial!))return null;
        // The server replaces an entire archive on consent. Preserve original slots omitted
        // locally, and exclude an untouched injected starter (unless already personal).
        var original=personalOriginal??throw new InvalidOperationException();
        var projected=new Dictionary<string,byte[]>(original,StringComparer.Ordinal);
        foreach(var group in current.Keys.GroupBy(key=>key[..25])){
            var files=SlotFiles(current,group.Key);
            if(Same(files,baseline)&&!original.Keys.Any(key=>key.StartsWith(group.Key+"/",StringComparison.Ordinal)))continue;
            foreach(var key in projected.Keys.Where(key=>key.StartsWith(group.Key+"/",StringComparison.Ordinal)).ToArray())projected.Remove(key);
            foreach(var pair in files)projected.Add(pair.Key,pair.Value);
        }
        if(Same(projected,original))return null;
        CheckCombined(projected);
        return Pack(projected);
    }

    /// <summary>Восстанавливает стартовый набор клуба после завершения подготовленного сеанса.</summary>
    public void Reset(){
        if(initial!=null)Install(baseline,false);
        personalOriginal=null;clubOnly=false;
    }

    /// <summary>Пытается вернуть клубные сохранения и освобождает блокировку даже при ошибке восстановления.</summary>
    public void Dispose(){
        if(disposed)return;
        try{Reset();}
        finally{
            disposed=true;
            lease.Dispose();
        }
    }
}
