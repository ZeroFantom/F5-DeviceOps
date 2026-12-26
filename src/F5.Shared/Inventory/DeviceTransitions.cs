namespace F5.Shared;

/// <summary>Minute-only, observed state transitions; final bucket groups five fixed non-text keyboard controls. No event stream, individual key identity, or wheel claim.</summary>
[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
public sealed record DeviceTransitionMinute(int Samples,int CoveredMilliseconds,int[] Presses,int[] Releases,int[] Rapid,int[] HoldDrops);

/// <summary>Strict dimensions and privacy bounds for station/category aggregates.</summary>
public static class DeviceTransitions{
    /// <summary>Wire bucket order: five mouse buttons and one aggregated keyboard group.</summary>
    public static readonly string[] Controls=["mouse-left","mouse-right","mouse-middle","mouse-side1","mouse-side2","keyboard-group"];
    /// <summary>Only the ten already approved fixed non-text control states are sampled locally.</summary>
    public const int InputCount=10;
    /// <summary>Hard ceiling for eligible observations per completed minute.</summary>
    public const int SampleLimit=3000;
    /// <summary>Longer gaps establish a new baseline instead of being counted as transitions.</summary>
    public const int MaxGapMs=35;
    /// <summary>Maximum observed release-to-press interval for a candidate, not hardware timing.</summary>
    public const int RapidMs=30;
    /// <summary>Minimum observed preceding hold for an interrupted-hold candidate.</summary>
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
