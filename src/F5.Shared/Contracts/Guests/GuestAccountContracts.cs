namespace F5.Shared;
/// <summary>Данные для регистрации гостя или входа в профиль. Пароль не подлежит журналированию.</summary>
public sealed record GuestAccountCredentials(string Nick,string Password);
/// <summary>Токен действующего сеанса гостя для подтверждения доступа к профилю.</summary>
public sealed record GuestAccountSession(string Token);
/// <summary>Общедоступные идентификатор и ник гостя без данных для входа.</summary>
public sealed record GuestAccountView(string Id,string Nick);
/// <summary>Профиль, токен и срок действия сеанса, выданные после успешного входа.</summary>
public sealed record GuestAccountGrant(GuestAccountView Profile,string Token,DateTimeOffset Expires);
