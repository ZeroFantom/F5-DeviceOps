namespace F5.Shared;

public sealed record GuestNotice(string Id,string Kind,string Text,DateTimeOffset Expires,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] int? DurationSeconds=null);
public sealed record GuestState(bool Enabled,GuestNotice[] Notices,bool NetworkTools=false, AiResourceProfile? AiProfile=null,bool AiAutoDownload=false,bool UiAutomation=false,bool DisplayChanges=false,bool PeripheralChanges=false,bool WindowExploration=false,GuestStationTariff? Tariff=null,bool PoolEnabled=false,bool PoolHost=false,bool MinecraftHost=false,bool DesktopWidget=true);
public sealed record GuestNoticeAck(string Id);
public sealed record GuestTicketRequest(string Category,bool Confirmed);
public sealed record GuestTicketState(string Id,string Category,string Status,DateTimeOffset Created,DateTimeOffset Updated);
public static class GuestTicketCategories {
    public static bool Valid(string? key)=>key is "general" or "audio" or "peripheral" or "game" or "network";
    public static string Label(string? key)=>key switch{"audio"=>"Звук / микрофон","peripheral"=>"Периферия","game"=>"Игра / приложение","network"=>"Сеть",_=>"Помощь администратора"};
}
public sealed record GuestSource(string Url,string Text,DateTimeOffset Fetched);
public sealed record GuestKnowledge(GuestSource[] Sources);
public static class GuestSources {
    public const string Rules="https://f5center.com/rules";
    public const string Langame="https://wiki.langame.ru/books/langame-software/page/profil-lk-gostia";
    public static bool Known(string url)=>url is Rules or Langame;
}

public sealed record AiResourceProfile(string Key,string Model,int Context,int Input,int Output);
public static class AiResourceProfiles {
    public static readonly AiResourceProfile Economy=new("economy","qwen2.5-1.5b-instruct",2048,1792,128);
    public static readonly AiResourceProfile Standard=new("standard","qwen2.5-1.5b-instruct",4096,3584,384);
    public static readonly AiResourceProfile Balanced=new("balanced","qwen2.5-3b-instruct",6144,5504,512);
    public static readonly AiResourceProfile Enhanced=new("enhanced","qwen2.5-7b-instruct",8192,7296,768);
    public static AiResourceProfile? Find(string? key)=>key switch{"economy"=>Economy,"standard"=>Standard,"balanced"=>Balanced,"enhanced"=>Enhanced,_=>null};
    public static bool Valid(AiResourceProfile? profile)=>profile!=null&&Find(profile.Key)==profile;
}
public sealed record AiTuningRequest(bool Confirm,string? Expected=null,bool? Automatic=null,bool? AutoDownload=null,string? Profile=null);

// Aggregate inference metrics only. Never include conversation, prompt, answer or local file paths.
public sealed record AiInference(DateTimeOffset At,string Profile,int? PromptTokens,int? CompletionTokens,int DurationMs);
public sealed record AiRuntime(DateTimeOffset At,string State,string? Profile=null,AiInference? Last=null,AiInference[]? Recent=null,AiPreparation? Preparation=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? ProbeIssue=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? SetupStage=null);
public sealed record AiPreparation(DateTimeOffset At,string Profile,string State);
public static class AiRuntimePolicy {
    public static bool Profile(string? p)=>p is "gaming" or "economy" or "standard" or "balanced" or "enhanced";
    public static bool Valid(AiRuntime? r,DateTimeOffset now){
        if(r==null)return true;
        if(r.At==default||r.At>now.AddMinutes(2)||r.State is not ("disabled" or "unloaded" or "loaded" or "busy" or "unknown"))return false;
        if(r.SetupStage is not (null or "installing" or "starting" or "checking" or "model" or "storage" or
            "permissions" or "invalid-package" or "download-failed" or "setup-failed" or "model-failed"))return false;
        if(r.ProbeIssue!=null&&(r.State!="unknown"||r.ProbeIssue is not ("cli-missing" or "profile-unknown" or "timeout" or "invalid-response" or "probe-failed")))return false;
        if(r.State=="loaded"?!Profile(r.Profile):r.Profile!=null)return false;
        if(r.Preparation is {} p&&(p.At==default||p.At>r.At||p.Profile is not ("balanced" or "enhanced")||p.State is not ("checking" or "ready" or "downloading" or "waiting-slot" or "cache-transfer" or "cache-failed" or "blocked" or "failed" or "cancelled")))return false;
        return (r.Last==null||ValidInference(r.Last,r.At))&&(r.Recent==null||r.Recent.Length<=16&&r.Recent.All(x=>x!=null&&ValidInference(x,r.At))&&r.Recent.Select(x=>x.At).Distinct().Count()==r.Recent.Length);
    }
    static bool ValidInference(AiInference x,DateTimeOffset at)=>x.At!=default&&x.At<=at&&Profile(x.Profile)&&x.DurationMs is >=1 and <=180000
            &&(x.PromptTokens==null||x.PromptTokens is >=0 and <=32768)
            &&(x.CompletionTokens==null||x.CompletionTokens is >=0 and <=8192);
    public static bool Fresh(AiRuntime r,DateTimeOffset now)=>r.At<=now.AddMinutes(1)&&now-r.At<=TimeSpan.FromSeconds(90)&&Valid(r,now);
    public static bool Collectible(AiInference x,DateTimeOffset now)=>x.At<=now&&now-x.At<=TimeSpan.FromHours(24);
    public static bool Comparable(AiInference x)=>x.CompletionTokens is >=32&&x.PromptTokens is >=0;
    public static double Rate(AiInference x)=>1000.0*(x.CompletionTokens??0)/x.DurationMs;
    public static AiRuntime WithoutBatch(AiRuntime r)=>r with{Recent=null};
}

public sealed record AiDownloadClaim(string Profile);
public sealed record AiDownloadGrant(string Id,DateTimeOffset Expires,bool? UseCache=null);
public sealed record AiDownloadFinish(string Id);

// Pinned upstream GGUF identity shared by server and client. Never trust a response header alone.
public sealed record ModelCachePart(string Name,string Sha256);
public static class AiModelFiles {
    public const long MaxPart=5L*1024*1024*1024;
    public const int MaxLicense=65536,LicenseIndex=2;
    public static bool LicenseValid(byte[] bytes){if(bytes.Length<=0||bytes.Length>MaxLicense)return false;var s=System.Text.Encoding.UTF8.GetString(bytes);return s.Contains("Apache License",StringComparison.Ordinal)&&s.Contains("Version 2.0, January 2004",StringComparison.Ordinal)&&s.Contains("END OF TERMS AND CONDITIONS",StringComparison.Ordinal);}
    public static bool TryOffset(string value,long length,out long offset){offset=0;return value.StartsWith("bytes=",StringComparison.Ordinal)&&value.EndsWith("-")&&long.TryParse(value.AsSpan(6,value.Length-7),System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out offset)&&offset>=0&&offset<length;}
    public const string Publisher="Qwen", Repository="Qwen2.5-7B-Instruct-GGUF";
    public static readonly ModelCachePart[] Parts=[
        new("qwen2.5-7b-instruct-q4_k_m-00001-of-00002.gguf","dfce12e3862a5283ccfb88221b48480e58745165de856439950d0f22590580db"),
        new("qwen2.5-7b-instruct-q4_k_m-00002-of-00002.gguf","539cf93f78e887edea1c04e2d7d8cdaca9d01dae9c9025bcb8accbe29df3d72a")
    ];
}

public sealed record GuestStationTariff(string Club,string? Group,string? Zone,long Revision);
public static class GuestTariffZones {
    public static bool Valid(string? z)=>z is "standard" or "premium" or "vip" or "elite";
    public static string Label(string? z)=>z switch{"standard"=>"Standard","premium"=>"Premium","vip"=>"VIP","elite"=>"Elite",_=>"Не назначен"};
    // Moscow clubs use UTC+03 year-round. Published tariff periods are Mon 09:00 to Fri 21:00.
    public static string Period(DateTimeOffset utc){var t=utc.ToOffset(TimeSpan.FromHours(3));return t.DayOfWeek switch{DayOfWeek.Saturday or DayOfWeek.Sunday=>"weekend",DayOfWeek.Monday when t.TimeOfDay<TimeSpan.FromHours(9)=>"weekend",DayOfWeek.Friday when t.TimeOfDay>=TimeSpan.FromHours(21)=>"weekend",_=>"weekday"};}
    public static decimal HourlyCost(DateTimeOffset start,int minutes,decimal weekday,decimal weekend){if(minutes is <1 or >1440||weekday<0||weekend<0)throw new ArgumentOutOfRangeException();decimal total=0;var cursor=start;var end=start.AddMinutes(minutes);while(cursor<end){var local=cursor.ToOffset(TimeSpan.FromHours(3));var nextMinute=cursor.AddTicks(TimeSpan.TicksPerMinute-local.Ticks%TimeSpan.TicksPerMinute);var next=nextMinute<end?nextMinute:end;total+=(Period(cursor)=="weekday"?weekday:weekend)*(next-cursor).Ticks/TimeSpan.TicksPerHour;cursor=next;}return decimal.Round(total,2,MidpointRounding.AwayFromZero);}
    public static void SelfTest(){var friday=new DateTimeOffset(2026,12,11,20,30,0,TimeSpan.FromHours(3));if(Period(friday)!="weekday"||Period(friday.AddMinutes(30))!="weekend"||HourlyCost(friday,60,160,200)!=180||HourlyCost(friday.AddSeconds(30),60,160,200)!=180.33m||Period(new DateTimeOffset(2026,12,14,9,0,0,TimeSpan.FromHours(3)))!="weekday")throw new InvalidOperationException("Tariff period contract failed");}
}
