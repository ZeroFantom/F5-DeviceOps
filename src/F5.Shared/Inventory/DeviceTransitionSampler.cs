namespace F5.Shared;

/// <summary>Local-only sampler. Holds one ephemeral state/timing slot per fixed non-text control and exposes only category totals. Never stores event sequences.</summary>
public sealed class DeviceTransitionSampler{
    sealed class State {internal bool Down;internal long Pressed=-1,Released=-1;internal bool PreviousLongHold;}
    readonly State[] controls=Enumerable.Range(0,DeviceTransitions.InputCount).Select(_=>new State()).ToArray();
    readonly Dictionary<long,DeviceTransitionMinute> completed=new();
    readonly int[] presses=new int[DeviceTransitions.Controls.Length],releases=new int[DeviceTransitions.Controls.Length],rapid=new int[DeviceTransitions.Controls.Length],holdDrops=new int[DeviceTransitions.Controls.Length];
    long minute=-1,last=-1;int samples,covered;
    /// <summary>Ends continuity on unknown focus/desktop, gaps, session change or new minute. Historical category totals remain, no timing crosses a boundary.</summary>
    public void Break(){last=-1;foreach(var s in controls){s.Down=false;s.Pressed=s.Released=-1;s.PreviousLongHold=false;}}
    void Close(){
        if(samples>0&&minute>=0){completed[minute]=new(samples,covered,(int[])presses.Clone(),(int[])releases.Clone(),(int[])rapid.Clone(),(int[])holdDrops.Clone());}
        while(completed.Count>3)completed.Remove(completed.Keys.Min());
        samples=covered=0;Array.Clear(presses);Array.Clear(releases);Array.Clear(rapid);Array.Clear(holdDrops);Break();
    }
    /// <summary>Consume one fixed bitmask reading synchronously. An initial state or a gap is baseline, not a counted transition.</summary>
    public void Observe(long utcMinute,long monotonicMs,ushort down){
        if(utcMinute<0||monotonicMs<0||(down>>DeviceTransitions.InputCount)!=0){Break();return;}
        if(utcMinute!=minute){Close();minute=utcMinute;}
        if(samples>=DeviceTransitions.SampleLimit){Break();return;}
        if(last<0||monotonicMs<=last||monotonicMs-last>DeviceTransitions.MaxGapMs){
            Break();
            for(var i=0;i<controls.Length;i++)controls[i].Down=(down&(1<<i))!=0;
        }else{
            covered=Math.Min(60000,covered+(int)(monotonicMs-last));
            for(var i=0;i<controls.Length;i++){
                var c=controls[i];var current=(down&(1<<i))!=0;if(c.Down==current)continue;
                int bucket=Math.Min(i,DeviceTransitions.Controls.Length-1);
                if(current){
                    presses[bucket]++;
                    if(c.Released>=0&&monotonicMs-c.Released<=DeviceTransitions.RapidMs){
                        rapid[bucket]++;if(c.PreviousLongHold)holdDrops[bucket]++;
                    }
                    c.Pressed=monotonicMs;c.Released=-1;c.PreviousLongHold=false;
                }else{
                    releases[bucket]++;c.Released=monotonicMs;
                    c.PreviousLongHold=c.Pressed>=0&&monotonicMs-c.Pressed>=DeviceTransitions.HoldMinMs;
                    c.Pressed=-1;
                }
                c.Down=current;
            }
        }
        samples++;last=monotonicMs;
    }
    /// <summary>Retrieve an already completed UTC minute once; partial or future data stays local.</summary>
    public DeviceTransitionMinute? Take(long utcMinute,long nowMinute){
        if(utcMinute>=nowMinute)return null;
        if(minute==utcMinute){Close();minute=-1;}
        return completed.Remove(utcMinute,out var value)&&DeviceTransitions.Valid(value)?value:null;
    }
    /// <summary>Policy revocation/shutdown immediately erases all pending aggregates and ephemeral state.</summary>
    public void Reset(){Close();completed.Clear();minute=-1;Break();}
    /// <summary>Synthetic eligible-state, anomaly and privacy regression checks.</summary>
    public static void SelfTest(){
        var x=new DeviceTransitionSampler();const long m=10;
        x.Observe(m,0,0);x.Observe(m,25,1);
        for(int t=50;t<=550;t+=25)x.Observe(m,t,1); // long intentional hold, no autorepeat
        x.Observe(m,575,0);x.Observe(m,600,1);x.Observe(m,625,0);
        x.Observe(m,650,1<<5);x.Observe(m,675,0);x.Observe(m,700,1<<6); // two different fixed keys are not a repeat
        x.Break();x.Observe(m,725,0); // transition across a focus loss is not counted
        x.Observe(m,800,1);x.Observe(m,825,0); // gap establishes a new baseline
        var data=x.Take(m,m+1)??throw new Exception("Missing transition totals");
        if(data.Presses[0]!=2||data.Releases[0]!=3||data.Rapid[0]!=1||data.HoldDrops[0]!=1||
           data.Presses[5]!=2||data.Releases[5]!=1||data.Rapid[5]!=0||data.HoldDrops[5]!=0||
           data.Presses.Length!=6||x.Take(m,m+1)!=null)throw new Exception("Transition anomaly, grouped keyboard, repeat or gap handling");
        x.Observe(m+1,0,0);x.Observe(m+1,25,1);x.Reset();
        if(x.Take(m+1,m+2)!=null||!DeviceTransitions.Valid(null)||DeviceTransitions.Valid(data with{Rapid=[999,0,0,0,0,0]})||
           DeviceTransitions.Valid(data with{Presses=new int[10]}))throw new Exception("Transition revocation/privacy bounds");
        // Pure sampler benchmark (not the Win32 desktop polling cost).
        var trial=new DeviceTransitionSampler();var watch=System.Diagnostics.Stopwatch.StartNew();
        var alloc=GC.GetAllocatedBytesForCurrentThread();
        for(int i=0;i<100000;i++)trial.Observe(i/2400,i*25,(ushort)(i%2));
        watch.Stop();
        Console.WriteLine($"PASS: fixed sampled transitions, autorepeat, rapid and hold candidates, key grouping, gaps and revocation; pure sampler 100000 synthetic states in {watch.Elapsed.TotalMilliseconds:0.0} ms, allocations {GC.GetAllocatedBytesForCurrentThread()-alloc} bytes (not Windows performance)");
    }
}
