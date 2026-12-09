using System.Text.Json;
using System.Text.RegularExpressions;

record ReleaseAssignment(string Version,string[] AgentIds);
record ReleaseReport(string Version,string State,string Detail);
record ReleaseTarget(string Id,string Version,string State,string Detail,DateTimeOffset Updated);
sealed class Releases {
    readonly string root, statePath; readonly object gate=new(); List<ReleaseTarget> targets;
    static readonly JsonSerializerOptions json=new(JsonSerializerDefaults.Web);
    internal static bool ValidVersion(string? v)=>v!=null&&Regex.IsMatch(v,@"\A[0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5}\z")&&Version.TryParse(v,out _);
    public Releases(string data){root=Path.Combine(data,"releases");Directory.CreateDirectory(root);statePath=Path.Combine(data,"rollout.json");targets=File.Exists(statePath)?JsonSerializer.Deserialize<List<ReleaseTarget>>(File.ReadAllText(statePath),json)??throw new InvalidDataException("Invalid rollout"):[];}
    string Dir(string version)=>ValidVersion(version)?Path.Combine(root,version):throw new InvalidDataException("Invalid version");
    public bool Exists(string version)=>ValidVersion(version)&&new[]{"manifest.json","manifest.sig","bundle.zip"}.All(f=>File.Exists(Path.Combine(Dir(version),f)));
    public string[] List()=>Directory.EnumerateDirectories(root).Select(Path.GetFileName).OfType<string>().Where(Exists).OrderByDescending(v=>Version.Parse(v)).ToArray();
    public string? FilePath(string version,string name)=>Exists(version)&&name is ("manifest.json" or "manifest.sig" or "bundle.zip")?Path.Combine(Dir(version),name):null;
    /// <summary>Публикует новое состояние в памяти только после подтверждённой записи файла.</summary>
    void Commit(List<ReleaseTarget> next){
        var tmp=statePath+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            using(var output=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                JsonSerializer.Serialize(output,next,json);output.Flush(true);
            }
            File.Move(tmp,statePath,true);
            targets=next;
        }finally{
            try{File.Delete(tmp);}catch{/* Cleanup must not mask the original failure. */}
        }
    }
    public ReleaseTarget[] Views(){lock(gate)return targets.ToArray();}
    public void Assign(string version,string[] ids){lock(gate){if(!F5.Shared.ReleaseVersion.ServiceCompatible(version)||Version.Parse(version)<new Version(0,5,0))throw new InvalidDataException("Неподдерживаемая версия релиза");if(!Exists(version))throw new InvalidDataException("Пакет не опубликован на сервере");if(ids.Any(id=>targets.Any(x=>x.Id==id&&x.State=="applying")))throw new InvalidDataException("Один из ПК уже обновляется");var next=targets.ToList();foreach(var id in ids){next.RemoveAll(x=>x.Id==id);next.Add(new(id,version,"queued","",DateTimeOffset.UtcNow));}Commit(next);}}
    public ReleaseTarget? Target(string id){lock(gate)return targets.Find(x=>x.Id==id);}
    public bool Cancel(string id){lock(gate){var t=Target(id);if(t==null||t.State=="applying")return false;var next=targets.ToList();next.Remove(t);Commit(next);return true;}}
    public bool Report(string id,ReleaseReport report){lock(gate){var i=targets.FindIndex(x=>x.Id==id&&x.Version==report.Version);if(i<0||report.State is not ("waiting" or "downloading" or "applying" or "completed" or "failed" or "rolled-back")||report.Detail==null||report.Detail.Length>1000)return false;var old=targets[i];if(old.State is "completed" or "failed" or "rolled-back")return old.State==report.State;if(old.State=="applying"&&report.State is ("waiting" or "downloading"))return false;var next=targets.ToList();next[i]=old with{State=report.State,Detail=report.Detail,Updated=DateTimeOffset.UtcNow};Commit(next);return true;}}

    /// <summary>Проверяет устойчивость назначений к ошибке записи и повторное чтение с диска.</summary>
    internal static void SelfTest(){
        var data=Path.Combine(Path.GetTempPath(),"f5-rollout-test-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(data);
        try{
            var version=F5.Shared.ReleaseVersion.Current;
            var folder=Path.Combine(data,"releases",version);Directory.CreateDirectory(folder);
            // File presence fixture only. No package is downloaded, signed or executed.
            foreach(var name in new[]{"manifest.json","manifest.sig","bundle.zip"})File.WriteAllText(Path.Combine(folder,name),"fixture");
            var rollout=new Releases(data);var id=Guid.NewGuid().ToString("N");var other=Guid.NewGuid().ToString("N");
            rollout.Assign(version,[id]);
            var before=rollout.Views();
            var state=Path.Combine(data,"rollout.json");var backup=state+".test-backup";
            File.Move(state,backup);Directory.CreateDirectory(state);
            try{
                void Rejected(Action operation){
                    bool failed=false;
                    try{operation();}catch(Exception e) when(e is IOException or UnauthorizedAccessException){failed=true;}
                    if(!failed||!rollout.Views().SequenceEqual(before))
                        throw new InvalidOperationException("Failed rollout write changed in-memory state");
                }
                Rejected(()=>rollout.Assign(version,[other]));
                Rejected(()=>rollout.Cancel(id));
                Rejected(()=>rollout.Report(id,new(version,"downloading","fixture")));
                if(Directory.GetFiles(data,"rollout.json.*.tmp").Length!=0)
                    throw new InvalidOperationException("Rollout temporary file leaked");
            }finally{Directory.Delete(state);File.Move(backup,state);}
            if(!new Releases(data).Views().SequenceEqual(before))throw new InvalidOperationException("Rollout persisted state changed");
            if(!rollout.Report(id,new(version,"applying","fixture"))||rollout.Cancel(id)||
               rollout.Report(id,new(version,"downloading","stale"))||
               !rollout.Report(id,new(version,"completed","fixture"))||
               !new Releases(data).Views().SequenceEqual(rollout.Views()))
                throw new InvalidOperationException("Rollout transition or persistence failed");
            Console.WriteLine("PASS: rollout write failure isolation and durable state transitions");
        }finally{Directory.Delete(data,true);}
    }
}
