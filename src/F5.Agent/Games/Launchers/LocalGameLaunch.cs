using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using F5.Shared;

namespace F5.AgentInternal;

// No path, digest, arguments,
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
        internal static IEnumerable<string> RuntimeFolders(string root){
            yield return root;
            foreach(var dir in new[]{"D3D12","dlss","streamline","dlss-int8","fsr","xess","mods"})yield return Path.Combine(root,dir);
            var sm=Path.Combine(root,"dlss-int8","dlssg_sm86");
            yield return sm;
            foreach(var dir in new[]{"backend","kernels","runtime","sr","rr"})yield return Path.Combine(sm,dir);
        }
        internal static string[] Files(LocalGameFiles.Installation installation){
            var root=Path.GetDirectoryName(installation.Launcher)!;
            var files=new List<string>{installation.Launcher,installation.Engine};
            var directories=RuntimeFolders(root).ToList();
            if(installation.Game!=null){
                files.Add(installation.Game);
                var game=Path.GetDirectoryName(installation.Game)!;
                directories.Add(game);
                directories.AddRange(RuntimeFolders(Path.Combine(game,"bin")));
            }
            // Do not hide inaccessible libraries or collapse ambiguous names.
            // A flat local v1 installation can share the game and client directory.
            foreach(var dir in directories.Distinct(StringComparer.Ordinal)){
                if(OperatingSystem.IsWindows()&&!LocalGameCache.LocalDirectory(dir))continue;
                FileAttributes attributes;
                try{attributes=File.GetAttributes(dir);}
                catch(Exception e) when(e is FileNotFoundException or DirectoryNotFoundException){continue;}
                if((attributes&(FileAttributes.ReparsePoint|FileAttributes.Directory))!=FileAttributes.Directory)
                    throw new InvalidDataException();
                files.AddRange(Directory.EnumerateFiles(dir,"*.dll").Take(65));
                if(files.Count>64)throw new InvalidDataException("Слишком много библиотек.");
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
    internal static LocalGameFiles.Installation? TrustedViceLink(){
        try{
            if(LocalGameFiles.Find() is not [{Game:not null} app])return null;
            using var files=new VerifiedFiles(app);
            ViceLinkPackage.Verify(ViceLinkPackage.Root(app));
            if(!files.Intact())return null;
            return app;
        }catch(Exception e) when(e is not OutOfMemoryException){return null;}
    }
    static ProcessStartInfo? StartInfo(string kind,LocalGameFiles.Installation app){
        if(!DesktopApps.LocalGame(kind)||DesktopApps.IsGta(kind)&&app.Game==null)return null;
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
    internal static bool AlreadyRunning(string name){
        var running=Process.GetProcessesByName(name);
        try{return running.Length!=0;}finally{foreach(var item in running)item.Dispose();}
    }
    internal static bool UsesLan(bool advanced,bool? explicitMultiplayer)=>explicitMultiplayer??advanced;
    internal static async Task<string> Open(string kind,Func<bool> guard,CancellationToken ct,Action<GameProgress>? gameProgress=null,
        GtaLaunchHooks? hooks=null){
        bool advanced=kind==DesktopApps.Gta6Plus;
        if(DesktopApps.IsGta(kind))gameProgress?.Invoke(new(GameStage.Checking));
        var matches=LocalGameFiles.Find();
        if(matches is not [var app]||StartInfo(kind,app) is not {} start)return "missing";
        if(AlreadyRunning("vodka")||AlreadyRunning("vodka-launcher"))return LocalGameCache.BusyReason();
        VerifiedFiles verified;
        try{verified=new VerifiedFiles(app);}
        catch(InvalidDataException){return "game-mismatch";}
        using var files=verified;
        // Keep file integrity checks during preparation without requiring a club reference.
        string? Verify(bool rescan){
            if(rescan&&(LocalGameFiles.Find() is not [var current]||current!=app||!files.Intact()))return "game-mismatch";
            return null;
        }
        if(Verify(true) is {} issue)return issue;
        var maintenance=await VodkaSetup.Check(app,kind,ct);
        bool play=DesktopApps.IsGta(kind)&&maintenance==null;
        if(maintenance!=null)start=StartInfo(DesktopApps.Vodka,app)!;
        bool Idle()=>!AlreadyRunning("vodka")&&!AlreadyRunning("vodka-launcher");
        bool Ready()=>guard()&&GuestUiAutomation.GuestDesktop();
        if(!Idle())return LocalGameCache.BusyReason();
        bool Allowed()=>Ready()&&Idle()&&Verify(true)==null;
        GtaLanPolicy? policy=null;
        bool lan=false;
        if(play){
            if(hooks==null)return "game-setup";
            try{
                if(await hooks.Begin() is {} blocked)return blocked;
                // Legacy administrative jobs retain their existing behaviour. The guest
                // portal explicitly separates solo from multiplayer, independent of save mode.
                if(UsesLan(advanced,hooks.Multiplayer)){
                    policy=await hooks.Lan();
                    lan=policy?.ViceLink==true;
                    if(hooks.Multiplayer==true&&!lan)return "game-lan";
                    if(lan)await ViceLinkPackage.Ensure(app,Allowed,ct);
                }
            }catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
            catch(Exception e) when(e is not OutOfMemoryException){return "game-lan";}
        }
        if(play&&advanced){
            start=StartInfo(DesktopApps.Vodka,app)!;
            start.ArgumentList.Add("--play");
        }
        if(VodkaProfile.Apply(app,start,Allowed,lan) is {} problem)return problem;
        if(play){
            if(await LocalGameCache.Prepare(app,files.Digest,guard,Verify,ct,gameProgress) is {} failure)return failure;
            if(!Idle())return LocalGameCache.BusyReason();
        }
        ct.ThrowIfCancellationRequested();
        if(!Ready())return "declined";
        GtaPlaySession? prepared=null;
        if(play){
            try{
                prepared=await hooks!.Prepare(start);
                if(prepared==null)return "game-setup";
            }
            catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
            catch(Exception e) when(e is not OutOfMemoryException){return "game-saves";}
        }
        using var session=prepared;
        if(play)gameProgress?.Invoke(new(GameStage.Launching));
        if(Verify(true) is {} changed)return changed;
        if(!Ready()||!Idle())return "declined";
        ct.ThrowIfCancellationRequested();
        if(play&&!VodkaProfile.Confirmed(app,start,lan))return "game-profile";
        if(lan){
            // A room launch may never quietly fall back to solo after a late policy change.
            if(hooks?.Multiplayer==true){
                try{
                    policy=await hooks.Lan();
                    if(policy?.ViceLink!=true)return "game-lan";
                }
                catch(Exception e) when(e is not OutOfMemoryException){return "game-lan";}
                ct.ThrowIfCancellationRequested();
                if(!Ready()||!Idle()||Verify(true)!=null)return "declined";
            }
            ViceLinkPackage.Verify(ViceLinkPackage.Root(app));
            // Do not touch mp.ini during setup or shader warm-up. It belongs to the interactive client.
            bool ClientIdle()=>Idle()&&!AlreadyRunning(Path.GetFileNameWithoutExtension(app.Game!));
            if(!ClientIdle())return LocalGameCache.BusyReason();
            try{
                ViceLinkMenu.Apply(app,policy?.ViceLinkLanguage,()=>!ct.IsCancellationRequested&&Allowed()&&ClientIdle());
            }catch(Exception e) when(e is not OutOfMemoryException){
                ct.ThrowIfCancellationRequested();
                return ClientIdle()?"game-lan":LocalGameCache.BusyReason();
            }
            ct.ThrowIfCancellationRequested();
            if(!Ready()||!ClientIdle()||Verify(true)!=null)return "declined";
        }
        var child=Process.Start(start);
        if(child==null)return "failed";
        // Once started, never repeat a launcher invocation or touch slots while the engine runs.
        if(!play){
            using(child){
                // The built-in updater needs to replace the approved files. This
                // run never proceeds from servicing straight into an unverified game.
                files.Dispose();
                if(maintenance!=null)return await VodkaSetup.Finish(child,maintenance,()=>Ready()&&Verify(false)==null,ct);
                await Task.Delay(2500,ct);
                return child.HasExited?"game-exited":"opened";
            }
        }
        // Observe the verified installation from the actual root process for both launch modes.
        // A launcher/engine exit alone is not proof that its game descendant has stopped.
        var observation=new LocalGameWindow.Observation(child,app,advanced);
        bool observed=false;
        try{
            if(!await observation.Wait(ct))return "game-window-unconfirmed";
            observed=true;
            try{
                bool first=LocalGameCache.MarkRunning(files.Digest);
                return advanced?(first?"plus-first":"plus-repeat"):(first?"game-first":"game-repeat");
            }
            catch(Exception e) when(e is not OutOfMemoryException){return "game-no-record";}
        }finally{
            if(session==null)observation.Dispose();
            else session.Follow(observation,observed);
        }
    }
    internal static void SelfTest(){
        if(UsesLan(true,false)||UsesLan(false,false)||!UsesLan(true,true)||!UsesLan(false,true)||
            !UsesLan(true,null)||UsesLan(false,null))throw new Exception("Solo, multiplayer and legacy route isolation");
        GuestLanPreparationResult.SelfTest();
        GuestGtaLaunch.SelfTest();
        GtaSaveSlots.SelfTest();
        GtaProgressClient.SelfTest().GetAwaiter().GetResult();
        VodkaProfile.SelfTest();
        ViceLinkPackage.DownloadSelfTest().GetAwaiter().GetResult();
        ViceLinkMenu.SelfTest();
        ViceLinkHost.SelfTest();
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
