using Microsoft.Win32;

namespace F5.Shared;

/// <summary>Observed machine registry policy, not proof of effective policy in a running browser.</summary>
public record BrowserMode(string Key,string State);

public static class BrowserModes {
    public record Spec(string Key,string Label,string Path,string Name);
    public static readonly Spec[] Browsers=[
        new("edge","Microsoft Edge",@"SOFTWARE\Policies\Microsoft\Edge","InPrivateModeAvailability"),
        new("yandex","Яндекс Браузер",@"SOFTWARE\Policies\YandexBrowser","IncognitoModeAvailability"),
        new("firefox","Firefox",@"SOFTWARE\Policies\Mozilla\Firefox","PrivateBrowsingModeAvailability"),
        new("chrome","Google Chrome",@"SOFTWARE\Policies\Google\Chrome","IncognitoModeAvailability")
    ];
    public static bool Command(string? kind)=>TryCommand(kind,out _,out _);
    public static bool TryCommand(string? kind,out string scope,out int value){
        scope="";value=0;
        if(kind==null)return false;
        foreach(var key in Browsers.Select(b=>b.Key).Append("all")){
            if(kind=="browser-"+key+"-force"){scope=key;value=2;return true;}
            if(kind=="browser-"+key+"-normal"){scope=key;return true;}
        }
        return false;
    }
    public static string State(int? value)=>value switch{null or 0=>"normal",1=>"disabled",2=>"forced",_=>"unknown"};
    // A non-DWORD or conflicting legacy Firefox policy is not safe to treat as normal.
    public static string ObservedState(object? raw,bool dword,object? legacy=null,bool legacyDword=true){
        if(legacy!=null&&(!legacyDword||legacy is not int l||l is not (0 or 1)))return "unknown";
        if(raw!=null&&(!dword||raw is not int))return "unknown";
        var state=State(raw as int?);
        if(legacy is int n&&n==1)return state=="forced"||state=="unknown"?"unknown":"disabled";
        return state;
    }
    public static bool Valid(BrowserMode[]? rows)=>rows is {Length:4}&&rows.All(r=>r!=null&&Browsers.Any(b=>b.Key==r.Key)&&r.State is "normal" or "disabled" or "forced" or "unknown")&&rows.Select(r=>r.Key).Distinct().Count()==4;
    /// <summary>Require known observed policy for the requested scope only.</summary>
    public static bool ReadyForCommand(string? kind,BrowserMode[]? rows)=>TryCommand(kind,out var scope,out _)&&Valid(rows)&&rows!.Where(r=>scope=="all"||r.Key==scope).All(r=>r.State!="unknown");
    public static BrowserMode[] Read(){
        if(!OperatingSystem.IsWindows())return Browsers.Select(b=>new BrowserMode(b.Key,"unknown")).ToArray();
        try{
            using var root=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64);
            return Browsers.Select(b=>{
                try{
                    using var key=root.OpenSubKey(b.Path);
                    var raw=key?.GetValue(b.Name,null,RegistryValueOptions.DoNotExpandEnvironmentNames);
                    var legacy=b.Key=="firefox"?key?.GetValue("DisablePrivateBrowsing",null,RegistryValueOptions.DoNotExpandEnvironmentNames):null;
                    return new BrowserMode(b.Key,ObservedState(raw,raw==null||key!.GetValueKind(b.Name)==RegistryValueKind.DWord,
                        legacy,legacy==null||key!.GetValueKind("DisablePrivateBrowsing")==RegistryValueKind.DWord));
                }catch{return new BrowserMode(b.Key,"unknown");}
            }).ToArray();
        }catch{return Browsers.Select(b=>new BrowserMode(b.Key,"unknown")).ToArray();}
    }
    public static void SelfTest(){
        foreach(var b in Browsers.Select(b=>b.Key).Append("all")){
            if(!TryCommand("browser-"+b+"-force",out var key,out var mode)||key!=b||mode!=2||
               !TryCommand("browser-"+b+"-normal",out key,out mode)||key!=b||mode!=0)throw new Exception("Browser command mapping");
        }
        if(Command("browser-other-force")||Command("browser-all-disabled")||State(1)!="disabled"||State(2)!="forced"||State(null)!="normal"||Valid([]))throw new Exception("Browser mode validation");
        if(ObservedState(null,true)!="normal"||ObservedState(2,true)!="forced"||ObservedState("2",false)!="unknown"||
           ObservedState(0,true,1,true)!="disabled"||ObservedState(2,true,1,true)!="unknown"||
           ObservedState(0,true,"1",false)!="unknown"||ObservedState(0,true,3,true)!="unknown")throw new Exception("Browser observed policy validation");
        var partial=Browsers.Select(b=>new BrowserMode(b.Key,b.Key=="firefox"?"unknown":"normal")).ToArray();
        if(!ReadyForCommand("browser-edge-force",partial)||ReadyForCommand("browser-firefox-normal",partial)||ReadyForCommand("browser-all-force",partial)||ReadyForCommand("browser-edge-force",null))throw new Exception("Browser scope readiness");
        Console.WriteLine("PASS: fixed browser scopes and explicit desired policy");
    }
}
