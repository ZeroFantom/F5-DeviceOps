using System.Text.Json;
using System.Text.RegularExpressions;

record ReleaseAssignment(string Version,string[] AgentIds);
record ReleaseReport(string Version,string State,string Detail);
record ReleaseTarget(string Id,string Version,string State,string Detail,DateTimeOffset Updated);
sealed class Releases {
    readonly string root, statePath; readonly object gate=new(); readonly List<ReleaseTarget> targets;
    static readonly JsonSerializerOptions json=new(JsonSerializerDefaults.Web);
    internal static bool ValidVersion(string? v)=>v!=null&&Regex.IsMatch(v,@"\A[0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5}\z")&&Version.TryParse(v,out _);
    public Releases(string data){root=Path.Combine(data,"releases");Directory.CreateDirectory(root);statePath=Path.Combine(data,"rollout.json");targets=File.Exists(statePath)?JsonSerializer.Deserialize<List<ReleaseTarget>>(File.ReadAllText(statePath),json)??throw new InvalidDataException("Invalid rollout"):[];}
    string Dir(string version)=>ValidVersion(version)?Path.Combine(root,version):throw new InvalidDataException("Invalid version");
    public bool Exists(string version)=>ValidVersion(version)&&new[]{"manifest.json","manifest.sig","bundle.zip"}.All(f=>File.Exists(Path.Combine(Dir(version),f)));
    public string[] List()=>Directory.EnumerateDirectories(root).Select(Path.GetFileName).OfType<string>().Where(Exists).OrderByDescending(v=>Version.Parse(v)).ToArray();
    public string? FilePath(string version,string name)=>Exists(version)&&name is ("manifest.json" or "manifest.sig" or "bundle.zip")?Path.Combine(Dir(version),name):null;
    void Save(){var tmp=statePath+".tmp";File.WriteAllText(tmp,JsonSerializer.Serialize(targets,json));File.Move(tmp,statePath,true);}
    public ReleaseTarget[] Views(){lock(gate)return targets.ToArray();}
    public void Assign(string version,string[] ids){lock(gate){if(!F5.Shared.ReleaseVersion.ServiceCompatible(version)||Version.Parse(version)<new Version(0,5,0))throw new InvalidDataException("Неподдерживаемая версия релиза");if(!Exists(version))throw new InvalidDataException("Пакет не опубликован на сервере");if(ids.Any(id=>targets.Any(x=>x.Id==id&&x.State=="applying")))throw new InvalidDataException("Один из ПК уже обновляется");foreach(var id in ids){targets.RemoveAll(x=>x.Id==id);targets.Add(new(id,version,"queued","",DateTimeOffset.UtcNow));}Save();}}
    public ReleaseTarget? Target(string id){lock(gate)return targets.Find(x=>x.Id==id);}
    public bool Cancel(string id){lock(gate){var t=Target(id);if(t==null||t.State=="applying")return false;targets.Remove(t);Save();return true;}}
    public bool Report(string id,ReleaseReport report){lock(gate){var i=targets.FindIndex(x=>x.Id==id&&x.Version==report.Version);if(i<0||report.State is not ("waiting" or "downloading" or "applying" or "completed" or "failed" or "rolled-back")||report.Detail==null||report.Detail.Length>1000)return false;var old=targets[i];if(old.State is "completed" or "failed" or "rolled-back")return old.State==report.State;if(old.State=="applying"&&report.State is ("waiting" or "downloading"))return false;targets[i]=old with{State=report.State,Detail=report.Detail,Updated=DateTimeOffset.UtcNow};Save();return true;}}
}
