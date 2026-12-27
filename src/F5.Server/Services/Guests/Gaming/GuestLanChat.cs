using F5.Shared;

// Only used while GuestLanRooms.gate is held. Text is temporary and never written to disk.
internal sealed class GuestLanChat {
    sealed record Entry(string Sender,GuestLanChatMessage Message);
    readonly Dictionary<string,List<Entry>> streams=new(StringComparer.Ordinal);
    internal static string? Normalize(string? text){
        var value=text?.Trim();
        return value is {Length:>0 and <=300}&&!value.Any(char.IsControl)?value:null;
    }
    internal GuestLanChatMessage[] Read(string host,string viewer)=>streams.TryGetValue(host,out var list)?
        list.Select(x=>x.Message with{FromThisStation=x.Sender==viewer}).ToArray():[];
    internal bool Send(string host,string sender,string station,string text,DateTimeOffset now){
        if(!streams.TryGetValue(host,out var list))streams[host]=list=new();
        if(list.Count(x=>now-x.Message.At<TimeSpan.FromSeconds(10))>=30||
            list.Count(x=>x.Sender==sender&&now-x.Message.At<TimeSpan.FromSeconds(10))>=5)return false;
        list.Add(new(sender,new(Guid.NewGuid().ToString("N"),station,text,now)));
        if(list.Count>60)list.RemoveRange(0,list.Count-60);
        return true;
    }
    internal void Remove(string host)=>streams.Remove(host);
    internal static void SelfTest(){
        var s=new GuestLanChat();var now=DateTimeOffset.UtcNow;
        void Assert(bool ok){if(!ok)throw new InvalidOperationException("Guest room chat contract failed");}
        Assert(Normalize("  Привет!  ")=="Привет!"&&Normalize(" ")==null&&Normalize(new string('a',301))==null&&Normalize("a\nb")==null);
        for(int i=0;i<5;i++)Assert(s.Send("A","x","PC-01","test",now));
        Assert(!s.Send("A","x","PC-01","spam",now)&&s.Send("A","y","PC-01","test",now));
        Assert(s.Read("A","x").Length==6&&s.Read("B","x").Length==0);
        Assert(s.Read("A","x").Count(m=>m.FromThisStation)==5&&s.Read("A","y").Single(m=>m.FromThisStation).Id==s.Read("A","x").Last().Id);
        Assert(!s.Read("A","z").Any(m=>m.FromThisStation));
        for(int i=0;i<100;i++)Assert(s.Send("B","x","PC-01","test",now.AddSeconds(i*11)));
        Assert(s.Read("B","x").Length==60);s.Remove("A");Assert(s.Read("A","x").Length==0&&s.Read("B","x").Length==60);
        Console.WriteLine("PASS: bounded ephemeral guest chat, room isolation and rate limit");
    }
}
