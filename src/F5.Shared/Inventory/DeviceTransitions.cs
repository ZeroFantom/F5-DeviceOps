namespace F5.Shared;

/// <summary>Minute-only, observed state transitions; final bucket groups five fixed non-text keyboard controls. No event stream, individual key identity, or wheel claim.</summary>
[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
public sealed record DeviceTransitionMinute(int Samples,int CoveredMilliseconds,int[] Presses,int[] Releases,int[] Rapid,int[] HoldDrops);

/// <summary>Strict dimensions and privacy bounds for station/category aggregates.</summary>
public static class DeviceTransitions{
    public static readonly string[] Controls=["mouse-left","mouse-right","mouse-middle","mouse-side1","mouse-side2","keyboard-group"];
    public const int InputCount=10;
    public const int SampleLimit=3000;
    public const int MaxGapMs=35;
    public const int RapidMs=30;
    public const int HoldMinMs=500;
    /// <summary>Only fixed-size category totals are admitted; high-frequency observations are not hardware events.</summary>
    public static bool Valid(DeviceTransitionMinute? report){
        if(report==null)return true;
        if(report.Samples is <1 or >SampleLimit||report.CoveredMilliseconds<0||report.CoveredMilliseconds>60000||
           report.CoveredMilliseconds>MaxGapMs*(report.Samples-1)||
           report.Presses?.Length!=Controls.Length||report.Releases?.Length!=Controls.Length||
           report.Rapid?.Length!=Controls.Length||report.HoldDrops?.Length!=Controls.Length)return false;
        for(var i=0;i<Controls.Length;i++){
            int max=(report.Samples-1)*(i==Controls.Length-1?5:1);
            if(report.Presses[i]<0||report.Presses[i]>max||report.Releases[i]<0||report.Releases[i]>max||
               report.Rapid[i]<0||report.Rapid[i]>report.Presses[i]||report.HoldDrops[i]<0||report.HoldDrops[i]>report.Rapid[i])return false;
        }
        return true;
    }
}
