using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
namespace F5.Shared;

// The order is advisory and never contains launch arguments, URLs or workstation paths.
public sealed record AltCheck(string Profile,string Target,bool Ok,bool External,DateTimeOffset At){
    public const string Catalog="2.0.0";
    public static readonly IReadOnlyList<string> Profiles=Array.AsReadOnly(Enumerable.Range(1,14).Select(i=>i==1?"ALT":"ALT"+i).ToArray());
    public static bool Goal(string? target)=>target is "discord" or "youtube" or "warp";
    public static bool Valid(AltCheck? check,DateTimeOffset now)=>check!=null&&Profiles.Contains(check.Profile)&&Goal(check.Target)&&
        check.At>=now.AddMinutes(-3)&&check.At<=now.AddSeconds(15);
}
public sealed record AltHints(string Catalog,string[] Discord,string[] Youtube,string[] Warp){
    public IEnumerable<string> For(string target)=>Catalog!=AltCheck.Catalog?[]:
        (target switch{"discord"=>Discord,"youtube"=>Youtube,"warp"=>Warp,_=>null}??[]).Take(14).Where(AltCheck.Profiles.Contains).Distinct();
}
public sealed record GuestConnectionRequest(string? Target=null,string? JobId=null);
public sealed record GuestConnectionStatus(string JobId,string State,string Message);
public static class GuestConnection {
    public const string Origin="guest-profile";
    public static string? Command(string? target)=>target switch{
        "discord" or "youtube"=>CommandId.FixApexNetwork,"warp"=>CommandId.FixApexWarp,_=>null};
    public static bool Valid(Job j)=>j.Origin==Origin&&Command(j.Actor) is {} kind&&kind==j.Kind&&j.Color==null;
}
