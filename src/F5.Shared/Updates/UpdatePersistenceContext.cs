using System.Runtime.InteropServices;

namespace F5.Shared;

/// <summary>Привязка согласования к загрузке Windows и буквам затрагиваемых фиксированных томов. Это не измерение заморозки.</summary>
public sealed record UpdatePersistenceContext(string BootId,string[] Volumes)
{
    /// <summary>Допускает только канонический непустой идентификатор загрузки и неповторяющиеся буквы дисков.</summary>
    public bool Valid()=>Guid.TryParseExact(BootId,"N",out var id)&&id!=Guid.Empty&&id.ToString("N")==BootId&&
        Volumes is {Length:>0 and <=16}&&Volumes.All(v=>v is {Length:2}&&v[0] is >= 'A' and <= 'Z'&&v[1]==':')&&
        Volumes.SequenceEqual(Volumes.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
    /// <summary>Сравнивает привязку без доверия ссылочному равенству массивов.</summary>
    public bool Matches(UpdatePersistenceContext? other)=>other!=null&&Valid()&&other.Valid()&&
        BootId==other.BootId&&Volumes.SequenceEqual(other.Volumes);
    [DllImport("ntdll.dll")]
    static extern int NtQuerySystemInformation(int type,[Out] byte[] buffer,int length,out int returned);

    static string Volume(string directory)
    {
        if(string.IsNullOrWhiteSpace(directory)||!Path.IsPathFullyQualified(directory))throw new IOException("Unknown update volume");
        var path=Path.GetFullPath(directory);var root=Path.GetPathRoot(path);
        if(root is not {Length:3}||root[1]!=':'||root[2]!='\\'||new DriveInfo(root).DriveType!=DriveType.Fixed)
            throw new IOException("Non-fixed update volume");
        // Read attributes only, root first: a junction could point at a different volume.
        var chain=new Stack<string>();
        for(string? p=Path.TrimEndingDirectorySeparator(path);p!=null;p=Path.GetDirectoryName(p))chain.Push(p);
        while(chain.TryPop(out var item)){
            var attr=File.GetAttributes(item);
            if((attr&(FileAttributes.Directory|FileAttributes.ReparsePoint))!=FileAttributes.Directory)
                throw new IOException("Unknown update directory");
        }
        return root[..2].ToUpperInvariant();
    }
    /// <summary>Читает только идентификатор загрузки ОС и метаданные стандартных каталогов. Не обращается к фильтрам записи, WMI или данным гостя.</summary>
    public static UpdatePersistenceContext? Read()
    {
        if(!OperatingSystem.IsWindows())return null;
        try{
            var data=new byte[64]; // Same read-only boot-environment information used by Agent lighting recovery.
            if(NtQuerySystemInformation(90,data,data.Length,out var size)!=0||size<16)return null;
            var boot=new Guid(data.AsSpan(0,16)).ToString("N");
            // Service/Agent, updater staging/backup, Windows services and task scheduler,
            // machine data and temporary files. No directory paths leave the machine.
            var volumes=new[]{Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),Environment.SystemDirectory,Path.GetTempPath()}
                .Select(Volume).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
            var value=new UpdatePersistenceContext(boot,volumes);return value.Valid()?value:null;
        }catch(Exception e)when(e is IOException or UnauthorizedAccessException or ArgumentException or
            InvalidOperationException or DllNotFoundException or EntryPointNotFoundException){return null;}
    }
    /// <summary>Проверяет отказ при смене загрузки, томов и некорректном вводе.</summary>
    public static void SelfTest()
    {
        var a=new UpdatePersistenceContext(Guid.NewGuid().ToString("N"),["C:","E:"]);
        if(!a.Valid()||!a.Matches(a with{Volumes=["C:","E:"]})||a.Matches(a with{BootId=Guid.NewGuid().ToString("N")})||
           a.Matches(a with{Volumes=["C:","D:"]})||(a with{Volumes=["C:","C:"]}).Valid()||
           (a with{Volumes=["C:\\Games"]}).Valid()||(a with{BootId=Guid.Empty.ToString("N")}).Valid())
            throw new InvalidOperationException("Update persistence context");
    }
}
