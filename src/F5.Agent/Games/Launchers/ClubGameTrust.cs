using System.Security.Cryptography;
using System.Text;
using F5.Shared;

namespace F5.AgentInternal;

// A club reference is a short-lived observation from a trusted heartbeat.
// It is never stored on disk or accepted as an argument to a launch job.
internal static class ClubGameTrust {
    internal sealed class Grant(string digest) {
        internal string Digest {get;}=digest;
    }
    sealed class Feed {
        readonly object gate=new();
        Grant? current;
        long seen;
        Grant? Get(long now)=>now-seen is >=0 and <30_000?current:null;
        internal Grant? Read(long? timestamp=null){lock(gate)return Get(timestamp??Environment.TickCount64);}
        internal void Update(string? value,long? timestamp=null){
            lock(gate){
                long now=timestamp??Environment.TickCount64;
                if(value is not {Length:64}||!value.All(char.IsAsciiHexDigitUpper)){current=null;return;}
                // Renew only an unbroken grant. Revocation followed by a new grant
                // of the same build must not resume an old preparation job.
                if(Get(now)?.Digest!=value)current=new(value);
                seen=now;
            }
        }
    }
    static readonly Feed feed=new();
    internal static Grant? Current=>feed.Read();
    internal static void Observe(string? digest)=>feed.Update(digest);

    internal static string? Inspect()=>Inspect(LocalGameFiles.Find);
    // Only the UI inventory may reuse an unchanged observation. No launch ever
    // consults this cache. Rehash open files for every run and periodically at rest.
    internal sealed class Inventory {
        sealed record Stamp(string Path,long Length,long Created,long Written);
        Stamp[]? sampled;
        long lastRead;
        string? digest;
        static Stamp[]? Metadata(){
            if(LocalGameFiles.Find() is not [{Game:not null} app])return null;
            return LocalGameLaunch.VerifiedFiles.Files(app).Select(path=>{
                LauncherWorkflow.RequireOrdinaryFile(path);
                var file=new FileInfo(path);
                return new Stamp(path,file.Length,file.CreationTimeUtc.Ticks,file.LastWriteTimeUtc.Ticks);
            }).ToArray();
        }
        internal string? Report(){
            try{
                var now=Environment.TickCount64;
                var files=Metadata();
                if(files!=null&&sampled!=null&&now-lastRead is >=0 and <900_000&&files.SequenceEqual(sampled))
                    return digest;
                sampled=null;
                if(files!=null&&Inspect() is {} reference&&Metadata() is {} after&&files.SequenceEqual(after)){
                    lastRead=now;sampled=files;
                    return digest=reference;
                }
            }catch(Exception e) when(e is not OutOfMemoryException){}
            sampled=null;
            return digest=null;
        }
    }
    static string? Inspect(Func<LocalGameFiles.Installation[]> find){
        try{
            if(find() is not [{Game:not null} app])return null;
            using var files=new LocalGameLaunch.VerifiedFiles(app);
            return find() is [var again]&&again==app&&files.Intact()?files.ClubDigest:null;
        }catch(Exception e) when(e is not OutOfMemoryException){return null;}
    }

    // No filename or path supplied by the server is involved. The v1 local
    // digest stays absolute. This separate digest binds every relative name,
    // directory and content hash, with only the common installation root removed.
    internal static string? Portable(LocalGameFiles.Installation app,IReadOnlyDictionary<string,byte[]> hashes){
        if(app.Game==null||Path.GetDirectoryName(Path.GetDirectoryName(app.Game)) is not {} root||
           !Path.IsPathFullyQualified(root)||!hashes.ContainsKey(app.Game)||!hashes.ContainsKey(app.Launcher)||
           !hashes.ContainsKey(app.Engine))return null;
        var client=Path.Combine(root,"Launcher","Vodka");
        var game=Path.Combine(root,"Game");
        if(Path.GetFileName(root)==LocalGameFiles.SiblingGame&&Path.GetDirectoryName(root) is {} parent&&
           app.Launcher==Path.Combine(parent,"Vodka","vodka-launcher.exe")){
            root=parent;
            client=Path.Combine(parent,"Vodka");
        }
        if(app.Launcher!=Path.Combine(client,"vodka-launcher.exe")||app.Engine!=Path.Combine(client,"vodka.exe")||
           app.Game!=Path.Combine(game,"game_scarlett_master.exe"))return null;
        var dirs=LocalGameLaunch.VerifiedFiles.RuntimeFolders(client).Append(game)
            .Concat(LocalGameLaunch.VerifiedFiles.RuntimeFolders(Path.Combine(game,"bin"))).ToArray();
        var names=new SortedDictionary<string,byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach(var (file,hash) in hashes){
            if(hash.Length!=32||!dirs.Contains(Path.GetDirectoryName(file))||!DesktopContentRules.Segment(Path.GetFileName(file))||
                file!=app.Launcher&&file!=app.Engine&&file!=app.Game&&!file.EndsWith(".dll",StringComparison.OrdinalIgnoreCase))
                return null;
            var name=Path.GetRelativePath(root,file).Replace('\\','/');
            if(!names.TryAdd(name,hash))return null;
        }
        using var digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        digest.AppendData("F5/VODKA-GTA6/club/v1\0"u8);
        foreach(var (name,hash) in names){
            digest.AppendData(Encoding.UTF8.GetBytes(name+"\0"));
            digest.AppendData(hash);
        }
        return Convert.ToHexString(digest.GetHashAndReset());
    }
    internal static void SelfTest(){
        var sample=new Feed();
        var sha=new string('A',64);
        sample.Update(sha,1);
        var grant=sample.Read(1);
        sample.Update(sha,30_000);
        if(grant==null||grant!=sample.Read(59_999)||sample.Read(60_000)!=null)throw new Exception("Club trust expiry");
        sample.Update(sha,60_001);
        if(sample.Read(60_001)==grant)throw new Exception("Expired grant resumed");
        foreach(var invalid in new[]{null,"",sha.ToLowerInvariant(),sha+" ",new string('G',64),sha[..63]}){
            var before=sample.Read(60_001);
            sample.Update(invalid,60_001);
            if(sample.Read(60_001)!=null)throw new Exception("Invalid club digest");
            sample.Update(sha,60_001);
            if(before==sample.Read(60_001))throw new Exception("Revoked grant resumed");
        }
        var previous=sample.Read(60_001);
        sample.Update(new string('B',64),60_002);
        sample.Update(sha,60_003);
        if(sample.Read(60_003)==previous)throw new Exception("Replaced club grant resumed");
        static LocalGameFiles.Installation Layout(string root)=>new(
            Path.Combine(root,"Launcher","Vodka","vodka-launcher.exe"),Path.Combine(root,"Launcher","Vodka","vodka.exe"),
            Path.Combine(root,"Game","game_scarlett_master.exe"));
        static string? Drive(string root){
            var app=Layout(root);
            return Portable(app,new Dictionary<string,byte[]>{{app.Launcher,new byte[32]},{app.Engine,new byte[32]},{app.Game!,new byte[32]}});
        }
        if(OperatingSystem.IsWindows()&&(Drive(@"C:\GTA6") is not {} stamp||stamp!=Drive(@"D:\Games\GTA 6\edition")))
            throw new Exception("Club digest depends on drive");
        var temp=Directory.CreateTempSubdirectory("f5-club-game-");
        try{
            LocalGameFiles.Installation Fixture(string root){
                var app=Layout(Path.Combine(temp.FullName,root));
                foreach(var file in new[]{app.Launcher,app.Engine,app.Game!,Path.Combine(Path.GetDirectoryName(app.Engine)!,"dlss","sample.dll")}){
                    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                    File.WriteAllText(file,Path.GetFileName(file));
                }
                return app;
            }
            var split=Path.Combine(temp.FullName,"split");
            var client=Path.Combine(split,"Vodka");
            var paired=new LocalGameFiles.Installation(Path.Combine(client,"vodka-launcher.exe"),
                Path.Combine(client,"vodka.exe"),Path.Combine(split,LocalGameFiles.SiblingGame,"Game","game_scarlett_master.exe"));
            string? Separate()=>Inspect(()=>[paired]);
            var library=Path.Combine(client,"streamline","sample.dll");
            foreach(var file in new[]{paired.Launcher,paired.Engine,paired.Game!,library}){
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);File.WriteAllText(file,"fixture");
            }
            var reference=Separate();
            File.AppendAllText(library,"changed");
            if(reference==null||Separate()==reference)throw new Exception("Sibling trust or runtime change");
            var a=Fixture("first");var b=Fixture("other");
            string? Read()=>Inspect(()=>[b]);
            var expected=Inspect(()=>[a]);
            if(expected==null||expected!=Read()||Inspect(()=>[a,b])!=null||Inspect(()=>[a with{Game=null}])!=null||
               Inspect(()=>[a with{Game=b.Game}])!=null)throw new Exception("Club layout or ambiguity");
            using(var one=new LocalGameLaunch.VerifiedFiles(a))
            using(var two=new LocalGameLaunch.VerifiedFiles(b)){
                if(one.Digest==two.Digest||one.Digest==one.ClubDigest)throw new Exception("Lost local v1 path binding");
                var extra=Path.Combine(Path.GetDirectoryName(b.Game!)!,"extra.dll");
                File.WriteAllText(extra,"extra");
                if(two.Intact()||expected==Read())throw new Exception("Unexpected DLL accepted");
                File.Delete(extra);
            }
            var dll=Path.Combine(Path.GetDirectoryName(b.Engine)!,"dlss","sample.dll");
            File.AppendAllText(dll,"different");
            if(expected==Read())throw new Exception("Modified DLL accepted");
            File.Delete(dll);
            if(expected==Read())throw new Exception("Missing DLL accepted");
            File.WriteAllText(dll,"sample.dll");
            if(expected!=Read())throw new Exception("Unstable club identity");
            File.AppendAllText(b.Game!,"different");
            if(expected==Read())throw new Exception("Modified game accepted");
        }finally{temp.Delete(true);}
    }
}
