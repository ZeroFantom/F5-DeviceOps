using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using F5.Shared;

namespace F5.AgentInternal;

// The admin on the station approves this local build. No path, digest, arguments,
// download or permission can be supplied by a job. Never use Explorer or elevation.
internal static class LocalGameLaunch {
    internal static string Approval=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        "F5-DeviceOps-Agent","local-game-v1.sha256");
    internal sealed class VerifiedFiles : IDisposable {
        readonly List<FileStream> held=new();
        internal string Digest {get;}
        internal VerifiedFiles(LocalGameFiles.Installation installation){
            try{
                var root=Path.GetDirectoryName(installation.Launcher)!;
                var files=new List<string>{installation.Launcher,installation.Engine};
                if(installation.Game!=null){
                    files.Add(installation.Game);
                    var gameFolder=Path.GetDirectoryName(installation.Game)!;
                    if((File.GetAttributes(gameFolder)&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException();
                    files.AddRange(Directory.EnumerateFiles(gameFolder,"*.dll").Take(33));
                }
                foreach(var sub in new[]{"","D3D12","dlss"}){
                    var dir=Path.Combine(root,sub);
                    if(!Directory.Exists(dir))continue;
                    if((File.GetAttributes(dir)&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException();
                    files.AddRange(Directory.EnumerateFiles(dir,"*.dll").Take(33));
                }
                // A flat test installation can share a directory with its launcher.
                files=files.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if(files.Count>32)throw new InvalidDataException("Слишком много библиотек.");
                using var digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                long total=0;
                foreach(var path in files.Order(StringComparer.OrdinalIgnoreCase)){
                    LauncherWorkflow.RequireOrdinaryFile(path);
                    var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
                    held.Add(stream);
                    if(stream.Length<=0||stream.Length>512L*1024*1024||(total+=stream.Length)>1024L*1024*1024)
                        throw new InvalidDataException("Размер файла вне допустимых пределов.");
                    digest.AppendData(Encoding.UTF8.GetBytes(path+"\0"));
                    digest.AppendData(SHA256.HashData(stream));
                }
                Digest=Convert.ToHexString(digest.GetHashAndReset());
            }catch{Dispose();throw;}
        }
        public void Dispose(){foreach(var stream in held)stream.Dispose();}
    }
    static bool Approved(string digest){
        if(!File.Exists(Approval))return false;
        LauncherWorkflow.RequireOrdinaryFile(Approval);
        using var file=File.OpenRead(Approval);
        if(file.Length!=64)return false;
        var bytes=new byte[64];file.ReadExactly(bytes);
        return Encoding.ASCII.GetString(bytes)==digest;
    }
    static ProcessStartInfo? StartInfo(string kind,LocalGameFiles.Installation app){
        if(!DesktopApps.LocalGame(kind)||kind==DesktopApps.Gta6&&app.Game==null)return null;
        var info=new ProcessStartInfo(kind==DesktopApps.Vodka?app.Launcher:app.Engine){
            UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(app.Launcher)!
        };
        if(kind==DesktopApps.Gta6){
            // Same as the Windows launcher. Suppress the console, not the presenter.
            info.CreateNoWindow=true;
            info.ArgumentList.Add("run");info.ArgumentList.Add(app.Game!);info.ArgumentList.Add("--execute");
        }else if(app.Game!=null){
            // The GUI's initial directory search cannot see Game next to Launcher.
            // This hint applies to this child only. VODKA retains its saved settings.
            info.Environment["LARP_GAME_DIR"]=Path.GetDirectoryName(app.Game)!;
        }
        return info;
    }
    static bool AlreadyRunning(string name){
        var running=Process.GetProcessesByName(name);
        try{return running.Length!=0;}finally{foreach(var item in running)item.Dispose();}
    }
    internal static async Task<string> Open(string kind,Func<bool> guard,CancellationToken ct,Action<GameProgress>? gameProgress=null){
        if(kind==DesktopApps.Gta6)gameProgress?.Invoke(new(GameStage.Checking));
        var matches=LocalGameFiles.Find();
        if(matches is not [var app]||StartInfo(kind,app) is not {} start)return "missing";
        if(AlreadyRunning("vodka")||AlreadyRunning("vodka-launcher"))return "game-active";
        if(!File.Exists(Approval))return "game-untrusted";
        using var files=new VerifiedFiles(app);
        if(!Approved(files.Digest))return "game-untrusted";
        if(kind==DesktopApps.Gta6){
            if(await LocalGameCache.Prepare(app,files.Digest,guard,ct,gameProgress) is {} failure)return failure;
            if(AlreadyRunning("vodka")||AlreadyRunning("vodka-launcher"))return "game-active";
        }
        ct.ThrowIfCancellationRequested();
        if(!guard()||!GuestUiAutomation.GuestDesktop()||GuestResources.GameRunning()||
            LocalGameFiles.Find() is not [var again]||app!=again||!Approved(files.Digest))return "declined";
        if(kind==DesktopApps.Gta6)gameProgress?.Invoke(new(GameStage.Launching));
        using var child=Process.Start(start);
        if(child==null)return "failed";
        // The child may have taken ownership. Never start it again on an uncertain result.
        if(kind!=DesktopApps.Gta6){
            await Task.Delay(2500);
            return child.HasExited?"game-exited":"opened";
        }
        if(await LocalGameWindow.Wait(child,ct) is {} observation)return observation;
        try{return LocalGameCache.MarkRunning(files.Digest)?"game-first":"game-repeat";}
        catch(Exception e) when(e is not OutOfMemoryException){return "game-no-record";}
    }
    internal static void SelfTest(){
        LocalGameCache.SelfTest();
        LocalGameWindow.SelfTest();
        var test=new LocalGameFiles.Installation(@"D:\Games\Vodka\vodka-launcher.exe",@"D:\Games\Vodka\vodka.exe",
            @"D:\Games\GTA 6\Game\game_scarlett_master.exe");
        var ui=StartInfo(DesktopApps.Vodka,test)!;
        var game=StartInfo(DesktopApps.Gta6,test)!;
        if(ui.UseShellExecute||game.UseShellExecute||ui.ArgumentList.Count!=0||game.FileName!=test.Engine||
           !game.CreateNoWindow||ui.FileName!=test.Launcher||ui.WorkingDirectory!=Path.GetDirectoryName(test.Launcher)||
           !ui.Environment.TryGetValue("LARP_GAME_DIR",out var folder)||folder!=Path.GetDirectoryName(test.Game)||
           StartInfo(DesktopApps.Vodka,test with{Game=null})==null||
           !game.ArgumentList.SequenceEqual(new[]{"run",test.Game!,"--execute"})||
           StartInfo("app-open-anything",test)!=null||StartInfo(DesktopApps.Gta6,test with{Game=null})!=null)
            throw new InvalidOperationException("Local game command boundaries");
        var dir=Directory.CreateTempSubdirectory("f5-game-policy-");
        try{
            string Fixture(string name){var path=Path.Combine(dir.FullName,name);File.WriteAllText(path,"fixture");return path;}
            var entry=new LocalGameFiles.Installation(Fixture("launcher.exe"),Fixture("engine.exe"),Fixture("game.exe"));
            string Read(){using var f=new VerifiedFiles(entry);return f.Digest;}
            var first=Read();
            if(first!=Read())throw new InvalidOperationException("Inconsistent game identity");
            File.AppendAllText(entry.Game!,"different");
            if(first==Read())throw new InvalidOperationException("Game change undetected");
            var next=Read();Fixture("next.dll");
            if(next==Read())throw new InvalidOperationException("Library change undetected");
            var other=Directory.CreateDirectory(Path.Combine(dir.FullName,"Game")).FullName;
            var testGame=Path.Combine(other,"game.exe");
            File.WriteAllText(testGame,"game");
            entry=entry with{Game=testGame};
            var before=Read();
            File.WriteAllText(Path.Combine(other,"extra.dll"),"extra");
            if(before==Read())throw new InvalidOperationException("Game library change undetected");
        }finally{dir.Delete(true);}
    }
}
