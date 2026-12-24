namespace F5.Shared;
/// <summary>Последние доступные показатели профиля FACEIT с отметкой времени обновления.</summary>
public sealed record FaceitStats(string Nick,int? Level,int? Elo,decimal? WinRate,DateTimeOffset Updated);
/// <summary>Запрос на изменение связи с FACEIT или видимости профиля с необязательным подтверждением.</summary>
public sealed record FaceitControl(string Action,string? Confirmation=null);
/// <summary>Состояние привязки FACEIT для владельца профиля, включая этап подтверждения и диагностическое сообщение.</summary>
public sealed record FaceitView(bool Configured,FaceitStats? Stats,bool Visible,string? Stage=null,string? Confirmation=null,string? Candidate=null,byte[]? Qr=null,string? Issue=null);
/// <summary>Участник клуба с ником, станцией, отношением к текущему гостю и доступной статистикой FACEIT.</summary>
public sealed record ClubPlayer(string ProfileId,string Nick,string Station,FaceitStats? Faceit,string? Friendship);
/// <summary>Сообщение общего чата с автором и состоянием дружбы для действий из чата.</summary>
public sealed record ClubMessage(string Id,string ProfileId,string Nick,string Text,DateTimeOffset At,string? Friendship=null);
/// <summary>Снимок клуба для текущего гостя с участниками, сообщениями и личными настройками FACEIT.</summary>
public sealed record GuestClubView(string Club,string SelfId,ClubPlayer[] Players,ClubMessage[] Messages,FaceitView Account);
