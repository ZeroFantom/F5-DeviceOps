namespace F5.Shared;

public sealed record GuestNotice(string Id,string Kind,string Text,DateTimeOffset Expires);
public sealed record GuestState(bool Enabled,GuestNotice[] Notices,bool NetworkTools=false, AiResourceProfile? AiProfile=null,bool AiAutoDownload=false);
public sealed record GuestNoticeAck(string Id);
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
public sealed record AiTuningRequest(bool Confirm,string? Expected=null,bool? Automatic=null,bool? AutoDownload=null);

// Aggregate inference metrics only. Never include conversation, prompt, answer or local file paths.
public sealed record AiInference(DateTimeOffset At,string Profile,int? PromptTokens,int? CompletionTokens,int DurationMs);
public sealed record AiRuntime(DateTimeOffset At,string State,string? Profile=null,AiInference? Last=null,AiInference[]? Recent=null,AiPreparation? Preparation=null);
public sealed record AiPreparation(DateTimeOffset At,string Profile,string State);
public static class AiRuntimePolicy {
    public static bool Profile(string? p)=>p is "gaming" or "economy" or "standard" or "balanced" or "enhanced";
    public static bool Valid(AiRuntime? r,DateTimeOffset now){
        if(r==null)return true;
        if(r.At==default||r.At>now.AddMinutes(2)||r.State is not ("disabled" or "unloaded" or "loaded" or "busy" or "unknown"))return false;
        if(r.State=="loaded"?!Profile(r.Profile):r.Profile!=null)return false;
        if(r.Preparation is {} p&&(p.At==default||p.At>r.At||p.Profile is not ("balanced" or "enhanced")||p.State is not ("checking" or "ready" or "downloading" or "waiting-slot" or "blocked" or "failed" or "cancelled")))return false;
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
public sealed record AiDownloadGrant(string Id,DateTimeOffset Expires);
public sealed record AiDownloadFinish(string Id);
