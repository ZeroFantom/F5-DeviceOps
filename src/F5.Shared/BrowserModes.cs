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
    public static bool Valid(BrowserMode[]? rows)=>rows is {Length:4}&&rows.All(r=>r!=null&&Browsers.Any(b=>b.Key==r.Key)&&r.State is "normal" or "disabled" or "forced" or "unknown")&&rows.Select(r=>r.Key).Distinct().Count()==4;
    public static BrowserMode[] Read(){
        if(!OperatingSystem.IsWindows())return Browsers.Select(b=>new BrowserMode(b.Key,"unknown")).ToArray();
        try{
            using var root=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64);
            return Browsers.Select(b=>{
                try{
                    using var key=root.OpenSubKey(b.Path);
                    var raw=key?.GetValue(b.Name);
                    if(b.Key=="firefox"&&key?.GetValue("DisablePrivateBrowsing") is int legacy&&legacy!=0)
                        return new BrowserMode(b.Key,"disabled");
                    return new BrowserMode(b.Key,raw==null?"normal":raw is int n?State(n):"unknown");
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
        Console.WriteLine("PASS: fixed browser scopes and explicit desired policy");
    }
}
