namespace F5.Shared;

public sealed record GuestNotice(string Id,string Kind,string Text,DateTimeOffset Expires);
public sealed record GuestState(bool Enabled,GuestNotice[] Notices,bool NetworkTools=false);
public sealed record GuestNoticeAck(string Id);
public sealed record GuestSource(string Url,string Text,DateTimeOffset Fetched);
public sealed record GuestKnowledge(GuestSource[] Sources);
public static class GuestSources {
    public const string Rules="https://f5center.com/rules";
    public const string Langame="https://wiki.langame.ru/books/langame-software/page/profil-lk-gostia";
    public static bool Known(string url)=>url is Rules or Langame;
}
