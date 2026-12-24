using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;

namespace F5.Shared;

// File-layout evidence only. Discovery never grants permission to run these files.
/// <summary>Обнаруживает локальные файлы GTA 6 и VODKA по известной структуре каталогов без запуска программ.</summary>
public static class LocalGameFiles {
    /// <summary>Пути к лаунчеру, ядру и обнаруженному исполняемому файлу игры.</summary>
    public sealed record Installation(string Launcher,string Engine,string? Game);
    [StructLayout(LayoutKind.Sequential)]
    struct FileStandardInfo { public long Allocated,Length; public uint Links; public byte DeletePending,Directory; }
    [DllImport("kernel32.dll",ExactSpelling=true)]
    static extern bool GetFileInformationByHandleEx(SafeFileHandle file,int kind,out FileStandardInfo info,uint size);
    /// <summary>Определяет ошибки доступа, при которых следует пропустить проверяемый путь.</summary>
    static bool Inaccessible(Exception e)=>e is IOException or UnauthorizedAccessException or System.Security.SecurityException;
    /// <summary>Проверяет тип объекта и исключает ссылки. На Windows дополнительно проверяет число ссылок и состояние удаления файла.</summary>
    static bool Ordinary(string path,bool directory){
        try{
            var attrs=File.GetAttributes(path);
            if((attrs&(FileAttributes.ReparsePoint|FileAttributes.Device))!=0||
               ((attrs&FileAttributes.Directory)!=0)!=directory)return false;
            if(directory)return true;
            if(!OperatingSystem.IsWindows())return new FileInfo(path).Length>0;
            using var file=File.OpenHandle(path,FileMode.Open,FileAccess.Read,FileShare.Read);
            return GetFileInformationByHandleEx(file,1,out var info,(uint)Marshal.SizeOf<FileStandardInfo>())&&
                info is {Links:1,Length:>0,Directory:0,DeletePending:0};
        }catch(Exception e) when(Inaccessible(e)){return false;}
    }
    /// <summary>Ищет пару файлов лаунчера и ядра в отдельной или встроенной установке.</summary>
    static Installation? Probe(string root,bool standalone=false){
        if(!Ordinary(root,true))return null;
        var dir=root;
        if(!standalone){
            var parent=Path.Combine(root,"Launcher");
            dir=Path.Combine(parent,"Vodka");
            if(!Ordinary(parent,true)||!Ordinary(dir,true))return null;
        }
        var launcher=Path.Combine(dir,"vodka-launcher.exe");
        var engine=Path.Combine(dir,"vodka.exe");
        if(!Ordinary(launcher,false)||!Ordinary(engine,false))return null;
        var gameDir=Path.Combine(root,"Game");
        var game=Path.Combine(gameDir,"game_scarlett_master.exe");
        return new(launcher,engine,!standalone&&Ordinary(gameDir,true)&&Ordinary(game,false)?game:null);
    }
    // A deployed club layout has one sibling game next to a standalone client.
    // Bind only the exact relative name, never search elsewhere for a matching EXE.
    /// <summary>Имя соседнего каталога игры для отдельной установки лаунчера в клубе.</summary>
    public const string SiblingGame="GTA.6.Recomp-InsaneRamZes";
    /// <summary>Обходит известные каталоги и не более одного уровня вложенных изданий игры.</summary>
    static IEnumerable<Installation> Scan(string folder){
        if(!Ordinary(folder,true))yield break;
        if(Probe(Path.Combine(folder,"Vodka"),true) is {} standalone){
            var root=Path.Combine(folder,SiblingGame);
            var dir=Path.Combine(root,"Game");
            var game=Path.Combine(dir,"game_scarlett_master.exe");
            yield return Ordinary(root,true)&&Ordinary(dir,true)&&Ordinary(game,false)
                ?standalone with{Game=game}:standalone;
        }
        foreach(var name in new[]{"GTA6","GTA 6","Grand Theft Auto VI"}){
            var root=Path.Combine(folder,name);
            if(!Ordinary(root,true))continue;
            if(Probe(root) is {} direct)yield return direct;
            // Allow one edition folder with an arbitrary safe name. Never recurse.
            string[] entries;
            try{entries=Directory.EnumerateFileSystemEntries(root).Take(32).ToArray();}
            catch(Exception e) when(Inaccessible(e)){continue;}
            foreach(var path in entries)
                if(DesktopContentRules.Segment(Path.GetFileName(path))&&Probe(path) is {} item)yield return item;
        }
    }
    /// <summary>Возвращает установки на фиксированных дисках C и D в Windows, исключая дубликаты по пути лаунчера.</summary>
    public static Installation[] Find(){
        if(!OperatingSystem.IsWindows())return [];
        var found=new List<Installation>();
        foreach(var drive in new[]{@"C:\",@"D:\"}){
            try{
                if(new DriveInfo(drive).DriveType!=DriveType.Fixed||!Ordinary(drive,true))continue;
                foreach(var folder in new[]{"","Games","Игры"})
                    found.AddRange(Scan(Path.Combine(drive,folder)));
            }catch(Exception e) when(Inaccessible(e)){}
        }
        return found.DistinctBy(x=>x.Launcher,StringComparer.OrdinalIgnoreCase).ToArray();
    }
    /// <summary>Проверяет распознавание установок на временной структуре каталогов.</summary>
    public static void SelfTest(){
        var temp=Directory.CreateTempSubdirectory("F5-local-games-");
        try{
            var root=Path.Combine(temp.FullName,"GTA6","edition-one");
            var dir=Directory.CreateDirectory(Path.Combine(root,"Launcher","Vodka")).FullName;
            var launcher=Path.Combine(dir,"vodka-launcher.exe");
            var engine=Path.Combine(dir,"vodka.exe");
            var game=Path.Combine(Directory.CreateDirectory(Path.Combine(root,"Game")).FullName,"game_scarlett_master.exe");
            File.WriteAllText(launcher,"fixture");
            if(Scan(temp.FullName).Any())throw new InvalidOperationException("Missing engine");
            File.WriteAllText(engine,"fixture");
            if(Scan(temp.FullName).Single()!=new Installation(launcher,engine,null))throw new InvalidOperationException("Launcher only");
            File.WriteAllText(game,"fixture");
            if(Scan(temp.FullName).Single()!=new Installation(launcher,engine,game))throw new InvalidOperationException("Local game layout");
            var nested=Directory.CreateDirectory(Path.Combine(root,"nested","Launcher","Vodka")).FullName;
            File.WriteAllText(Path.Combine(nested,"vodka-launcher.exe"),"fixture");
            File.WriteAllText(Path.Combine(nested,"vodka.exe"),"fixture");
            File.Delete(engine);
            if(Scan(temp.FullName).Any())throw new InvalidOperationException("Stale or too deep launcher");
            var separate=Directory.CreateDirectory(Path.Combine(temp.FullName,"Vodka")).FullName;
            File.WriteAllText(Path.Combine(separate,"vodka-launcher.exe"),"fixture");
            File.WriteAllText(Path.Combine(separate,"vodka.exe"),"fixture");
            if(Scan(temp.FullName).Single().Game!=null)throw new Exception("Unrelated game paired");
            var sibling=Directory.CreateDirectory(Path.Combine(temp.FullName,SiblingGame,"Game")).FullName;
            var target=Path.Combine(sibling,"game_scarlett_master.exe");
            File.WriteAllText(target,"fixture");
            if(Scan(temp.FullName).Single().Game!=target)throw new Exception("Sibling game missing");
            File.WriteAllText(engine,"fixture");
            if(Scan(temp.FullName).Count()!=2)throw new Exception("Mixed layouts collapsed");
        }finally{temp.Delete(true);}
        Console.WriteLine("PASS: local launcher pair and optional game, missing files and fresh discovery");
    }
}
