using F5.Shared;
using System.Security.Cryptography;
using System.Text;

// Model passports never store station identifiers, personal preferences, or raw EDID instance paths.
internal static class SeatPreferences {
    internal record Passport(string Model,string Code,double? Diagonal,string? Curvature,int? NativeWidth,int? NativeHeight,int? MaxHz,string? SourceUrl,DateTimeOffset CheckedAt,long Revision);
    internal record Update(bool Confirm,string Model,string Code,double? Diagonal,string? Curvature,int? NativeWidth,int? NativeHeight,int? MaxHz,string? SourceUrl,long Revision);
    internal record Row(string Id,string Name,string Club,bool Online,DateTimeOffset? ModeAt,int? Width,int? Height,int? Hertz,DateTimeOffset? DetailAt,string? Model,string? Code,int? WidthCm,int? HeightCm,string? ApproxClass,Passport? Passport=null,long? RamBytes=null,string[]? Gpus=null,MonitorSources.Lookup[]? Lookups=null);
    static bool Fresh(DateTimeOffset? at,DateTimeOffset now,int minutes)=>at is {} v&&v<=now.AddMinutes(1)&&now-v<=TimeSpan.FromMinutes(minutes);
    internal static bool ValidSize(MonitorIdentity m)=>m.WidthCm==null&&m.HeightCm==null||m.WidthCm is >=10 and <=120&&m.HeightCm is >=10 and <=120;
    internal static string Key(string model,string code)=>"monitor-passport:v1:"+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(model.Trim().ToUpperInvariant()+"\u001f"+code.Trim().ToUpperInvariant())));
    static bool Text(string? s)=>s is {Length:>0 and <=256}&&!s.Any(char.IsControl)&&s==s.Trim();
    internal static bool Valid(Update r)=>r.Confirm&&Text(r.Model)&&Text(r.Code)&&r.Revision is >=0 and <long.MaxValue
        &&(r.Diagonal==null||double.IsFinite(r.Diagonal.Value)&&r.Diagonal is >=10 and <=65)
        &&r.Curvature is (null or "flat" or "curved")&&(r.NativeWidth==null&&r.NativeHeight==null||r.NativeWidth is >=640 and <=16384&&r.NativeHeight is >=480 and <=16384)
        &&(r.MaxHz==null||r.MaxHz is >=30 and <=1000)
        &&(r.SourceUrl==null||r.SourceUrl.Length<=1024&&Uri.TryCreate(r.SourceUrl,UriKind.Absolute,out var url)&&url.Scheme=="https"&&url.UserInfo.Length==0&&url.IsDefaultPort);
    internal static string? ApproxClass(int? w,int? h){
        if(w is not int x||h is not int y||x<10||y<10)return null;
        static double Inches(int a,int b)=>Math.Sqrt(a*a+b*b)/2.54;
        // EDID is rounded/truncated in cm. A classification must contain the entire plausible interval.
        var lo=Inches(x-1,y-1);var hi=Inches(x+1,y+1);
        (string Name,double Lo,double Hi)[] ranges=[("24",23,25.5),("27",26,28.5),("32",30,34)];
        foreach(var r in ranges)if(lo>=r.Lo&&hi<=r.Hi)return r.Name;
        return ranges.All(r=>hi<r.Lo||lo>r.Hi)?"other":null;
    }
    internal static Row Observe(AgentView a,HardwareReading? reading,StationInventory? inv,DateTimeOffset now){
        var s=reading?.Sample;
        var mode=inv is {Online:true,Error:null}&&Fresh(inv.At,now,15)&&inv.Displays.Count(x=>x.Primary)==1?inv.Displays.Single(x=>x.Primary):null;
        if(mode is {Width:<=0} or {Height:<=0})mode=null;
        var active=mode?.Code;
        var detail=a.ServiceOnline&&Fresh(reading?.At,now,3)&&Fresh(s?.DetailedAt,now,15)&&s!=null&&s.FreshDetail!=false&&!s.Warnings.Any(x=>x.StartsWith("Monitor EDID:",StringComparison.OrdinalIgnoreCase)||x.StartsWith("Detailed inventory refresh pending",StringComparison.OrdinalIgnoreCase));
        MonitorIdentity? identity=null;
        if(detail&&!string.IsNullOrWhiteSpace(active)&&inv!.Displays.Count(x=>string.Equals(x.Code,active,StringComparison.OrdinalIgnoreCase))==1){
            var matching=(s?.Monitors??[]).Where(x=>string.Equals(x.Code,active,StringComparison.OrdinalIgnoreCase)).ToArray();
            if(matching.Length==1)identity=matching[0];
        }
        return new(a.Id,a.Name,a.Club,a.Online,mode==null?null:inv?.At,mode?.Width,mode?.Height,mode?.Hertz is >0?mode.Hertz:null,
            identity==null?null:s?.DetailedAt,identity?.Model,identity?.Code,identity?.WidthCm,identity?.HeightCm,ApproxClass(identity?.WidthCm,identity?.HeightCm),
            RamBytes:a.ServiceOnline&&Fresh(reading?.At,now,3)?s?.RamTotal:null,Gpus:detail?s?.Gpus.Select(x=>x.Name).ToArray():null);
    }
    internal static void SelfTest(){
        var now=DateTimeOffset.UtcNow;
        var a=new AgentView("a","PC-A","club",now,null,[],true,true);
        var sample=new HardwareSample(null,null,null,16000000000,null,null,null,null,[],[],[],[],DetailedAt:now,Monitors:[new("Model","CODE",54,30)]);
        var inv=new StationInventory(now,[],[new("Primary","CODE",1920,1080,144,true)],true,null);
        var row=Observe(a,new(now,sample),inv,now);
        if(row.ApproxClass!="24"||row.Model!="Model"||row.Hertz!=144||ApproxClass(60,34)!="27"||ApproxClass(70,39)!="32")throw new Exception("Monitor matching");
        if(Observe(a,new(now,sample),inv with{Displays=[..inv.Displays,new("Other","CODE",1920,1080,60,false)]},now).Model!=null||
            Observe(a,new(now,sample),inv with{At=now.AddHours(-1)},now).Width!=null||
            Observe(a,new(now,sample with{Monitors=[new("Model","CODE")]}),inv,now).ApproxClass!=null||
            Key(" Model ","code")!=Key("MODEL","CODE")||Key("Model","CODE")==Key("Other","CODE"))throw new Exception("Stale, ambiguous or legacy monitor");
        Console.WriteLine("PASS: active primary monitor, EDID class, stale/ambiguous/legacy inventory and model cache identity");
    }
}
