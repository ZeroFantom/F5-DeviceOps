namespace F5.AgentInternal;

/// <summary>Локальная эвристика серии пиков, только во время добровольного теста. Не измеряет SPL.</summary>
internal sealed class MicrophoneSignalCheck {
    long? previous;
    int high;
    internal bool Observe(GuestAudio.MeterReading? sample,long ms){
        if(previous is {} t&&(ms<=t||ms-t<750||ms-t>1750))high=0;
        previous=ms;
        if(sample==null||sample.Muted||sample.Peak is not {} p||!float.IsFinite(p)||p<0.85f||p>1){high=0;return false;}
        high=Math.Min(high+1,6);return high>=6;
    }
    internal static void SelfTest(){
        var x=new MicrophoneSignalCheck();var loud=new GuestAudio.MeterReading(false,80,0.9f);
        for(int i=0;i<5;i++)if(x.Observe(loud,i*1000))throw new Exception("Premature signal warning");
        if(!x.Observe(loud,5000)||x.Observe(loud with{Muted=true},6000)||x.Observe(loud,7000)||x.Observe(loud,10000)||x.Observe(loud with{Peak=null},11000))throw new Exception("Signal check reset");
        var y=new MicrophoneSignalCheck();for(int i=0;i<10;i++)if(y.Observe(loud,i*10))throw new Exception("Fast samples must not count as sustained");
        Console.WriteLine("PASS: voluntary microphone peak check, mute, cadence and missing sample reset");
    }
}
