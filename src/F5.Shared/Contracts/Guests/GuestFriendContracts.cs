using System.Text.Json.Serialization;
namespace F5.Shared;
public sealed record GuestFriendRequest(string Nick);
public sealed record GuestFriendDecision(string ProfileId,string Action);
public sealed record GuestFriendView(string ProfileId,string Nick,string State,bool Online,string? Station=null);
public sealed record GuestFriendInvite(string ProfileId,bool Confirmed,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? ViceLinkPassword=null);
