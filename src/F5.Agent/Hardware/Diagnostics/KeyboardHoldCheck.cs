namespace F5.AgentInternal;

/// <summary>Deliberate focused operator test, never a background keyboard monitor. A premature release alone is inconclusive.</summary>
internal sealed class KeyboardHoldCheck{
    internal string? Control{get;private set;}
    internal bool Armed{get;private set;}
    internal bool? Result{get;private set;}
    long pressedAt=-1,releasedAt=-1;
    internal void Begin(){Control=null;Armed=true;Result=null;pressedAt=releasedAt=-1;}
    internal void Press(string control,long now){
        if(!Armed||Result!=null)return;
        if(Control==null){Control=control;pressedAt=now;return;}
        if(control!=Control)return;
        if(releasedAt>=0){
            if(now>=releasedAt&&now-releasedAt<=30){Result=false;Armed=false;}
            else{pressedAt=now;releasedAt=-1;}
        }
        // A held key generating repeat down events does not restart its timer.
    }
    internal void Release(string control,long now){
        if(!Armed||control!=Control||pressedAt<0||releasedAt>=0)return;
        var duration=now-pressedAt;pressedAt=-1;
        if(duration>=5000){Result=true;Armed=false;}
        else if(duration>=500)releasedAt=now;
        else{Control=null;releasedAt=-1;}
    }
    internal bool Ready(long now)=>Armed&&pressedAt>=0&&now-pressedAt>=5000;
    internal void Cancel(){Armed=false;pressedAt=releasedAt=-1;if(Result==null)Control=null;}
    internal static void SelfTest(){
        var x=new KeyboardHoldCheck();x.Begin();x.Press("A",0);x.Press("A",2500);
        if(!x.Ready(5000))throw new Exception("Hold autorepeat reset");
        x.Release("A",5001);if(x.Result!=true)throw new Exception("Explicit hold success");
        x.Begin();x.Press("B",0);x.Release("B",600);if(x.Result!=null)throw new Exception("Intentional release misclassified");
        x.Press("B",625);if(x.Result!=false)throw new Exception("Suspected hold interruption missing");
        x.Begin();x.Press("C",0);x.Release("C",600);x.Cancel();x.Press("C",625);
        if(x.Result!=null)throw new Exception("Cross-focus candidate");
        x.Begin();x.Press("A",0);x.Release("A",600);x.Press("A",650);if(x.Result!=null)throw new Exception("Deliberate repeat treated as fault");
    }
}
