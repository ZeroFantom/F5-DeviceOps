using F5.Shared;

namespace F5.AgentInternal;

// Heartbeats carry a snapshot of the station's queue. A lost acknowledgement must
// never replay an overlay, or reset the lifetime of one that is already visible.
internal sealed class GuestNoticeInbox {
    readonly Dictionary<string,DateTimeOffset> displayed=new(StringComparer.Ordinal);
    GuestNotice[] pending=[];

    static bool Valid(GuestNotice n,DateTimeOffset now)=>n.Expires>now&&
        Guid.TryParseExact(n.Id,"N",out _)&&n.Kind is "toast" or "center"&&
        n.Text is {Length:>0 and <=1000}&&!string.IsNullOrWhiteSpace(n.Text)&&
        !n.Text.Any(c=>char.IsControl(c)&&c is not ('\t' or '\n' or '\r'));

    internal string[] Receive(GuestNotice[] batch,DateTimeOffset now){
        foreach(var id in displayed.Where(x=>x.Value<=now).Select(x=>x.Key).ToArray())displayed.Remove(id);
        var valid=batch.Where(n=>n!=null&&Valid(n,now)).DistinctBy(n=>n.Id).ToArray();
        pending=valid.Where(n=>!displayed.ContainsKey(n.Id)).ToArray();
        return valid.Where(n=>displayed.ContainsKey(n.Id)).Select(n=>n.Id).ToArray();
    }
    internal GuestNotice? Next(DateTimeOffset now,bool interactive,bool centerActive){
        if(!interactive||centerActive)return null;
        return pending.FirstOrDefault(n=>n.Kind=="center"&&n.Expires>now)
            ??pending.LastOrDefault(n=>n.Kind=="toast"&&n.Expires>now);
    }
    internal void Displayed(GuestNotice n){
        displayed[n.Id]=n.Expires;
        pending=pending.Where(x=>x.Id!=n.Id&&(n.Kind!="toast"||x.Kind!="toast")).ToArray();
    }
    internal void Clear(){displayed.Clear();pending=[];}
}


// Expiry limits delivery and suspended lifetime. An uninterrupted display gets its
// full configured duration. No wall-clock changes can extend a running countdown.
internal sealed class GuestNoticeClock {
    readonly long resumeUntil;
    long end;
    long? pausedAt;
    internal int DurationMs {get;}
    internal bool Paused=>pausedAt.HasValue;
    internal GuestNoticeClock(GuestNotice n,long now,DateTimeOffset utc){
        DurationMs=1000*Math.Clamp(n.DurationSeconds??5,1,n.Kind=="center"?30:300);
        end=now+DurationMs;
        resumeUntil=now+(long)Math.Clamp((n.Expires-utc).TotalMilliseconds,0,120000);
    }
    internal int TimeoutMs(long now)=>(int)Math.Max(0,(Paused?resumeUntil:end)-now);
    internal int Remaining(long now)=>TimeoutMs(now)==0?0:(int)Math.Clamp(end-(pausedAt??now),0L,DurationMs);
    internal int Seconds(long now)=>(Remaining(now)+999)/1000;
    internal double Fraction(long now)=>Remaining(now)/(double)DurationMs;
    internal bool SetPaused(bool pause,long now){
        if(TimeoutMs(now)==0)return false;
        if(pause&&!Paused)pausedAt=now;
        if(!pause&&pausedAt is {} start){end+=Math.Max(0,now-start);pausedAt=null;}
        return TimeoutMs(now)>0;
    }
}
