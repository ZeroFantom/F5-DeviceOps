using F5.Shared;
using System.Text.Json;

namespace F5.AgentInternal;

internal static partial class DesktopContentTransfer {
    internal static void ExactSelfTest(){
        string Id()=>Guid.NewGuid().ToString("N");
        const string reference=@"D:\Games\Game\play.exe",local=@"E:\Games\Game\play.exe";
        var grid=new DesktopGrid(1920,1032,75,75,[new("Game.lnk",10,10,reference)]);
        var job=new DesktopTask(Id(),"apply-content-exact",grid,DateTimeOffset.UtcNow.AddMinutes(1),
            new([new("Game.lnk","shortcut",Exe:"play.exe",Parent:"Game")]));
        if(!ExactRequest(job)||ExactRequest(job with{Content=null})||
           ExactRequest(job with{Grid=grid with{Icons=[]},Content=new([])})||
           ExactRequest(job with{Grid=grid with{Icons=[new("notes.txt",10,10)]},Content=new([])})||
           ExactRequest(job with{Content=new([new("other.lnk","shortcut",Exe:"play.exe",Parent:"Game")])}))
            throw new Exception("Exact sync requires nonempty, consistent shortcut metadata");
        string? Resolve(string? current,string[] matches,bool absent=true)=>ResolvePath("Game.lnk",reference,current,"play.exe","Game",
            path=>path!=reference,()=>matches,()=>(null,absent));
        if(Resolve(null,[local])!=local||Resolve(local,[])!=local||Resolve(null,[])!=null||
           Resolve(null,[@"C:\Windows\play.exe",@"\\remote\games\play.exe",@"D:\Games\Game\other.exe"])!=null)
            throw new Exception("Exact local path resolution");
        try{Resolve(null,[local,@"C:\Games\Game\play.exe"]);throw new Exception("Ambiguous local match");}catch(DesktopReadError){}
        try{Resolve(null,[],false);throw new Exception("Undetermined match counted as absent");}catch(DesktopReadError){}
        if(ResolvePath("Game.lnk",reference,local,"play.exe","Game",_=>true,()=>[local],()=>(null,true))!=reference)
            throw new Exception("Manual EXE override ignored");
        const string other=@"D:\Program Files\HoYoPlay\launcher.exe",correct=@"C:\Program Files (x86)\ICCup\Launcher\Launcher.exe";
        string? Iccup(string[] files)=>ResolvePath("ICCup.lnk",null,null,"Launcher.exe","Launcher",
            _=>true,()=>files,()=>(null,true),RequireParent("launcher.exe",[]));
        if(Iccup([other])!=null||Iccup([other,correct])!=correct||!RequireParent("play.exe",
            [new("A.lnk","shortcut",Exe:"Play.exe",Parent:"GameA"),new("B.lnk","shortcut",Exe:"play.exe",Parent:"GameB")]))
            throw new Exception("Shared launcher executable accepted for an unrelated product");
        var mixed=grid with{Icons=[..grid.Icons,new("Installed.url",450,345)]};
        var missing=new HashSet<string>(LinkNames){"GAME.LNK"};
        if(!InstalledGrid(mixed,missing).Icons.SequenceEqual([mixed.Icons[1]]))throw new Exception("Absent program changed grid offsets");
        try{InstalledGrid(grid,missing);throw new Exception("All apps missing permitted empty sync");}catch(DesktopReadError){}
        if(!OperatingSystem.IsWindows())return;
        var temp=Directory.CreateTempSubdirectory("f5-shortcut-test-");
        try{
            var root=temp.FullName;
            var alias=Path.Combine(root,"EA Desktop");
            var launcher=Path.Combine(alias,"EALauncher.exe");
            FileAttributes Redirect(string path)=>path==launcher?throw new Exception("Followed a redirected target"):
                path==alias?FileAttributes.Directory|FileAttributes.ReparsePoint:FileAttributes.Directory;
            if(!PreserveRedirected(launcher,launcher.ToUpperInvariant(),Redirect)||
               PreserveRedirected(launcher,null,Redirect)||PreserveRedirected(launcher,local,Redirect)||
               PreserveRedirected(launcher,launcher,File.GetAttributes)||
               InspectLocation(launcher,File.GetAttributes)!=Location.Missing||
               InspectLocation(launcher,_=>throw new UnauthorizedAccessException())!=Location.Unknown)
                throw new Exception("Matching redirected target, missing and inaccessible targets must remain distinct");
            var library=Directory.CreateDirectory(Path.Combine(root,"library")).FullName;
            var protectedRoot=Directory.CreateDirectory(Path.Combine(library,"Windows Defender Advanced Threat Protection"));
            Directory.CreateDirectory(Path.Combine(protectedRoot.FullName,"Configuration"));
            var wanted=new HashSet<string>(LinkNames){"launcher.exe"};
            if(!InstalledFiles([library],wanted,()=>{},1).Complete)
                throw new Exception("A protected system tree counted as an app directory");
            Directory.CreateDirectory(Path.Combine(library,"game"));
            if(InstalledFiles([library],wanted,()=>{},1).Complete||!InstalledFiles([library],wanted,()=>{},2).Complete)
                throw new Exception("Desktop search did not report an interrupted scan");
            try{InstalledFiles([library],wanted,()=>throw new OperationCanceledException());throw new Exception("Scan cancellation ignored");}
            catch(OperationCanceledException){}
            var personal=Directory.CreateDirectory(Path.Combine(root,"personal")).FullName;
            var common=Directory.CreateDirectory(Path.Combine(root,"common")).FullName;
            string[] roots=[personal,common];
            var game=Under(personal,"Game.lnk");
            var extra=Under(common,"Other.url");
            var added=Under(personal,"New.url");
            var hidden=Under(personal,"Hidden.lnk");
            var note=Path.Combine(personal,"document.txt");
            var nested=Path.Combine(Directory.CreateDirectory(Path.Combine(common,"sub")).FullName,"nested.url");
            foreach(var f in new[]{game,extra,hidden,note,nested})File.WriteAllText(f,"before");
            File.SetAttributes(hidden,FileAttributes.Hidden);
            if(Inventory(roots).Count!=2||SameKeys(grid,Inventory(roots)))throw new Exception("Exact inventory scope");
            var duplicate=Under(personal,"OTHER.URL");
            File.WriteAllText(duplicate,"duplicate");
            try{Inventory(roots);throw new Exception("Duplicate link accepted");}catch(DesktopReadError){}
            File.Delete(duplicate);
            var id=Id();
            var tx=new Transaction(root,id,roots);
            var stage=tx.Stage("Game.lnk");
            File.WriteAllText(stage,"after");
            tx.Plan(game,Fingerprint(game),stage);
            var newFile=tx.Stage("New.url");
            File.WriteAllText(newFile,"new");
            tx.Plan(added,null,newFile);
            tx.Plan(extra,Fingerprint(extra),null);
            tx.Commit(grid,()=>{});
            tx.Verify();
            using var info=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root,"desktop-exact",id,"manifest.json")));
            if(info.RootElement.GetProperty("Changes").GetArrayLength()!=3||
               info.RootElement.GetProperty("Original").GetProperty("Icons").GetArrayLength()!=1||
               File.Exists(extra)||File.ReadAllText(added)!="new"||File.ReadAllText(game)!="after"||
               new[]{hidden,note,nested}.Any(p=>File.ReadAllText(p)!="before"))
                throw new Exception("Exact commit or manifest");
            if(!tx.Undo()||File.Exists(added)||File.ReadAllText(game)!="before"||File.ReadAllText(extra)!="before")
                throw new Exception("Exact rollback");

            var race=new Transaction(root,Id(),roots);
            race.Plan(game,Fingerprint(game),null);
            race.Plan(extra,Fingerprint(extra),null);
            File.WriteAllText(extra,"changed");
            try{race.Commit(grid,()=>{});throw new Exception("Changed link accepted");}catch(DesktopReadError){}
            if(!race.Undo()||File.ReadAllText(game)!="before"||File.ReadAllText(extra)!="changed")
                throw new Exception("Exact interrupted transaction");
            var shell=Shell();
            try{
                var test=Path.Combine(root,"test.lnk");
                var icon=new DesktopIcon("test.lnk",0,0);
                var drive=Path.GetPathRoot(root)!;
                var oldPath=Path.Combine(drive,"Games","F5-test-old","play.exe");
                var repairedPath=Path.Combine(drive,"Games","F5-test-new","play.exe");
                PrepareFile(shell,root,icon,null,null,oldPath,test);
                if(!LinkNames.Equals(ReadTarget(shell,test),oldPath))throw new Exception("Shortcut staging");
                object item=((dynamic)shell).CreateShortcut(test);
                try{((dynamic)item).Arguments="--unchanged";((dynamic)item).Save();}finally{Release(item);}
                var fixedLink=Path.Combine(root,"fixed.lnk");
                PrepareFile(shell,root,icon,test,oldPath,repairedPath,fixedLink);
                object repaired=((dynamic)shell).CreateShortcut(fixedLink);
                try{
                    if(!LinkNames.Equals(ReadTarget(shell,fixedLink),repairedPath)||((dynamic)repaired).Arguments!="--unchanged")
                        throw new Exception("Local shortcut arguments lost on repair");
                }finally{Release(repaired);}
            }finally{Release(shell);}
        }finally{temp.Delete(true);}
        Console.WriteLine("PASS: exact desktop sync, safe target repair, backup, extras, changed files and rollback");
    }
}
