// Per-configuration circuit breaker. Only confirmed SMB network failures open it.
// A trial never replays an earlier operation, and its slot is held until actual I/O completes.
internal sealed class NasRecoveryGate {
    internal readonly record struct Attempt(string Key,long Generation,bool Trial);
    sealed class State { internal int Failures; internal long Until; internal long Generation; internal bool Trial; internal int Active; }
    readonly object gate=new();
    readonly Dictionary<string,State> states=new(StringComparer.Ordinal);
    long generation;
    internal static bool NetworkFailure(int code)=>code is 53 or 64 or 67 or 121 or 1231 or 1232 or 1460 or 11001 or 11002;
    internal Attempt Enter(string key,long now){
        lock(gate){
            if(!states.TryGetValue(key,out var state)){
                if(states.Count>=256){
                    foreach(var stale in states.Where(x=>x.Value.Active==0&&!x.Value.Trial&&x.Value.Until<=now).Select(x=>x.Key).ToArray())states.Remove(stale);
                    if(states.Count>=256)throw new NasRecoveryPending();
                }
                states[key]=state=new State{Generation=++generation};
            }
            if(state.Trial||now<state.Until)throw new NasRecoveryPending();
            bool trial=state.Failures>0;
            if(trial)state.Trial=true;
            state.Active++;
            return new(key,state.Generation,trial);
        }
    }
    internal void Complete(Attempt attempt,long now,bool success,int code){
        lock(gate){
            if(!states.TryGetValue(attempt.Key,out var state))return;
            state.Active--;
            if(state.Generation!=attempt.Generation)return;
            if(NetworkFailure(code)){
                state.Failures=Math.Min(state.Failures+1,4);
                state.Until=now+Math.Min(60000,5000L*(1L<<state.Failures));
                state.Trial=false;
                state.Generation=++generation; // stale concurrent completions cannot reopen or clear this failure
            }else if(attempt.Trial){
                state.Failures=0;state.Until=0;state.Trial=false;state.Generation=++generation;
            }
            // Non-network failures do not count as outage evidence; a trial releases its slot.
        }
    }
    internal static void SelfTest(){
        var g=new NasRecoveryGate();
        var a=g.Enter("club-A",0);var concurrent=g.Enter("club-A",0);
        g.Complete(a,100,false,53);g.Complete(concurrent,101,true,0);
        void Block(string key,long now){try{g.Enter(key,now);throw new Exception("SMB gate did not block");}catch(NasRecoveryPending){}}
        Block("club-A",10099);
        var other=g.Enter("club-B",101);g.Complete(other,102,false,1326);
        var otherRetry=g.Enter("club-B",103);g.Complete(otherRetry,104,true,0);
        var trial=g.Enter("club-A",10100);Block("club-A",10101);
        g.Complete(trial,10102,false,64);Block("club-A",30101);
        var recovered=g.Enter("club-A",30102);g.Complete(recovered,30103,true,0);
        var fresh=g.Enter("club-A",30104);if(fresh.Trial)throw new Exception("SMB retry reset");
        var first=g.Enter("club-C",0);var second=g.Enter("club-C",0);
        g.Complete(first,10,true,0);g.Complete(second,11,false,53);Block("club-C",12);
        var config=g.Enter("club-A:new",100);g.Complete(config,101,true,0);
        if(NetworkFailure(5)||NetworkFailure(1219)||NetworkFailure(1326)||!NetworkFailure(1460))throw new Exception("SMB failure classification");
        Console.WriteLine("PASS: SMB outage cooldown, independent configurations, stale completion and recovery");
    }
}
internal sealed class NasRecoveryPending:IOException {
    internal NasRecoveryPending():base("SMB: временно недоступен. Дождитесь повторной проверки и обновите каталог; изменения не повторяются автоматически."){}
}
