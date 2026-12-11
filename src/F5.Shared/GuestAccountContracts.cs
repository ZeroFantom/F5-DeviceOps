namespace F5.Shared;
public sealed record GuestAccountCredentials(string Nick,string Password);
public sealed record GuestAccountSession(string Token);
public sealed record GuestAccountView(string Id,string Nick);
public sealed record GuestAccountGrant(GuestAccountView Profile,string Token,DateTimeOffset Expires);
