using F5.Shared;

// Called under GuestLanRooms.gate. The host sees only its own recent invitation outcomes.
internal sealed class GuestLanInviteHistory {
    sealed record Outcome(string State,DateTimeOffset Until);
    readonly Dictionary<(string Host,string Target),Outcome> outcomes=new();
    internal void Remember(string host,string target,string state,DateTimeOffset now){
        if(state is not ("declined" or "expired" or "unavailable"))throw new ArgumentException("Invalid invitation outcome");
        Prune(now);
        if(outcomes.Count>=4000&&!outcomes.ContainsKey((host,target)))return;
        if(outcomes.Keys.Count(x=>x.Host==host)>=100&&!outcomes.ContainsKey((host,target)))return;
        outcomes[(host,target)]=new(state,now.AddMinutes(2));
    }
    internal void Clear(string host,string target)=>outcomes.Remove((host,target));
    internal void RemoveHost(string host){foreach(var key in outcomes.Keys.Where(k=>k.Host==host).ToArray())outcomes.Remove(key);}
    internal void Prune(DateTimeOffset now){foreach(var key in outcomes.Where(x=>x.Value.Until<=now).Select(x=>x.Key).ToArray())outcomes.Remove(key);}
    internal GuestLanInviteStatus[] For(string host,Func<string,string> name)=>outcomes.Where(x=>x.Key.Host==host)
        .Select(x=>new GuestLanInviteStatus(x.Key.Target,name(x.Key.Target),x.Value.State)).ToArray();
    internal static void SelfTest(){
        var h=new GuestLanInviteHistory();var now=DateTimeOffset.UtcNow;
        h.Remember("host","a","declined",now);h.Remember("other","a","expired",now);
        if(h.For("host",x=>x).Single().State!="declined"||h.For("other",x=>x).Single().State!="expired")throw new InvalidOperationException("Invitation isolation failed");
        h.Clear("host","a");if(h.For("host",x=>x).Length!=0)throw new InvalidOperationException("Invitation retry failed");
        h.Remember("host","b","unavailable",now);h.RemoveHost("host");
        if(h.For("host",x=>x).Length!=0||h.For("other",x=>x).Length!=1)throw new InvalidOperationException("Invitation room cleanup failed");
        h.Prune(now.AddMinutes(3));if(h.For("other",x=>x).Length!=0)throw new InvalidOperationException("Invitation history expiry failed");
        Console.WriteLine("PASS: host-scoped invitation outcomes, retry, cleanup and expiry");
    }
}
