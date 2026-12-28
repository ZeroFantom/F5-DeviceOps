using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using static F5.Shared.GtaSaveArchive;

namespace F5.Shared;

public sealed partial class GtaSaveSlots {
    [DllImport("libc")]
    static extern int link(string existing,string name);

    /// <summary>Проверяет структуру, перенос и ограничения игровых слотов на тестовых данных.</summary>
    public static void SelfTest(){
        const string slot="SARC0011~f3ad39e1a05a846c",other="SARC0015~f3ad35e1a05a7da0";
        const string prefix=slot+"/v3/";
        static byte[] Manifest(string name){
            using var buffer=new MemoryStream();
            using var writer=new BinaryWriter(buffer);
            foreach(string field in new[]{name[..8],name[..8],"Save Game Data","Save Game Header"}){
                writer.Write(field.Length);
                writer.Write(Encoding.ASCII.GetBytes(field));
            }
            return buffer.ToArray();
        }
        var original=new Dictionary<string,byte[]>{
            [prefix+"manifest"]=Manifest(slot),[prefix+"0"]=[1],[prefix+"1"]=[2]
        };
        var baseline=Pack(original);
        ValidateBase(baseline);

        static void Reject(Action test){
            try{test();}
            catch(Exception e) when(e is InvalidDataException or IOException){return;}
            throw new InvalidOperationException("Accepted unsafe save");
        }
        void Invalid(string key,byte[] content,int attributes=0){
            using var data=new MemoryStream();
            using(var zip=new ZipArchive(data,ZipArchiveMode.Create,true)){
                foreach(var (name,bytes) in original.Append(new(key,content))){
                    var item=zip.CreateEntry(name);
                    if(bytes==content)item.ExternalAttributes=attributes;
                    using var output=item.Open();
                    output.Write(bytes);
                }
            }
            Reject(()=>Validate(data.ToArray()));
        }
        Invalid("../other",[1]);
        Invalid(prefix+"0",[1]);
        Invalid(prefix+"0:stream",[1]);
        Invalid(prefix+"blobs",[3,0,0,0]);
        Invalid(prefix+"blobs",[2,0,0,0],unchecked((int)0xa0000000));
        Invalid(prefix+"blobs",[2,0,0,0],(int)FileAttributes.ReparsePoint);
        Invalid(prefix+"blobs",new byte[128*1024]);
        Invalid(other+"/v1/manifest",Manifest(slot));
        Invalid(slot+"/v4.new/0",[2]);
        Invalid("Player~333dc56ddffd8ea0/v3/0",[3]);
        var damaged=baseline.ToArray();
        damaged[30]^=1; // local and central names disagree
        Reject(()=>Validate(damaged));
        Reject(()=>CountSlots(damaged));
        Reject(()=>Validate(baseline[..^1]));

        var tmp=Directory.CreateTempSubdirectory("F5-gta-slots-");
        try{
            var live=SaveDirectory(tmp.FullName);
            if(IsLocked(tmp.FullName)!=false||Directory.EnumerateFileSystemEntries(tmp.FullName).Any())
                throw new InvalidOperationException("Status must not create data");
            string blob=Path.Combine(live,prefix+"0");
            using(var first=new GtaSaveSlots(baseline,live)){
                if(OperatingSystem.IsWindows()&&IsLocked(tmp.FullName)!=true)
                    throw new InvalidOperationException("Live save lease not detected");
                first.Prepare(null);
                Reject(()=>{using var duplicate=new GtaSaveSlots(baseline,live);});
                if(first.SnapshotIfChanged()!=null||!Same(Read(first.Snapshot()),original))
                    throw new InvalidOperationException("First play");
            }

            if(IsLocked(tmp.FullName)!=false)throw new InvalidOperationException("Closed lease remained active");
            var settings=Path.Combine(Directory.CreateDirectory(Path.Combine(live,"SettingsProfileSettings~0b4e25fca06268d0")).FullName,"prefs");
            File.WriteAllText(settings,"unchanged");
            File.WriteAllBytes(blob,[7]); // preexisting local progress
            byte[] updated;
            using(var session=new GtaSaveSlots(baseline,live)){
                Reject(()=>session.Prepare([1]));
                if(File.ReadAllBytes(blob)[0]!=7)throw new InvalidOperationException("Invalid download modified saves");
                session.Prepare(null);
                var backup=Directory.GetDirectories(session.work,"original-*").Single();
                if(File.ReadAllBytes(Path.Combine(backup,prefix+"0"))[0]!=7||File.ReadAllBytes(blob)[0]!=1)
                    throw new InvalidOperationException("Local progress not preserved");
                var newVersion=Directory.CreateDirectory(Path.Combine(live,slot,"v12")).FullName;
                File.WriteAllBytes(Path.Combine(newVersion,"0"),[5]);
                File.WriteAllBytes(Path.Combine(newVersion,"1"),[6]);
                File.WriteAllBytes(Path.Combine(newVersion,"manifest"),Manifest(slot));
                File.WriteAllBytes(Path.Combine(newVersion,"blobs"),[2,0,0,0]);
                Directory.CreateDirectory(Path.Combine(live,slot,"v13.new"));
                var secondary=Directory.CreateDirectory(Path.Combine(live,other,"v1")).FullName;
                File.WriteAllBytes(Path.Combine(secondary,"0"),[8]);
                File.WriteAllBytes(Path.Combine(secondary,"1"),[9]);
                File.WriteAllBytes(Path.Combine(secondary,"manifest"),Manifest(other));
                updated=session.SnapshotIfChanged()??throw new InvalidOperationException("Change not detected");
                Reject(()=>ValidateBase(updated));
                if(CountSlots(baseline)!=1||CountSlots(updated)!=2)throw new InvalidOperationException("Wrong save slot count");
                var parsed=Read(updated);
                if(parsed.Count!=7||parsed[slot+"/v12/0"][0]!=5||parsed[other+"/v1/0"][0]!=8)
                    throw new InvalidOperationException("Wrong save version");
                session.Reset();
            }
            // The starter and a different personal slot must coexist without rewriting either.
            var distinct=Read(updated).Where(pair=>pair.Key.StartsWith(other+"/",StringComparison.Ordinal))
                .ToDictionary(pair=>pair.Key,pair=>pair.Value,StringComparer.Ordinal);
            using(var merged=new GtaSaveSlots(baseline,live)){
                merged.Prepare(Pack(distinct));
                if(CountSlots(merged.Snapshot())!=2||!File.Exists(blob)||merged.SnapshotIfChanged()!=null)
                    throw new InvalidOperationException("Starter and personal slots did not coexist");
            }
            using(var projected=new GtaSaveSlots(baseline,live)){
                projected.Prepare(Pack(distinct));
                string personalBlob=Path.Combine(live,other,"v1","0");
                File.WriteAllBytes(personalBlob,[44]);
                var result=Read(projected.SnapshotIfChanged()??throw new InvalidOperationException("Personal edit missing"));
                if(CountSlots(Pack(result))!=1||result[other+"/v1/0"][0]!=44)
                    throw new InvalidOperationException("Unchanged club slot was included");
                Directory.Delete(Path.Combine(live,other),true);
                File.WriteAllBytes(blob,[55]);
                result=Read(projected.SnapshotIfChanged()??throw new InvalidOperationException("Changed starter missing"));
                if(result[other+"/v1/0"][0]!=8||result[prefix+"0"][0]!=55)
                    throw new InvalidOperationException("Prior personal slot lost or changed starter excluded");
            }
            using(var equal=new GtaSaveSlots(baseline,live)){
                equal.Prepare(baseline);
                if(CountSlots(equal.Snapshot())!=1||equal.SnapshotIfChanged()!=null||HasClubCollision(baseline,baseline))
                    throw new InvalidOperationException("Identical starter not deduplicated");
            }
            using(var club=new GtaSaveSlots(baseline,live)){
                club.Prepare(updated,GtaSaveChoice.Club);
                if(!Same(original,Read(club.Snapshot())))throw new InvalidOperationException("Club-only choice exposed personal slots");
                File.WriteAllBytes(blob,[66]);
                if(club.SnapshotIfChanged()!=null)throw new InvalidOperationException("Club-only progress could replace personal archive");
            }
            using(var returning=new GtaSaveSlots(baseline,live)){
                if(!HasClubCollision(baseline,updated))throw new InvalidOperationException("Collision not detected");
                Reject(()=>returning.Prepare(updated));
                if(!File.Exists(blob)||File.ReadAllBytes(blob)[0]!=1)throw new InvalidOperationException("Collision modified saves before choice");
                returning.Prepare(updated,GtaSaveChoice.Personal);
                if(returning.HasChanges()||File.Exists(blob)||!Same(Read(updated),Read(returning.Snapshot())))
                    throw new InvalidOperationException("Personal restore");
            }
            using(var next=new GtaSaveSlots(baseline,live)){
                next.Prepare(null);
                if(File.ReadAllText(settings)!="unchanged"||!Same(Read(next.Snapshot()),original)||
                   Directory.GetDirectories(next.work,"original-*").Length!=1)
                    throw new InvalidOperationException("Cross-session leak");
                // Exercise rollback after publishing one replacement and failing on the second.
                var stage=Directory.CreateDirectory(Path.Combine(tmp.FullName,"stage")).FullName;
                Directory.CreateDirectory(Path.Combine(stage,other));
                var prior=Directory.CreateDirectory(Path.Combine(tmp.FullName,"prior")).FullName;
                Reject(()=>next.Exchange(next.CurrentSlots(),prior,stage,[other,slot]));
                if(next.HasChanges())throw new InvalidOperationException("Rollback incomplete");
                if(OperatingSystem.IsLinux()){
                    File.Delete(blob);
                    File.CreateSymbolicLink(blob,settings);
                    Reject(()=>next.Snapshot());
                    File.Delete(blob);
                    if(link(settings,blob)!=0)throw new IOException();
                    Reject(()=>next.Snapshot());
                }
            }
            if(File.ReadAllBytes(blob)[0]!=1||File.ReadAllText(settings)!="unchanged")
                throw new InvalidOperationException("Automatic restore failed");
            if(OperatingSystem.IsLinux()){
                var redirect=Path.Combine(tmp.FullName,"redirect");
                Directory.CreateSymbolicLink(redirect,tmp.FullName);
                Reject(()=>{using var s=new GtaSaveSlots(baseline,SaveDirectory(redirect));});
                Directory.Delete(redirect);
            }
        }finally{tmp.Delete(true);}
        Console.WriteLine("PASS: GTA archive limits, slot isolation, complete versions, rollback, restore and link rejection");
    }
}
