namespace F5.Shared;

// A recording carries only semantic UIA events. No raw input, values, paths or screenshots.
public sealed record RecordingStep(int AtMs,string Kind,string Name,string Window="",string AutomationId="");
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
    public static bool Target(string? kind)=>kind=="application"||GuestScenarioCatalog.Find(kind)!=null||Installer(kind);
    public static bool ValidOrder(RecordingOrder order)=>Guid.TryParseExact(order.Id,"N",out _)&&Target(order.Target)&&
        (order.Command is "start" or "pause" or "resume" or "stop"||order.Command=="play"&&!Installer(order.Target));
    public static bool Done(string phase)=>phase is "stopped" or "failed";
    static bool Label(string? value,int limit)=>!string.IsNullOrWhiteSpace(value)&&value.Length<=limit&&!value.Any(char.IsControl);
    public static bool Valid(string target,RecordingFrame frame){
        if(!Target(target)||!Guid.TryParseExact(frame.Id,"N",out _)||frame.Phase is not ("waiting" or "recording" or "paused" or "stopped" or "failed")||
            frame.Hint is not (null or "waiting" or "focus" or "listening" or "missed" or "closed" or "local-pause")||
            frame.Steps is not {Length:<=Limit}||frame.Phase=="waiting"&&frame.Steps.Length>0||
            (frame.Phase=="failed"?frame.Error is not ("cancelled" or "busy" or "unavailable" or "unsupported" or "package" or "expired"):frame.Error!=null)||
            frame.Application is {} app&&(!Label(app,80)||app.IndexOfAny(['\\','/',':'])>=0)||
            frame.Sha256!=null&&(!Installer(target)||!CentralAssets.HashValid(frame.Sha256)))return false;
        int previous=0;
        foreach(var step in frame.Steps){
            if(!ValidStep(target,frame.Sha256,step)||step.AtMs<previous)return false;
            previous=step.AtMs;
        }
        return true;
    }
    public static bool Replayable(string target,RecordingPlan? plan)=>
        plan is {Steps.Length:>0 and <=Limit}&&Target(target)&&!Installer(target)&&
        Label(plan.Application,80)&&plan.Application==plan.Application.Trim()&&
        !plan.Application.StartsWith("F5.",StringComparison.OrdinalIgnoreCase)&&
        plan.Application.All(c=>char.IsLetterOrDigit(c)||c is '-' or '_' or '.' or ' ')&&
        plan.Steps.All(s=>ValidStep(target,null,s)&&(s.Kind!="shortcut"||plan.Application.Equals("explorer",StringComparison.OrdinalIgnoreCase)));
    public static bool ValidStep(string target,string? sha,RecordingStep step){
        if(step==null||step.AtMs<0||step.AtMs>Minutes*60_000||(step.Kind is not ("button" or "tab")&&!(target=="application"&&step.Kind=="shortcut"))||
           !Label(step.Name,160)||step.Window==null||step.AutomationId==null)return false;
        if(Installer(target)){
            if(step.Kind!="button"||sha==null)return false;
            try{CentralAssets.ValidateScenario(new(1,target,sha,[new(step.Window,step.Name,step.AutomationId)]));}
            catch(InvalidDataException){return false;}
            return true;
        }
        return step.Window==""&&step.AutomationId==""&&step.Name.Length<=80&&
            (target=="application"||GuestScenarioCatalog.Canonical(target,step.Kind,step.Name)==step.Name);
    }
}
