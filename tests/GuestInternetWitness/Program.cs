void Require(bool condition,string message){if(!condition)throw new InvalidOperationException(message);}
var clock=new FixtureClock();
var witness=new GuestInternetSessionWitness(clock);
var expected=new GuestDesktopStamp(1,100,150,0,42,110,"fixture-user");
GuestDesktopStamp? snapshot=expected;
GuestDesktopStamp? Read()=>snapshot;
Require(witness.CurrentGeneration==null && witness.Issue(Read)==null,"Unregistered lifecycle accepted");
witness.Start();
var heartbeat=witness.CurrentGeneration ?? throw new InvalidOperationException("Missing initial generation");
witness.SessionChanged(); // Lock and unlock before the server replies.
witness.SessionChanged();
bool observed=false;
Require(witness.Issue(()=>{observed=true;return expected;},heartbeat)==null && !observed,
    "A request from the previous desktop survived lock/unlock");
var current=witness.CurrentGeneration ?? throw new InvalidOperationException("Missing current generation");
var valid=witness.Issue(Read,current) ?? throw new InvalidOperationException("Current generation rejected");
Require(witness.CurrentGeneration!=current && witness.Issue(Read,current)==null && witness.Consume(valid,Read),
    "Stale request superseded a newer valid permit");
var one=witness.Issue(Read)??throw new InvalidOperationException("Fresh witness unavailable");
Require(witness.Consume(one,Read),"Fresh one-shot confirmation denied");
Require(!witness.Consume(one,Read),"Replay accepted");
var concurrent=witness.Issue(Read)??throw new InvalidOperationException();
int accepted=0;
Parallel.For(0,32,_=>{if(witness.Consume(concurrent,Read))Interlocked.Increment(ref accepted);});
Require(accepted==1,"Concurrent replay accepted");
var beforeLock=witness.Issue(Read)??throw new InvalidOperationException();
witness.SessionChanged(); // Lock.
witness.SessionChanged(); // Unlock; desktop looks identical again.
Require(!witness.Consume(beforeLock,Read),"Revoked permit resurrected after lock/unlock");
var beforeUnknown=witness.Issue(Read)??throw new InvalidOperationException();
witness.SessionChanged(); // Unknown reason, same deny behavior.
Require(!witness.Consume(beforeUnknown,Read),"Unknown notification left stale permit");
foreach(var changed in new[]{expected with{Session=2},expected with{Logon=101},expected with{Connected=151},expected with{Disconnected=149},expected with{Pid=43},expected with{Started=111},expected with{Owner="other"}}){
    snapshot=expected;var issued=witness.Issue(Read)??throw new InvalidOperationException();
    snapshot=changed;Require(!witness.Consume(issued,Read),"Changed session or process accepted");
    snapshot=expected;Require(!witness.Consume(issued,Read),"Invalidated session resurrected");
}
var beforeUnknownQuery=witness.Issue(Read)??throw new InvalidOperationException();
snapshot=null;Require(!witness.Consume(beforeUnknownQuery,Read),"Missing current proof accepted");
Require(witness.Issue(Read)==null,"Old client without proof accepted");
snapshot=expected;
var beforeExpiry=witness.Issue(Read)??throw new InvalidOperationException();
clock.Advance(TimeSpan.FromSeconds(5));
Require(!witness.Consume(beforeExpiry,Read),"Expired permit accepted");
Require(witness.Issue(()=>{clock.Advance(TimeSpan.FromSeconds(5));return expected;})==null,
    "Slow independent observation outlived its permit");
var beforeConcurrentChange=witness.Issue(Read)??throw new InvalidOperationException();
Require(!witness.Consume(beforeConcurrentChange,()=>{witness.SessionChanged();return expected;}),"Event during independent query ignored");
Require(witness.Issue(()=>{witness.SessionChanged();return expected;})==null,"Issuance raced with session change");
var beforeError=witness.Issue(Read)??throw new InvalidOperationException();
Require(!witness.Consume(beforeError,()=>throw new InvalidOperationException("fixture")),"Observation failure accepted");
var beforeStop=witness.Issue(Read)??throw new InvalidOperationException();
witness.Stop();Require(witness.CurrentGeneration==null && witness.Issue(Read)==null&&!witness.Consume(beforeStop,Read),"Stopped witness accepted");
witness.Start();Require(!witness.Consume(beforeStop,Read),"Service restart revived permit");
var invalid=new GuestDesktopStamp(0,0,0,0,0,0,"");
Require(witness.Issue(()=>invalid)==null,"Invalid proof accepted");
// Layout and eligibility are synthetic; the native WTS query still requires physical acceptance.
var now=TimeSpan.FromHours(2).Ticks;
var wts=new GuestInternetDesktopObservation{Level=1,Session=1,State=0,Flags=1,Logon=1,Connected=2,LastInput=now,Current=now};
Require(System.Runtime.InteropServices.Marshal.SizeOf<GuestInternetDesktopObservation>()==232,"Expected WTSInfoEx x64 size");
Require(wts.Eligible(1,now,true),"Valid unlocked console denied");
Require(!wts.Eligible(2,now,true),"Other console session accepted");
Require(!wts.Eligible(1,now,false),"Remote desktop or unverified protocol accepted");
Require(!wts.Eligible(uint.MaxValue,now,true),"Disconnected physical console accepted");
foreach(var denied in new[]{wts with{Level=2},wts with{Flags=0},wts with{Flags=-1},wts with{State=4},wts with{Session=0},wts with{Logon=0},wts with{Disconnected=3},wts with{Current=now-TimeSpan.FromSeconds(11).Ticks},wts with{Current=now+TimeSpan.FromSeconds(3).Ticks}})
    Require(!denied.Eligible(1,now,true),"Unknown/locked/remote/stale WTS proof accepted");
Console.WriteLine("PASS: independent session generation, fail-closed proof, event races, one-shot/replay, expiry and restart (synthetic only)");
sealed class FixtureClock:TimeProvider {
    long ticks;
    public override long TimestampFrequency=>TimeSpan.TicksPerSecond;
    public override long GetTimestamp()=>Interlocked.Read(ref ticks);
    internal void Advance(TimeSpan by)=>Interlocked.Add(ref ticks,by.Ticks);
}
