// Called only under GuestLanRooms.gate. Directory attendance is not game telemetry.
internal sealed class GuestLanAttendance {
    internal sealed record Entry(string Host,string Target,string Receipt,DateTimeOffset Issued,bool Reported);
    readonly Dictionary<(string Host,string Target),Entry> entries=new();
    internal Entry[] For(string host)=>entries.Values.Where(x=>x.Host==host).OrderBy(x=>x.Issued).ToArray();
    internal string? Issue(string host,string target,DateTimeOffset now){
        var key=(host,target);
        if(!entries.ContainsKey(key)&&(entries.Count>=10000||For(host).Length>=100))return null;
        var receipt=Guid.NewGuid().ToString("N");entries[key]=new(host,target,receipt,now,false);return receipt;
    }
    internal bool Update(string target,string receipt,bool joined,DateTimeOffset now){
        var entry=entries.Values.FirstOrDefault(e=>e.Target==target&&e.Receipt==receipt);
        if(entry==null)return false;
        if(!joined)return entries.Remove((entry.Host,entry.Target));
        if(entry.Reported)return true;
        if(now-entry.Issued>TimeSpan.FromMinutes(5))return false;
        entries[(entry.Host,entry.Target)]=entry with{Reported=true};return true;
    }
    internal void RemoveTarget(string target){foreach(var key in entries.Keys.Where(k=>k.Target==target).ToArray())entries.Remove(key);}
    internal void RemoveHost(string host){foreach(var key in entries.Keys.Where(k=>k.Host==host).ToArray())entries.Remove(key);}
    internal void Prune(DateTimeOffset now,Func<string,string,bool> ready){
        foreach(var e in entries.Values.Where(e=>!ready(e.Host,e.Target)||!e.Reported&&now-e.Issued>TimeSpan.FromMinutes(5)).ToArray())entries.Remove((e.Host,e.Target));
    }
    internal static void SelfTest(){
        var s=new GuestLanAttendance();var now=DateTimeOffset.UtcNow;
        void Assert(bool ok){if(!ok)throw new InvalidOperationException("LAN directory attendance contract failed");}
        var first=s.Issue("host","a",now)!;
        Assert(!s.For("host").Single().Reported&&!s.Update("b",first,true,now));
        Assert(s.Update("a",first,true,now)&&s.For("host").Single().Reported);
        var second=s.Issue("host","a",now)!;Assert(!s.Update("a",first,true,now)&&!s.For("host").Single().Reported);
        Assert(!s.Update("a",second,true,now.AddMinutes(6)));
        s.Prune(now.AddMinutes(6),(_,_)=>true);Assert(s.For("host").Length==0);
        var third=s.Issue("host","a",now)!;Assert(s.Update("a",third,true,now));s.Prune(now.AddMinutes(6),(_,_)=>true);Assert(s.For("host").Length==1);
        Assert(s.Update("a",third,false,now)&&s.For("host").Length==0);
        s.Issue("host","a",now);s.Prune(now,(_,_)=>false);Assert(s.For("host").Length==0);
        s.Issue("host","a",now);s.RemoveHost("host");Assert(s.For("host").Length==0);
        Console.WriteLine("PASS: LAN address receipt, guest self-report, expiration, leave and host replacement");
    }
}
