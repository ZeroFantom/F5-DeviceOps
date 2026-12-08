namespace F5.Shared;

public sealed record GuestNotice(string Id,string Kind,string Text,DateTimeOffset Expires);
public sealed record GuestState(bool Enabled,GuestNotice[] Notices,bool NetworkTools=false, AiResourceProfile? AiProfile=null);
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
    public static readonly AiResourceProfile Enhanced=new("enhanced","qwen2.5-7b-instruct",8192,7296,768);
    public static AiResourceProfile? Find(string? key)=>key switch{"economy"=>Economy,"standard"=>Standard,"enhanced"=>Enhanced,_=>null};
    public static bool Valid(AiResourceProfile? profile)=>profile!=null&&Find(profile.Key)==profile;
}
public sealed record AiTuningRequest(bool Confirm,string? Expected=null,bool? Automatic=null);
