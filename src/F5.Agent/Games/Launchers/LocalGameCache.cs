using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using F5.Shared;
using Microsoft.Win32.SafeHandles;

namespace F5.AgentInternal;

// Only receipts live here. The engine owns its shader cache and may reuse it.
internal static class LocalGameCache {
    static readonly TimeSpan Budget=TimeSpan.FromMinutes(60);
    static int preparingPid;
    // Only the Agent that owns the preparation job can exclude that child
    // from its own desktop guard. A separate installer Worker still sees it.
    internal static bool OwnPreparation(int pid)=>pid>0&&Volatile.Read(ref preparingPid)==pid;
    sealed class PreparationScope:IDisposable{
        int pid;
        internal void Attach(int value){
            if(value<=0||pid!=0||Interlocked.CompareExchange(ref preparingPid,value,0)!=0)
                throw new InvalidOperationException("Shader preparation already active");
            pid=value;
        }
        public void Dispose(){
            if(pid!=0)Interlocked.CompareExchange(ref preparingPid,0,pid);
            pid=0;
        }
    }
    static bool Valid(string digest)=>digest is {Length:64}&&digest.All(Uri.IsHexDigit);
    static string Key(string digest,string user,string drivers)=>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("prepare-shaders-v1\0"+digest+"\0"+user+"\0"+drivers)));
    static string User(){
        using var identity=WindowsIdentity.GetCurrent();
        return identity.User?.Value??throw new InvalidOperationException();
    }
    static string Drivers(){
        using var query=new ManagementObjectSearcher(new ManagementScope(@"root\CIMV2"),
            new ObjectQuery("SELECT PNPDeviceID,DriverVersion FROM Win32_VideoController"),
            new System.Management.EnumerationOptions{Timeout=TimeSpan.FromSeconds(5),Rewindable=false});
        using var result=query.Get();
        var devices=new List<string>();
        foreach(ManagementObject item in result)using(item){
            if(item["PNPDeviceID"] is string {Length:>0} id&&item["DriverVersion"] is string {Length:>0} version)
                devices.Add(id+"\0"+version);
        }
        if(devices.Count==0)throw new IOException("GPU identity unavailable");
        devices.Sort(StringComparer.Ordinal);
        return string.Join("\n",devices);
    }
    const string PreparationLock="prepare.lock";

    /// <summary>Уточняет причину уже заблокированного запуска. Существование файла само по себе не означает прогрев.</summary>
    internal static string BusyReason(){
        if(Volatile.Read(ref preparingPid)>0)return "cache-busy";
        try{
            var path=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "F5-DeviceOps","game-receipts",PreparationLock);
            if(!SoftwareInventory.LocalPath(path,false))return "game-active";
            using var probe=File.OpenHandle(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        }catch(IOException e) when((e.HResult&0xffff) is 32 or 33){return "cache-busy";}
        catch(Exception e) when(e is not OutOfMemoryException){ /* Нельзя доказать наличие прогрева. */ }
        return "game-active";
    }

    static string Folder(){
        var dir=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if(!SoftwareInventory.LocalPath(dir,true))throw new IOException();
        foreach(var part in new[]{"F5-DeviceOps","game-receipts"}){
            dir=Path.Combine(dir,part);
            Directory.CreateDirectory(dir);
            if(!SoftwareInventory.LocalPath(dir,true))throw new IOException();
        }
        return dir;
    }
    // Check each existing component before descending. A missing cache can be
    // created by the engine, but an inaccessible or redirected one is unsafe.
    internal static bool LocalDirectory(string path){
        if(path.Length<3||!char.IsAsciiLetter(path[0])||path[1]!=':'||path[2]!='\\'||path.IndexOf(':',2)>=0||
           !string.Equals(Path.GetFullPath(path),path,StringComparison.OrdinalIgnoreCase)||
           new DriveInfo(path[..3]).DriveType!=DriveType.Fixed)throw new InvalidDataException();
        var dir=path[..3];
        foreach(var part in path[3..].Split('\\',StringSplitOptions.RemoveEmptyEntries)){
            if(part.EndsWith('.')||part.EndsWith(' '))throw new InvalidDataException();
            dir=Path.Combine(dir,part);
            FileAttributes attr;
            try{attr=File.GetAttributes(dir);}
            catch(FileNotFoundException){return false;}
            catch(DirectoryNotFoundException){return false;}
            if((attr&(FileAttributes.Directory|FileAttributes.ReparsePoint|FileAttributes.Device))!=FileAttributes.Directory)
                throw new InvalidDataException();
        }
        return true;
    }
    static string ShaderFolder(string engine,string? configured,string local){
        var portable=Path.Combine(Path.GetDirectoryName(engine)!,"cache");
        var root=!string.IsNullOrEmpty(configured)?configured:
            LocalDirectory(portable)?portable:Path.Combine(local,"larp","cache");
        return Path.Combine(root,"shaders");
    }
    internal static string ShaderFolder(LocalGameFiles.Installation app)=>ShaderFolder(app.Engine,
        Environment.GetEnvironmentVariable("LARP_CACHE_DIR"),Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
    [StructLayout(LayoutKind.Sequential)]
    struct FileStandardInfo {public long Allocated,Length;public uint Links;public byte DeletePending,Directory;}
    [DllImport("kernel32.dll",ExactSpelling=true)]
    static extern bool GetFileInformationByHandleEx(SafeFileHandle file,int kind,out FileStandardInfo info,uint size);
    internal static bool SingleLink(SafeFileHandle file)=>!OperatingSystem.IsWindows()||SingleLink(file,out _);
    static bool SingleLink(SafeFileHandle file,out FileStandardInfo info)=>
        GetFileInformationByHandleEx(file,1,out info,(uint)Marshal.SizeOf<FileStandardInfo>())&&
        info is {Links:1,Directory:0,DeletePending:0};
    static bool ShaderFile(string path){
        if(!SoftwareInventory.LocalPath(path,false))return false;
        using var file=File.OpenHandle(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite);
        if(!SingleLink(file,out var info))return false;
        // VODKA 0.9.1 shader_cache.rs: header, DXIL, at least 21 metadata words, digest.
        // This is a presence check. The engine validates the full entry against its key.
        Span<byte> header=stackalloc byte[16]; // Include the DXIL container signature.
        if(RandomAccess.Read(file,header,0)!=header.Length||!header[..4].SequenceEqual("VSH5"u8)||
           !header[12..].SequenceEqual("DXBC"u8))return false;
        var stage=System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(header[4..]);
        var size=System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(header[8..]);
        return stage<8&&size>=4&&size<=info.Length-12-21*4-32;
    }
    static bool HasShaders(string path){
        if(!LocalDirectory(path))return false;
        static bool HexName(string item,int length){
            var name=Path.GetFileName(item);
            return name.Length==length&&name.All(char.IsAsciiHexDigitLower);
        }
        // cache.rs splits a 64-character lowercase key after its first two digits.
        var options=new System.IO.EnumerationOptions{
            AttributesToSkip=FileAttributes.ReparsePoint|FileAttributes.Device,IgnoreInaccessible=false};
        return Directory.EnumerateDirectories(path,"*",options).Where(dir=>HexName(dir,2))
            .SelectMany(dir=>Directory.EnumerateFiles(dir,"*",options)).Where(file=>HexName(file,62))
            .Take(512).Any(ShaderFile);
    }
    static string? Read(string file){
        if(!File.Exists(file))return null;
        LauncherWorkflow.RequireOrdinaryFile(file);
        using var input=File.OpenRead(file);
        if(input.Length>4096)throw new InvalidDataException();
        using var reader=new StreamReader(input);
        return reader.ReadToEnd();
    }
    static void Write(string file,string text){
        var temp=file+"."+Guid.NewGuid().ToString("N");
        using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
            output.Write(Encoding.UTF8.GetBytes(text));
            output.Flush(true);
        }
        File.Move(temp,file,true);
    }
    static ProcessStartInfo StartInfo(LocalGameFiles.Installation app){
        var game=Path.GetDirectoryName(app.Game??throw new InvalidDataException())!;
        var start=new ProcessStartInfo(app.Engine){
            WorkingDirectory=Path.GetDirectoryName(app.Engine)!,UseShellExecute=false,CreateNoWindow=true
        };
        start.ArgumentList.Add("prepare-shaders");
        start.ArgumentList.Add(game);
        start.ArgumentList.Add("--pipelines");
        return start;
    }

    /// <summary>Даёт дочерним процессам прогрева до пяти секунд на выход в пределах общего бюджета. Любое сомнение останавливает запуск.</summary>
    static async Task<string?> WaitForWorkers(Func<bool?> empty,Func<CancellationToken,Task> pause,CancellationToken stop){
        const int attempts=20;
        for(var i=0;;i++){
            stop.ThrowIfCancellationRequested();
            switch(empty()){
                case true:return null;
                case null:return "cache-failed";
                case false when i>=attempts:return "cache-busy";
            }
            await pause(stop).ConfigureAwait(false);
        }
    }

    [StructLayout(LayoutKind.Sequential)] struct IoCounters {
        public ulong Reads,Writes,Other,ReadBytes,WrittenBytes,OtherBytes;
    }
    [DllImport("kernel32.dll",ExactSpelling=true)]
    static extern bool GetProcessIoCounters(SafeProcessHandle process,out IoCounters counters);
    internal static async Task<string?> Prepare(LocalGameFiles.Installation app,string digest,Func<bool> guard,Func<bool,string?> verify,CancellationToken ct,Action<GameProgress>? gameProgress=null){
        bool Allowed()=>!ct.IsCancellationRequested&&GuestUiAutomation.GuestDesktop()&&guard();
        try{
            if(app.Game==null||!Valid(digest)||!Allowed())return "declined";
            if(verify(false) is {} revoked)return revoked;
            var dir=Folder();
            var mutex=Path.Combine(dir,PreparationLock);
            if(File.Exists(mutex))LauncherWorkflow.RequireOrdinaryFile(mutex);
            FileStream lease;
            try{lease=new FileStream(mutex,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);}
            catch(IOException e) when((e.HResult&0xffff) is 32 or 33){return "cache-busy";}
            using(lease){
                var drivers=Drivers();
                var shaders=ShaderFolder(app);
                var id=Key(digest,User(),drivers+"\0"+shaders);
                var receipt=Path.Combine(dir,id+".ready");
                if(!Allowed())return "declined";
                if(Read(receipt)==id&&HasShaders(shaders)){
                    if(verify(true) is {} stale)return stale;
                    gameProgress?.Invoke(new(GameStage.Cached));
                    return null;
                }
                // The caller holds VerifiedFiles through preparation and launch.
                // Keep the child excluded from our own desktop checks through
                // the final verification and cleanup, including early returns.
                using var preparation=new PreparationScope();
                using var job=new OwnedProcessJob();
                if(!Allowed())return "declined";
                using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
                deadline.CancelAfter(Budget);
                if(verify(true) is {} changed)return changed;
                deadline.Token.ThrowIfCancellationRequested();
                var start=StartInfo(app);
                VodkaProfile.Prepare(app,start);
                using var child=job.Start(start);
                using var stop=deadline.Token.Register(job.Dispose);
                var elapsed=Stopwatch.StartNew();
                preparation.Attach(child.Id);
                while(!child.HasExited){
                    if(!Allowed())return "declined";
                    // Leaving this scope closes the private kill-on-close job.
                    if(verify(false) is {} withdrawn)return withdrawn;
                    if(gameProgress!=null){
                        var sampled=GetProcessIoCounters(child.SafeHandle,out var counters);
                        gameProgress(new(GameStage.Preparing,(int)elapsed.Elapsed.TotalSeconds,
                            sampled&&counters.ReadBytes<=long.MaxValue?(long)counters.ReadBytes:null,
                            sampled&&counters.WrittenBytes<=long.MaxValue?(long)counters.WrittenBytes:null));
                    }
                    await Task.Delay(1000,deadline.Token).ConfigureAwait(false);
                }
                if(!Allowed())return "declined";
                if(verify(false) is {} lost)return lost;
                if(child.ExitCode!=0)return "cache-failed";
                // Closing a kill-on-close job is asynchronous. Do not release the lease, write a receipt or
                // race the next process scan while the engine's own preparation helpers are still active.
                if(await WaitForWorkers(job.EmptyAfterStart,token=>Task.Delay(250,token),deadline.Token) is {} blocked)
                    return blocked;
                if(deadline.IsCancellationRequested||Drivers()!=drivers||
                   ShaderFolder(app)!=shaders||!HasShaders(shaders))return "cache-failed";
                if(!Allowed())return "declined";
                if(verify(true) is {} replaced)return replaced;
                deadline.Token.ThrowIfCancellationRequested();
                Write(receipt,id);
                return null;
            }
        }catch(OperationCanceledException){return ct.IsCancellationRequested?"declined":"cache-failed";}
        catch(Exception e) when(e is not OutOfMemoryException){return ct.IsCancellationRequested?"declined":"cache-failed";}
    }

    sealed record Starts(long Count,DateTimeOffset FirstUtc,DateTimeOffset LastUtc);
    static Starts Next(Starts? old,DateTimeOffset now)=>new(checked((old?.Count??0)+1),old?.FirstUtc??now,now);
    internal static bool MarkRunning(string digest){
        if(!Valid(digest))throw new InvalidDataException();
        var file=Path.Combine(Folder(),Key(digest,User(),"launches")+".json");
        var mutex=file+".lock";
        if(File.Exists(mutex))LauncherWorkflow.RequireOrdinaryFile(mutex);
        using var lease=new FileStream(mutex,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        Starts? previous=null;
        if(Read(file) is {} text){
            previous=JsonSerializer.Deserialize<Starts>(text);
            if(previous is not {Count:>0}||previous.FirstUtc==default)throw new InvalidDataException();
        }
        var next=Next(previous,DateTimeOffset.UtcNow);
        Write(file,JsonSerializer.Serialize(next));
        return previous==null;
    }

    internal static void SelfTest(){
        using(var scope=new PreparationScope()){
            scope.Attach(123);
            using var other=new PreparationScope();
            try{other.Attach(124);throw new Exception("Overlapping shader preparation");}
            catch(InvalidOperationException){}
            if(BusyReason()!="cache-busy"||!OwnPreparation(123)||OwnPreparation(124)||!UpdateSessionGuard.IsGame("VODKA")||
                !UpdateSessionGuard.IsGame("game_scarlett_master")||UpdateSessionGuard.IsGame("vodka-launcher"))
                throw new InvalidOperationException("Game and preparation process isolation");
        }
        if(OwnPreparation(0)||OwnPreparation(123))throw new InvalidOperationException("Stale preparation process");
        static (string? Error,int Pauses) Drain(params bool?[] snapshots){
            var n=0;
            var error=WaitForWorkers(()=>snapshots[Math.Min(n,snapshots.Length-1)],
                _=>{n++;return Task.CompletedTask;},CancellationToken.None).GetAwaiter().GetResult();
            return (error,n);
        }
        if(Drain(true)!=(null,0)||Drain(false,false,true)!=(null,2)||
           Drain(false)!=("cache-busy",20)||Drain(false,null,true)!=("cache-failed",1))
            throw new InvalidOperationException("Preparation job must empty before writing a receipt");
        try{
            WaitForWorkers(()=>true,_=>Task.CompletedTask,new CancellationToken(true)).GetAwaiter().GetResult();
            throw new InvalidOperationException("Cancelled preparation accepted");
        }catch(OperationCanceledException){}
        var app=new LocalGameFiles.Installation(Path.Combine("Launcher","Vodka","vodka-launcher.exe"),
            Path.Combine("Launcher","Vodka","vodka.exe"),Path.Combine("GTA 6","Game","game_scarlett_master.exe"));
        var info=StartInfo(app);
        if(info.UseShellExecute||!info.CreateNoWindow||info.FileName!=app.Engine||
           info.WorkingDirectory!=Path.GetDirectoryName(app.Engine)||!info.ArgumentList.SequenceEqual(
               new[]{"prepare-shaders",Path.Combine("GTA 6","Game"),"--pipelines"}))throw new Exception("Shader invocation");
        string digest=new('A',64),id=Key(digest,"a","GPU-1");
        var first=Next(null,DateTimeOffset.UnixEpoch);
        var second=Next(first,first.FirstUtc.AddSeconds(1));
        if(!Valid(digest)||Valid("../")||id!=Key(digest,"a","GPU-1")||id==Key(digest,"b","GPU-1")||
           id==Key(digest,"a","GPU-2")||id==Key(new string('B',64),"a","GPU-1")||
           first.Count!=1||second.Count!=2||second.FirstUtc!=first.FirstUtc||second.LastUtc<=first.LastUtc)
            throw new Exception("Shader identity or launch history");
        if(OperatingSystem.IsWindows()){
            var temp=Directory.CreateTempSubdirectory("f5-shaders-");
            try{
                var root=temp.FullName;
                var engine=Path.Combine(root,"vodka.exe");
                var portable=Path.Combine(root,"cache");
                if(ShaderFolder(engine,null,root)!=Path.Combine(root,"larp","cache","shaders"))
                    throw new InvalidOperationException("Default shader cache");
                Directory.CreateDirectory(portable);
                var path=ShaderFolder(engine,null,root);
                if(path!=Path.Combine(portable,"shaders")||HasShaders(path)||
                   ShaderFolder(engine,root,root)!=Path.Combine(root,"shaders"))
                    throw new InvalidOperationException("Portable shader cache");
                Directory.CreateDirectory(path);
                var pending=Directory.CreateDirectory(Path.Combine(path,"prep-inflight","offline")).FullName;
                File.WriteAllText(Path.Combine(pending,"recovery"),"pending");
                File.WriteAllText(Path.Combine(path,"prep-crashes.log"),"failed");
                if(HasShaders(path))throw new InvalidOperationException("Shader diagnostics counted as cache");
                var bucket=Directory.CreateDirectory(Path.Combine(path,"0a")).FullName;
                var file=Path.Combine(bucket,new string('b',62));
                File.WriteAllText(file,"");
                if(HasShaders(path))throw new InvalidOperationException("Empty shader");
                var sample=new byte[132];
                "VSH5"u8.CopyTo(sample);
                sample[4]=7;
                sample[8]=4;
                "DXBC"u8.CopyTo(sample.AsSpan(12));
                File.WriteAllBytes(file,sample[..11]);
                if(HasShaders(path))throw new InvalidOperationException("Truncated shader header");
                File.WriteAllBytes(file,sample[..^1]);
                if(HasShaders(path))throw new InvalidOperationException("Truncated shader body");
                sample[12]=0;
                File.WriteAllBytes(file,sample);
                if(HasShaders(path))throw new InvalidOperationException("Invalid shader container");
                sample[12]=(byte)'D';
                File.WriteAllBytes(Path.Combine(bucket,".tmp-1-1"),sample);
                File.WriteAllBytes(Path.Combine(pending,Path.GetFileName(file)),sample);
                if(HasShaders(path))throw new InvalidOperationException("Temporary shader counted as cache");
                File.WriteAllBytes(file,sample);
                if(!HasShaders(path))throw new InvalidOperationException("Shader not detected");
                File.Delete(file);
                if(HasShaders(path))throw new InvalidOperationException("Removed shader");
            }finally{temp.Delete(true);}
        }
        Console.WriteLine("PASS: shader arguments, cache location and contents, user, GPU driver, build and first launch");
    }
}
