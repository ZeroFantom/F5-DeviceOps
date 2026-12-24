using System.Text.Json.Serialization;
namespace F5.Shared;
/// <summary>Запрос на добавление гостя в друзья по нику.</summary>
public sealed record GuestFriendRequest(string Nick);
/// <summary>Решение по заявке или действию с другом по идентификатору его профиля.</summary>
public sealed record GuestFriendDecision(string ProfileId,string Action);
/// <summary>Строка списка друзей с состоянием заявки и доступными сведениями о присутствии.</summary>
public sealed record GuestFriendView(string ProfileId,string Nick,string State,bool Online,string? Station=null);
/// <summary>Приглашение друга в игру с отдельным подтверждением отправителя и необязательным паролем Vice Link.</summary>
public sealed record GuestFriendInvite(string ProfileId,bool Confirmed,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? ViceLinkPassword=null);
