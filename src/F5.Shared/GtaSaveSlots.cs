using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using static F5.Shared.GtaSaveArchive;

namespace F5.Shared;

/// <summary>One exclusive station session. Only the active profile's story slots are swapped.</summary>
public sealed partial class GtaSaveSlots : IDisposable {
    const string Profile="0009000000000001", Configuration="00000000-0000-0000-0000-00007952987a";
    readonly string live,work;
    readonly FileStream lease;
    readonly Dictionary<string,byte[]> baseline;
    Dictionary<string,byte[]>? initial;
    bool disposed;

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

    [StructLayout(LayoutKind.Sequential)]
    struct FileStandardInfo { public long Allocated,Length; public uint Links; public byte DeletePending,Directory; }
    [DllImport("kernel32.dll",ExactSpelling=true)]
    static extern bool GetFileInformationByHandleEx(SafeFileHandle file,int kind,out FileStandardInfo info,uint size);
    [StructLayout(LayoutKind.Explicit,Size=256)]
    struct Stat { [FieldOffset(16)] public uint Links; [FieldOffset(28)] public ushort Mode; }
    [DllImport("libc")]
    static extern int statx(int dir,string path,int flags,uint mask,out Stat stat);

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

    static string[] Entries(string folder){
        var items=Directory.EnumerateFileSystemEntries(folder).Take(MaxEntries+1).ToArray();
        if(items.Length>MaxEntries)throw new InvalidDataException();
        return items;
    }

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

    static bool Same(Dictionary<string,byte[]> left,Dictionary<string,byte[]> right)=>
        left.Count==right.Count&&left.All(pair=>right.TryGetValue(pair.Key,out var b)&&pair.Value.AsSpan().SequenceEqual(b));

    bool IsBaseline(){
        try{return Same(Capture(true),baseline);}
        catch(Exception e) when(e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException){
            return false; // Preserve unrecognized, partial and legacy saves intact.
        }
    }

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

    /// <summary>Apply a verified personal save, or the club starter save for a first visit.</summary>
    public void Prepare(byte[]? personal){
        ObjectDisposedException.ThrowIf(disposed,this);
        if(initial!=null)throw new InvalidOperationException();
        Install(personal==null?baseline:Read(personal),true);
    }

    Dictionary<string,byte[]> Active(){
        if(initial==null)throw new InvalidOperationException();
        return Capture();
    }

    public byte[] Snapshot()=>Pack(Active());
    public bool HasChanges()=>!Same(Active(),initial!);
    public byte[]? SnapshotIfChanged(){
        var current=Active();
        return Same(current,initial!)?null:Pack(current);
    }

    public void Reset(){
        if(initial!=null)Install(baseline,false);
    }

    public void Dispose(){
        if(disposed)return;
        try{Reset();}
        finally{
            disposed=true;
            lease.Dispose();
        }
    }
}
