namespace F5.Shared;

// A recording carries only semantic UIA events. No raw input, values, paths or screenshots.
public sealed record RecordingStep(int AtMs,string Kind,string Name,string Window="",string AutomationId="",
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? Application=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    int? WindowIndex=null);
public sealed record RecordingFrame(string Id,string Phase,RecordingStep[] Steps,string? Application=null,string? Sha256=null,string? Error=null,string? Hint=null);
public sealed record RecordingOrder(string Id,string Target,string Command);
public sealed record RecordingControl(string LeaseId,string Command,string? Target=null,string? Key=null,int? Revision=null);
public sealed record RecordingPlayback(string Id,string State,int Completed);
public sealed record RecordingPlan(string Application,RecordingStep[] Steps);

public static class RecordingProtocol {
    public const int Limit=40;
    public const int Minutes=15;
    public static bool Installer(string? kind)=>kind is "update-ghub" or "update-nvidia-driver" or "update-nvidia-app"||
        kind!=null&&LauncherWorkflow.FromKind(kind)!=null;
    public static bool Target(string? kind)=>kind is "application" or "free"||GuestScenarioCatalog.Find(kind)!=null||Installer(kind);
    public static bool ValidOrder(RecordingOrder order)=>Guid.TryParseExact(order.Id,"N",out _)&&Target(order.Target)&&
        (order.Command is "start" or "pause" or "resume" or "stop"||order.Command=="play"&&!Installer(order.Target));
    public static bool Done(string phase)=>phase is "stopped" or "failed";
    static bool Label(string? value,int limit)=>!string.IsNullOrWhiteSpace(value)&&value.Length<=limit&&!value.Any(char.IsControl);
    public const string MultiWindow="Несколько окон";
    public static bool AllowedApplication(string? name)=>name is {Length:>0 and <=80}&&name==name.Trim()&&
        !name.StartsWith("F5.",StringComparison.OrdinalIgnoreCase)&&name.Any(char.IsLetterOrDigit)&&
        name.All(c=>char.IsLetterOrDigit(c)||c is '-' or '_' or '.' or ' ')&&
        name.ToLowerInvariant() is not ("logonui" or "credentialuibroker" or "consent" or "winlogon" or "lockapp" or
            "lsass" or "wininit" or "userinit" or "credentialui" or "keepass" or "keepassxc" or "bitwarden" or
            "1password" or "windowssecurity" or "securityhealthsystray");
    public static bool Valid(string target,RecordingFrame frame){
        if(!Target(target)||!Guid.TryParseExact(frame.Id,"N",out _)||frame.Phase is not ("waiting" or "recording" or "paused" or "stopped" or "failed")||
            frame.Hint is not (null or "waiting" or "focus" or "listening" or "missed" or "closed" or "local-pause")||
            frame.Steps is not {Length:<=Limit}||frame.Phase=="waiting"&&frame.Steps.Length>0||
            (frame.Phase=="failed"?frame.Error is not ("cancelled" or "busy" or "unavailable" or "unsupported" or "package" or "expired"):frame.Error!=null)||
            frame.Application is {} app&&(!Label(app,80)||app.IndexOfAny(['\\','/',':'])>=0)||
            target=="free"&&(frame.Application!=null||frame.Steps.Length>0)&&frame.Application!=MultiWindow||
            frame.Sha256!=null&&(!Installer(target)||!CentralAssets.HashValid(frame.Sha256)))return false;
        int previous=0;
        foreach(var step in frame.Steps){
            if(!ValidStep(target,frame.Sha256,step)||target=="free"&&step.WindowIndex==null||step.AtMs<previous)return false;
            previous=step.AtMs;
        }
        return true;
    }
    public static bool Replayable(string target,RecordingPlan? plan)=>
        plan is {Steps.Length:>0 and <=Limit}&&Target(target)&&!Installer(target)&&
        (target=="free"?plan.Application==MultiWindow:AllowedApplication(plan.Application))&&
        plan.Steps.All(s=>ValidStep(target,null,s)&&(target!="free"||s.WindowIndex!=null)&&(s.Kind!="shortcut"||
            string.Equals(s.Application??plan.Application,"explorer",StringComparison.OrdinalIgnoreCase)));
    public static bool ValidStep(string target,string? sha,RecordingStep step){
        if(step==null||step.AtMs<0||step.AtMs>Minutes*60_000||(step.Kind is not ("button" or "tab")&&!(target is "application" or "free"&&step.Kind=="shortcut"))||
           !Label(step.Name,160)||step.Window==null||step.AutomationId==null)return false;
        if(target=="free"){
            if(!AllowedApplication(step.Application)||step.WindowIndex is <1 or >Limit||
                step.Name.IndexOfAny(['\\','/','@'])>=0||step.Kind=="shortcut"&&
                !string.Equals(step.Application,"explorer",StringComparison.OrdinalIgnoreCase))return false;
        }else if(step.Application!=null||step.WindowIndex!=null)return false;
        if(Installer(target)){
            if(step.Kind!="button"||sha==null)return false;
            try{CentralAssets.ValidateScenario(new(1,target,sha,[new(step.Window,step.Name,step.AutomationId)]));}
            catch(InvalidDataException){return false;}
            return true;
        }
        return step.Window==""&&step.AutomationId==""&&step.Name.Length<=80&&
            (target is "application" or "free"||GuestScenarioCatalog.Canonical(target,step.Kind,step.Name)==step.Name);
    }
}
