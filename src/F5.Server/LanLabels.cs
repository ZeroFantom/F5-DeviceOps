using System.Globalization;
using System.Net;
using System.Net.Sockets;
using Microsoft.Data.Sqlite;

// Display metadata is never passed to deployment, DNS resolution or NAS authorisation.
internal sealed class LanLabels(Database database) {
    internal record Edit(string Ip,string Label);
    internal record Station(string Id,string Name);
    const string Key="lan-ip-labels";
    static Dictionary<string,string> Read(SqliteConnection c,SqliteTransaction? t)=>
        EquipmentHistory.Read<Dictionary<string,string>>(c,t,Key)??new();
    public Dictionary<string,string> All(){using var c=database.Open();return Read(c,null);}
    public bool Change(Edit edit,Func<string,bool> known){
        if(edit is not {Label.Length:<=80}||!IPAddress.TryParse(edit.Ip,out var ip)||ip.AddressFamily!=AddressFamily.InterNetwork||
           ip.ToString()!=edit.Ip||!known(edit.Ip)||edit.Label.Any(ch=>char.GetUnicodeCategory(ch) is
               UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator))return false;
        string label=edit.Label.Trim();
        using var c=database.Open();using var t=c.BeginTransaction();
        var labels=Read(c,t);
        if(label.Length==0)labels.Remove(edit.Ip);
        else if(labels.Count>=1024&&!labels.ContainsKey(edit.Ip))return false;
        else labels[edit.Ip]=label;
        Database.Put(c,t,"settings",Key,Database.Json(labels));
        t.Commit();
        return true;
    }
    internal static Dictionary<string,Station> Match(IEnumerable<(string Id,string Name,NetworkTrafficStore.Entry? Entry)> candidates,DateTimeOffset now){
        // A station must report the same local address the server saw as its peer.
        // Never project a stale, shared (e.g. NAT) or merely self-declared address.
        var result=new Dictionary<string,Station>();
        foreach(var group in candidates.Where(x=>x.Entry?.ObservedIp!=null&&now-x.Entry.At<=TimeSpan.FromSeconds(45)).GroupBy(x=>x.Entry!.ObservedIp!)){
            if(group.Count()!=1)continue;
            var (id,name,entry)=group.First();
            if(entry!.Sample.LocalIps.Contains(group.Key))result[group.Key]=new(id,name);
        }
        return result;
    }
    internal static void SelfTest(){
        var dir=Path.Combine(Path.GetTempPath(),"f5-lan-labels-"+Guid.NewGuid().ToString("N"));
        try{
            const string address="192.168.9.50";
            bool Known(string ip)=>ip==address;
            var db=new Database(dir);
            var labels=new LanLabels(db);
            if(!labels.Change(new(address,"  Вход  "),Known)||new LanLabels(db).All()[address]!="Вход"||
                labels.Change(new("10.1.1.1","Склад"),Known)||labels.Change(new(address,"abc\u202E"),Known)||
                labels.Change(new(address,new string('X',81)),Known)||labels.Change(new(address,"\n"),Known)||
                !labels.Change(new(address,""),Known)||labels.All().Count!=0)throw new Exception("LAN label persistence");
            var now=DateTimeOffset.UtcNow;
            NetworkTrafficStore.Entry e=new(now,address,new([address],1,2,[],"estimated"));
            if(Match([("a","PC24",e)],now)[address].Name!="PC24"||
               Match([("a","PC24",e),("b","PC25",e)],now).Count!=0||
               Match([("a","PC24",e)],now.AddSeconds(46)).Count!=0||
               Match([("a","PC24",e with{ObservedIp="10.0.0.1"})],now).Count!=0)throw new Exception("LAN name association");
            Console.WriteLine("PASS: LAN IP label edit, clear, persistence and fresh unique F5 names");
        }finally{SqliteConnection.ClearAllPools();if(Directory.Exists(dir))Directory.Delete(dir,true);}
    }
}
