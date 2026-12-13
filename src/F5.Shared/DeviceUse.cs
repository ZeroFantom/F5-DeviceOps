namespace F5.Shared;

// Fixed non-text controls. Only totals for a completed UTC minute go on the wire.
public sealed record DeviceUseMinute(long Minute,int Samples,int[] Down,int Mic);
public static class DeviceUse {
    public static readonly string[] Controls=["mouse-left","mouse-right","mouse-middle","mouse-side1","mouse-side2","key-space","key-shift","key-ctrl","key-esc","key-tab"];
    public static bool Valid(DeviceUseMinute m,long now)=>m.Minute>=now-3&&m.Minute<now&&m.Samples is >=1 and <=12&&
        m.Down?.Length==Controls.Length&&m.Down.All(n=>n>=0&&n<=m.Samples)&&m.Mic is >=-1 and <=1;
}
