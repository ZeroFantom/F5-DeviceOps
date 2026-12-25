using System.IO.Compression;
using F5.Shared;

namespace F5.AgentInternal;

internal sealed partial class DesktopFolderStage {
    internal static void SelfTest(){
        using var cancel=new CancellationTokenSource();
        var temp=Directory.CreateTempSubdirectory("f5-folders-");
        static string Id()=>Guid.NewGuid().ToString("N");
        string NewZip()=>Path.Combine(temp.FullName,Id()+".zip");
        static string Dir(string root,string key)=>Directory.CreateDirectory(Path.Combine(root,key)).FullName;
        static void Reject(Action test){
            try{test();}
            catch(Exception e)when(e is InvalidDataException or IOException or UnauthorizedAccessException){return;}
            throw new Exception("Unsafe desktop folder archive accepted");
        }
        static byte[] Nested(string key,byte[]? contents=null){
            using var stream=new MemoryStream();
            using(var zip=new ZipArchive(stream,ZipArchiveMode.Create,true)){
                using var file=zip.CreateEntry(key).Open();
                if(contents!=null)file.Write(contents);
            }
            return stream.ToArray();
        }
        try{
            string[] source=[Dir(temp.FullName,"source-user"),Dir(temp.FullName,"source-public")];
            string[] target=[Dir(temp.FullName,"user"),Dir(temp.FullName,"public")];
            var local=Dir(temp.FullName,"local");
            var tools=Dir(source[0],"Tools");
            var inner=Dir(tools,"Вложенная");
            Dir(inner,"Empty");
            Dir(source[1],"Shared");
            File.WriteAllText(Path.Combine(inner,"note.txt"),"new");
            File.WriteAllBytes(Path.Combine(inner,"ordinary.zip"),Nested("readme.txt"));
            File.WriteAllBytes(Path.Combine(inner,"data.exe"),[77,90,0,0]);
            File.WriteAllText(Path.Combine(inner,"Enrollment.JSON"),"excluded");
            File.WriteAllText(Path.Combine(tools,"F5-enrollment.json"),"excluded");
            File.WriteAllBytes(Path.Combine(inner,"F5-Club-Updater.zip"),Nested("normal.txt"));
            File.WriteAllBytes(Path.Combine(inner,"renamed.bin"),Nested("data/F5-ENROLLMENT.json"));
            File.WriteAllBytes(Path.Combine(inner,"backup.zip"),Nested("old.zip",Nested("updater/F5-enrollment.json")));
            var disguised=Nested("data/opaque.dat",Nested("agent/enrollment.json"));
            File.WriteAllBytes(Path.Combine(inner,"opaque.dat"),disguised);
            using(var renamed=new MemoryStream(Nested("data/opaque.dat",Nested("readme.txt")))){
                long budget=1;
                int entries=10;
                Require(ProtectedZip(renamed,"outer.dat",default,0,ref budget,ref entries));
                Require(!ProtectedZip(renamed,"outer.dat",default));
            }
            var hidden=Path.Combine(inner,"hidden.txt");
            File.WriteAllText(hidden,"excluded");
            File.SetAttributes(hidden,FileAttributes.Hidden);
            var system=Path.Combine(inner,"system.txt");
            File.WriteAllText(system,"excluded");
            File.SetAttributes(system,FileAttributes.System);
            DesktopIcon[] icons=[new("Tools",10,30),new("Shared",100,30)];
            var zipPath=NewZip();
            var archive=CaptureAt(Id(),zipPath,icons,source,default);
            Require(archive.FileCount==3&&archive.Excluded==8);
            var original=Dir(target[1],"Tools");
            var credential=Path.Combine(original,"F5-enrollment.json");
            File.WriteAllText(credential,"local-only");
            var unrelated=Path.Combine(Dir(target[0],"Unrelated"),"test.txt");
            File.WriteAllText(unrelated,"unchanged");
            var conflicting=Dir(target[0],"Tools");
            try{PrepareAt(Id(),local,zipPath,archive,target,default);throw new Exception("Ambiguous destination accepted");}
            catch(DesktopReadError e)when(e.Message.Contains("общем рабочем столе")&&!e.Message.Contains(temp.FullName)){}
            Directory.Delete(conflicting);
            var job=Id();
            var transfer=PrepareAt(job,local,zipPath,archive,target,default);
            Require(File.Exists(credential)&&!Directory.Exists(Path.Combine(target[0],"Shared")));
            transfer.Commit();
            transfer.Verify();
            var note=Path.Combine(original,"Вложенная","note.txt");
            Require(File.ReadAllText(note)=="new"&&Directory.Exists(Path.Combine(original,"Вложенная","Empty"))&&
                Directory.Exists(Path.Combine(target[0],"Shared"))&&File.ReadAllText(unrelated)=="unchanged"&&
                File.ReadAllText(Path.Combine(local,"desktop-folders",job,"backup","Tools","F5-enrollment.json"))=="local-only");
            File.WriteAllText(note,"changed");
            Reject(transfer.Verify);
            Require(!transfer.Undo()&&File.ReadAllText(note)=="changed");
            File.WriteAllText(note,"new");
            Require(transfer.Undo()&&File.ReadAllText(credential)=="local-only"&&!File.Exists(note)&&
                !Directory.Exists(Path.Combine(target[0],"Shared"))&&File.ReadAllText(unrelated)=="unchanged");
            Reject(()=>PrepareAt(job,local,zipPath,archive,target,default));
            Reject(()=>PrepareAt(Id(),local,zipPath,archive with{Sha256=new string('0',64)},target,default));
            Reject(()=>PrepareAt(Id(),local,zipPath,archive with{FileCount=99},target,default));
            var race=PrepareAt(Id(),local,zipPath,archive,target,default);
            var newFolder=Dir(target[0],"Shared");
            Reject(race.Commit);
            Require(race.Undo()&&Directory.Exists(newFolder)&&File.ReadAllText(credential)=="local-only");
            Dir(source[1],"Tools");
            Reject(()=>CaptureAt(Id(),NewZip(),icons,source,default));
            void Bad(string member,int attr=0,byte[]? payload=null){
                var path=NewZip();
                using(var zip=ZipFile.Open(path,ZipArchiveMode.Create)){
                    zip.CreateEntry("Tools/").ExternalAttributes=(int)FileAttributes.Directory;
                    zip.CreateEntry("Tools/a.txt").ExternalAttributes=0;
                    var entry=zip.CreateEntry(member);
                    entry.ExternalAttributes=attr;
                    if(payload!=null){using var data=entry.Open();data.Write(payload);}
                }
                using var file=File.OpenRead(path);
                var malformed=new DesktopFolderArchive(Id(),file.Length,Digest(file,default),2,0,[icons[0]]);
                Reject(()=>PrepareAt(Id(),local,path,malformed,target,default));
            }
            foreach(var key in new[]{"../escape","Tools/../escape","Tools/CON.txt","Tools/a:ads","Tools/A.TXT",
                "Wrong/file.txt","Tools/F5-enrollment.json","Tools/ENROLLMENT.JSON","Tools/F5-Club-Updater.zip",@"Tools/a\..\b","Tools/desktop.ini"})
                Bad(key);
            Bad("Tools/link",unchecked((int)0xa0000000));
            Bad("Tools/link",(int)FileAttributes.ReparsePoint);
            Bad("Tools/renamed.zip",0,Nested("bin/F5-enrollment.json"));
            Bad("Tools/backup.zip",0,Nested("backup/client.zip",Nested("updater/F5-enrollment.json")));
            Bad("Tools/data.bin",0,disguised);
            Bad("Tools/backup.zip",0,Nested("opaque",Nested("F5-enrollment.json")));
            cancel.Cancel();
            try{PrepareAt(Id(),local,zipPath,archive,target,cancel.Token);throw new Exception("Ignored cancellation");}
            catch(OperationCanceledException){}
            Console.WriteLine("PASS: desktop folder archive scope, exclusions, nested files, verification and rollback");
        }finally{temp.Delete(true);}
    }
}
