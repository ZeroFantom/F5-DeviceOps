using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using F5.Shared;

namespace F5.AgentInternal;

// Local approval or a live club reference is required. No path, digest, arguments,
// download or permission can be supplied by a job. Never use Explorer or elevation.
internal static class LocalGameLaunch {
    const string Marker="local-game-v1.sha256";
    internal static string ApprovalRoot=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        "F5-DeviceOps-GameTrust");
    internal static string SavedApproval=>Path.Combine(ApprovalRoot,Marker);
    internal static string LegacyApproval=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        "F5-DeviceOps-Agent",Marker);
    // Only the live v1 marker is eligible. A backup might hold a revoked grant.
    internal static string Approval=>File.Exists(SavedApproval)?SavedApproval:LegacyApproval;
    internal sealed class VerifiedFiles : IDisposable {
        readonly List<FileStream> held=new();
        readonly LocalGameFiles.Installation app;
        readonly string[] paths;
        internal string Digest {get;}
        internal string? ClubDigest {get;}
        internal static string[] Files(LocalGameFiles.Installation installation){
            var root=Path.GetDirectoryName(installation.Launcher)!;
            var files=new List<string>{installation.Launcher,installation.Engine};
            var directories=new List<string>{root,Path.Combine(root,"D3D12"),Path.Combine(root,"dlss")};
            if(installation.Game!=null){
                files.Add(installation.Game);
                directories.Add(Path.GetDirectoryName(installation.Game)!);
            }
            // Do not hide inaccessible libraries or collapse ambiguous names.
            // A flat local v1 installation can share the game and client directory.
            foreach(var dir in directories.Distinct(StringComparer.Ordinal)){
                FileAttributes attributes;
                try{attributes=File.GetAttributes(dir);}
                catch(Exception e) when(e is FileNotFoundException or DirectoryNotFoundException){continue;}
                if((attributes&(FileAttributes.ReparsePoint|FileAttributes.Directory))!=FileAttributes.Directory)
                    throw new InvalidDataException();
                files.AddRange(Directory.EnumerateFiles(dir,"*.dll").Take(33));
                if(files.Count>32)throw new InvalidDataException("Слишком много библиотек.");
            }
            if(files.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=files.Count)throw new InvalidDataException();
            return files.Order(StringComparer.OrdinalIgnoreCase).ToArray();
        }
        // The open read-only handles prevent replacing a verified file. A
        // directory rescan is still necessary to detect newly inserted DLLs.
        internal bool Intact(){
            try{
                if(held.Count!=paths.Length||!paths.SequenceEqual(Files(app)))return false;
                foreach(var path in paths)LauncherWorkflow.RequireOrdinaryFile(path);
                return held.All(file=>LocalGameCache.SingleLink(file.SafeFileHandle));
            }catch(Exception e) when(e is not OutOfMemoryException){return false;}
        }
        internal VerifiedFiles(LocalGameFiles.Installation installation){
            try{
                app=installation;
                paths=Files(app);
                var hashes=new Dictionary<string,byte[]>(StringComparer.Ordinal);
                using var digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                long total=0;
                foreach(var path in paths){
                    LauncherWorkflow.RequireOrdinaryFile(path);
                    var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
                    held.Add(stream);
                    if(!LocalGameCache.SingleLink(stream.SafeFileHandle))throw new InvalidDataException();
                    if(stream.Length<=0||stream.Length>512L*1024*1024||(total+=stream.Length)>1024L*1024*1024)
                        throw new InvalidDataException("Размер файла вне допустимых пределов.");
                    var hash=SHA256.HashData(stream);
                    hashes.Add(path,hash);
                    digest.AppendData(Encoding.UTF8.GetBytes(path+"\0"));
                    digest.AppendData(hash);
                }
                Digest=Convert.ToHexString(digest.GetHashAndReset());
                ClubDigest=ClubGameTrust.Portable(app,hashes);
                if(!Intact())throw new InvalidDataException("Изменился набор файлов.");
            }catch{Dispose();throw;}
        }
        public void Dispose(){foreach(var stream in held)stream.Dispose();}
    }
    static bool Approved(string digest){
        try{
            var marker=Approval;
            if(!File.Exists(marker))return false;
            LauncherWorkflow.RequireOrdinaryFile(marker);
            using var file=File.OpenRead(marker);
            if(file.Length!=64)return false;
            var bytes=new byte[64];file.ReadExactly(bytes);
            return Encoding.ASCII.GetString(bytes)==digest;
        }catch(Exception e) when(e is IOException or InvalidDataException or UnauthorizedAccessException){return false;}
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
        var club=ClubGameTrust.Current;
        if(!File.Exists(Approval)&&club==null)return "game-untrusted";
        VerifiedFiles verified;
        try{verified=new VerifiedFiles(app);}
        catch(InvalidDataException){return "game-mismatch";}
        using var files=verified;
        bool local=Approved(files.Digest);
        if(!local&&(club==null||club.Digest!=files.ClubDigest))return "game-mismatch";
        // Bind the job to one authorization source. A replacement grant cannot
        // revive a revoked preparation. History and cache keys remain local v1.
        string? Verify(bool rescan){
            if(rescan&&(LocalGameFiles.Find() is not [var current]||current!=app||!files.Intact()))return "game-mismatch";
            return (local?Approved(files.Digest):club!=null&&club==ClubGameTrust.Current)?null:"game-untrusted";
        }
        if(Verify(true) is {} issue)return issue;
        if(kind==DesktopApps.Gta6){
            if(await LocalGameCache.Prepare(app,files.Digest,guard,Verify,ct,gameProgress) is {} failure)return failure;
            if(AlreadyRunning("vodka")||AlreadyRunning("vodka-launcher"))return "game-active";
        }
        ct.ThrowIfCancellationRequested();
        if(!guard()||!GuestUiAutomation.GuestDesktop()||GuestResources.GameRunning())return "declined";
        if(kind==DesktopApps.Gta6)gameProgress?.Invoke(new(GameStage.Launching));
        if(Verify(true) is {} changed)return changed;
        ct.ThrowIfCancellationRequested();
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
        ClubGameTrust.SelfTest();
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
            // Preserve the old absolute v1 marker and therefore old preparation
            // receipts even after adding the separate portable reference.
            using var previous=new MemoryStream();
            foreach(var path in new[]{entry.Engine,entry.Game!,entry.Launcher}){
                previous.Write(Encoding.UTF8.GetBytes(path+"\0"));
                previous.Write(SHA256.HashData(Encoding.UTF8.GetBytes("fixture")));
            }
            if(first!=Convert.ToHexString(SHA256.HashData(previous.ToArray())))throw new Exception("Local v1 digest changed");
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
