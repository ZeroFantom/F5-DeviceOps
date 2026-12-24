namespace F5.Shared;
public sealed record FaceitStats(string Nick,int? Level,int? Elo,decimal? WinRate,DateTimeOffset Updated);
public sealed record FaceitControl(string Action,string? Confirmation=null);
public sealed record FaceitView(bool Configured,FaceitStats? Stats,bool Visible,string? Stage=null,string? Confirmation=null,string? Candidate=null,byte[]? Qr=null,string? Issue=null);
public sealed record ClubPlayer(string ProfileId,string Nick,string Station,FaceitStats? Faceit,string? Friendship);
public sealed record ClubMessage(string Id,string ProfileId,string Nick,string Text,DateTimeOffset At,string? Friendship=null);
public sealed record GuestClubView(string Club,string SelfId,ClubPlayer[] Players,ClubMessage[] Messages,FaceitView Account);
