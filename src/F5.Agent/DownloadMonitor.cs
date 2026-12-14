using F5.Shared;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Channels;

namespace F5.AgentInternal;

internal sealed class DownloadMonitor
{
    [DllImport("shell32.dll")]
    static extern int SHGetKnownFolderPath(ref Guid folder,uint flags,IntPtr token,out IntPtr path);
    static string? Downloads()
    {
        Guid folder=new("374DE290-123F-4565-9164-39C4925E467B");
        if(SHGetKnownFolderPath(ref folder,0,IntPtr.Zero,out var ptr)!=0)return null;
        try{
            var path=Marshal.PtrToStringUni(ptr);
            return path!=null && Path.IsPathFullyQualified(path) && !path.StartsWith(@"\\") &&
                new DriveInfo(Path.GetPathRoot(path)!).DriveType==DriveType.Fixed ? path:null;
        }finally{Marshal.FreeCoTaskMem(ptr);}
    }

    readonly Channel<(string File,DownloadMatch? Completed)> changes=Channel.CreateBounded<(string,DownloadMatch?)>(512);
    readonly Dictionary<string,DownloadMatch> pending=[];
    readonly HashSet<string> sent=[];
    FileSystemWatcher Watch(string path)
    {
        var watcher=new FileSystemWatcher(path){NotifyFilter=NotifyFilters.FileName|NotifyFilters.Size|NotifyFilters.LastWrite};
        watcher.Renamed+=(_,e)=>{
            // Collect only file metadata immediately, even if the user moves the completed file before delivery.
            var completed=DownloadRules.Temporary(e.OldName)?Inspect(e.FullPath,true):null;
            changes.Writer.TryWrite((e.FullPath,completed));
        };
        watcher.Created+=(_,e)=>changes.Writer.TryWrite((e.FullPath,null));
        watcher.Changed+=(_,e)=>changes.Writer.TryWrite((e.FullPath,null));
        watcher.Error+=(_,_)=>changes.Writer.TryWrite(("",null));
        try{watcher.EnableRaisingEvents=true;return watcher;}
        catch{watcher.Dispose();throw;}
    }

    volatile DownloadNameIndex? additional;
    DownloadMatch? Inspect(string file,bool browser)
    {
        try{
            if(DownloadRules.Classify(Path.GetFileName(file),browser,additional) is not {} rule)return null;
            var info=new FileInfo(file);
            if(!info.Exists||info.Length==0||(info.Attributes&FileAttributes.ReparsePoint)!=0)return null;
            var now=DateTimeOffset.UtcNow;
            var at=new DateTimeOffset(info.CreationTimeUtc);
            if(!browser&&(at<now.AddDays(-1)||at>now.AddMinutes(5)))return null;
            // LastWriteTime and length can change repeatedly during a single download.
            var key=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{info.Name.ToUpperInvariant()}|{at.UtcTicks}")));
            return new(key,rule,info.Extension.ToLowerInvariant(),browser?now:at,browser);
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException){return null;}
    }

    void Observe(DownloadMatch? match)
    {
        if(match==null||sent.Contains(match.Key)||pending.Count>=256)return;
        if(!pending.ContainsKey(match.Key)||match.BrowserRename)pending[match.Key]=match;
    }

    void Scan(string path,CancellationToken ct)
    {
        foreach(var file in Directory.EnumerateFiles(path)){
            ct.ThrowIfCancellationRequested();
            Observe(Inspect(file,false));
        }
    }

    internal async Task Run(Func<DownloadMatch,Task<bool>> report,Func<Task<DownloadName[]?>> readRules,CancellationToken ct)
    {
        FileSystemWatcher? watcher=null;
        var nextScan=DateTimeOffset.MinValue;
        var nextSync=DateTimeOffset.MinValue;
        DownloadName[] lastNames=[];
        Task<DownloadName[]?>? sync=null;
        try{
            while(!ct.IsCancellationRequested){
                // Never block filesystem events or delivery on a slow server or an older Service.
                if(sync==null&&DateTimeOffset.UtcNow>=nextSync){
                    nextSync=DateTimeOffset.UtcNow.AddMinutes(1);
                    sync=readRules();
                }
                if(sync is {IsCompleted:true}){
                    try{
                        if(await sync is {} names&&!lastNames.SequenceEqual(names)){
                            additional=new DownloadNameIndex(names);
                            lastNames=names;
                            nextScan=DateTimeOffset.MinValue;
                        }
                    }catch(Exception) when(!ct.IsCancellationRequested){/* retain the last good names */}
                    sync=null;
                }
                if(DateTimeOffset.UtcNow>=nextScan){
                    nextScan=DateTimeOffset.UtcNow.AddMinutes(1);
                    try{
                        var path=Downloads();
                        if(path!=watcher?.Path || !Directory.Exists(path)){
                            watcher?.Dispose();watcher=null;
                        }
                        if(path!=null&&Directory.Exists(path)){
                            try{watcher??=Watch(path);}
                            finally{Scan(path,ct);}
                        }
                    }catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException or System.ComponentModel.Win32Exception){
                        watcher?.Dispose();watcher=null;
                    }
                }
                for(int i=0;i<512&&changes.Reader.TryRead(out var entry);i++){
                    if(entry.File.Length==0){watcher?.Dispose();watcher=null;nextScan=DateTimeOffset.MinValue;continue;}
                    Observe(entry.Completed??Inspect(entry.File,false));
                }
                bool retry=false;
                foreach(var item in pending.Values.Take(4).ToArray()){
                    if(item.At<DateTimeOffset.UtcNow.AddDays(-1)){pending.Remove(item.Key);continue;}
                    try{retry=!await report(item);}
                    catch(Exception) when(!ct.IsCancellationRequested){retry=true;}
                    if(retry)break;
                    pending.Remove(item.Key);
                    if(sent.Count>=2048)sent.Clear();
                    sent.Add(item.Key);
                }
                await Task.Delay(retry?15000:1500,ct);
            }
        }finally{watcher?.Dispose();}
    }

    internal static async Task SelfTest()
    {
        foreach(var name in new[]{"loader.exe","gamesense.exe","Dota 2.pdf","Neverlose.exe.crdownload",
            "CS2 anti-cheat.zip","umbrella.exe","CS2.7z","aimware.png","melonity.zip.part","steam.exe"})
            if(DownloadRules.Classify(name)!=null)throw new Exception(name);
        foreach(var name in new[]{"DOTA 2 - map_hack.7z","КС 2 чит (1).rar","NixwareLoader.dll","MelonitySetup.exe","Ambrella.zip","Umbrella_Loader (1).exe","Dota2-Umbrella.rar"})
            if(DownloadRules.Describe(DownloadRules.Classify(name))==null)throw new Exception(name);
        if(DownloadRules.Classify("Umbrella (1).exe",true)!="umbrella-possible"||
           DownloadRules.Classify("Cisco Umbrella.exe",true)!=null)throw new Exception("ambiguous name");
        if(!LocalTransport.Valid(new(Guid.NewGuid().ToString("N"),new string('a',64),"POST","download-alert","{}")))
            throw new Exception("download relay");
        var custom=DownloadName.Create("dota2","Клуб-Test.exe")!;
        var index=new DownloadNameIndex([custom]);
        if(DownloadRules.Classify("КЛУБ_test (1).rar",false,index)!=custom.Code||
            DownloadRules.Classify("Клуб-test.exe.part",false,index)!=null||
            DownloadName.Create("cs2","../bad.exe")!=null||DownloadName.Create("cs2","loader.exe")!=null||
            !LocalTransport.Valid(new(Guid.NewGuid().ToString("N"),new string('a',64),"GET","download-rules",null)))
            throw new Exception("download list");
        var folder=Directory.CreateTempSubdirectory();
        try{
            var monitor=new DownloadMonitor();
            using var watcher=monitor.Watch(folder.FullName);
            var partial=Path.Combine(folder.FullName,"Neverlose.exe.crdownload");
            File.WriteAllText(partial,"test");
            monitor.Scan(folder.FullName,default);
            if(monitor.pending.Count!=0)throw new Exception("incomplete");
            File.Move(partial,Path.ChangeExtension(partial,null));
            using var limit=new CancellationTokenSource(5000);
            while(!monitor.pending.Values.Any(x=>x.BrowserRename)){
                var entry=await monitor.changes.Reader.ReadAsync(limit.Token);
                monitor.Observe(entry.Completed??monitor.Inspect(entry.File,false));
            }
            monitor.Scan(folder.FullName,default);
            var match=monitor.pending.Values.Single();
            if(match.Rule!="neverlose"||match.Extension!=".exe"||!match.BrowserRename)throw new Exception("rename");
            monitor.sent.Add(match.Key);monitor.pending.Clear();
            monitor.Scan(folder.FullName,default);
            if(monitor.pending.Count!=0)throw new Exception("duplicate");
            Console.WriteLine("PASS download rules, temporary files, rename, rescan, deduplication");
        }finally{folder.Delete(true);}
    }
}
