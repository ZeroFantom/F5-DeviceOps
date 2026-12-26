using F5.Shared;

/// <summary>Короткие полномочия только отдельного явного перехода. После перезапуска ни одна попытка не восстанавливается.</summary>
internal sealed class LegacyTransitionAuthorizations(TimeProvider? timeProvider=null){
    readonly TimeProvider time=timeProvider??TimeProvider.System;
    readonly object gate=new();
    sealed record Entry(LegacyTransitionPermit Permit,Func<bool> StillAllowed,string Phase,bool Applied=false);
    readonly Dictionary<string,Entry> active=new(StringComparer.Ordinal);
    internal bool Begin(LegacyTransitionPermit permit,Func<bool> stillAllowed){
        var now=time.GetUtcNow();
        if(!permit.Valid(now)||!stillAllowed())return false;
        lock(gate){
            foreach(var key in active.Where(x=>x.Value.Permit.Until<=now).Select(x=>x.Key).ToArray())active.Remove(key);
            if(active.Count>=100||active.ContainsKey(permit.Station))return false;
            active[permit.Station]=new(permit,stillAllowed,"issued");return true;
        }
    }
    internal bool Check(string station,LegacyTransitionCheck request){
        Entry? row;lock(gate)row=active.GetValueOrDefault(station);
        if(row==null||request==null)return false;
        var p=row.Permit;var now=time.GetUtcNow();
        if(request.Attempt!=p.Attempt||request.Previous!=p.Previous||request.PreviousUpdater!=p.PreviousUpdater||
           request.Version!=p.Version||!string.Equals(request.KitSha256,p.KitSha256,StringComparison.OrdinalIgnoreCase)||
           !p.Corroborates(request.Context,request.History,request.NoUser,now)||!row.StillAllowed())return false;
        var next=request.Phase switch{"prepare" when row.Phase=="issued"=>"prepared","commit" when row.Phase=="prepared"=>"committed",_=>null};
        if(next==null)return false;
        lock(gate){
            if(active.GetValueOrDefault(station)!=row||!p.Valid(time.GetUtcNow()))return false;
            active[station]=row with{Phase=next,Applied=row.Applied||next=="committed"};return true;
        }
    }
    // A negative local report from the exact authenticated attempt can only revoke,
    // never grant. Retain the owner's already bound boot identity before returning.
    internal bool Deny(string station,LegacyTransitionCheck request,Action<UpdatePersistenceContext,UwfHistoryEvidence> remember){
        Entry? row;lock(gate)row=active.GetValueOrDefault(station);
        if(row==null||request==null||request.Phase!="deny")return false;
        var p=row.Permit;
        if(request.Attempt!=p.Attempt||request.Previous!=p.Previous||request.PreviousUpdater!=p.PreviousUpdater||
           request.Version!=p.Version||!string.Equals(request.KitSha256,p.KitSha256,StringComparison.OrdinalIgnoreCase)||
           !p.Context.Matches(request.Context)||request.History?.Blocks()!=true||!request.History.Valid(request.Context,time.GetUtcNow()))return false;
        remember(request.Context,request.History);
        lock(gate){if(active.GetValueOrDefault(station) is {} current&&current.Permit.Attempt==p.Attempt)active[station]=current with{Phase="denied"};}
        return true;
    }
    internal bool Committed(string station,string attempt){lock(gate){var entry=active.GetValueOrDefault(station);return entry?.Permit.Attempt==attempt&&entry.Applied;}}
    internal void Revoke(string station,string attempt){lock(gate){if(active.GetValueOrDefault(station)?.Permit.Attempt==attempt)active.Remove(station);}}
    internal static void SelfTest(){
        var now=DateTimeOffset.UtcNow;var ctx=new UpdatePersistenceContext(Guid.NewGuid().ToString("N"),["C:","E:"]);
        var history=new UwfHistoryEvidence("likely-unprotected",ctx.BootId,now,now.AddSeconds(-30),now.AddSeconds(-60));
        var p=new LegacyTransitionPermit(Guid.NewGuid().ToString("N"),Guid.NewGuid().ToString("N"),"1.2.2","1.2.1",ReleaseVersion.Current,new string('A',64),ctx,history,now.AddMinutes(2));
        var a=new LegacyTransitionAuthorizations();bool allowed=true;
        var q=new LegacyTransitionCheck(p.Attempt,"prepare",p.Previous,p.PreviousUpdater,p.Version,p.KitSha256,ctx,history,true);
        if(!a.Begin(p,()=>allowed)||a.Begin(p,()=>allowed)||a.Check(p.Station,q with{Phase="commit"})||
           a.Check(p.Station,q with{NoUser=false})||a.Check(p.Station,q with{KitSha256=new string('B',64)})||
           a.Check(p.Station,q with{Context=ctx with{Volumes=["C:"]}})||a.Check(Guid.NewGuid().ToString("N"),q)||
           !a.Check(p.Station,q)||a.Check(p.Station,q))throw new Exception("Legacy transition prepare admission");
        allowed=false;if(a.Check(p.Station,q with{Phase="commit"}))throw new Exception("Revoked legacy permission accepted");
        allowed=true;if(!a.Check(p.Station,q with{Phase="commit"})||a.Check(p.Station,q with{Phase="commit"}))throw new Exception("Legacy transition one-time commit");
        bool latched=false;
        var negative=history with{State="transition-pending",TransitionAt=now};
        if(!a.Deny(p.Station,q with{Phase="deny",History=negative},(c,h)=>latched=c.Matches(ctx)&&h.Blocks())||
           !latched||!a.Committed(p.Station,p.Attempt)||a.Check(p.Station,q with{Phase="commit"}))
            throw new Exception("Negative evidence cannot clear committed outcome or regrant");
        a.Revoke(p.Station,p.Attempt);if(a.Check(p.Station,q))throw new Exception("Legacy transition revoked");
        Console.WriteLine("PASS: explicit legacy migration exact station/attempt/version/hash/boot/volume/WTS, phase order and no replay");
    }
}
