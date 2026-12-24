using static RequestProtocol;

/// <summary>Проверяет права администратора повторно при выполнении каждой отложенной операции.</summary>
internal sealed class RequestAccess(
    AdminSessions adminSessions,
    ServerInitialization initialization) : IRequestAccess
{
    /// <inheritdoc/>
    public string? StaffActor(HttpContext ctx) => adminSessions.Find(ctx, Bearer(ctx))?.AccountId;
    /// <inheritdoc/>
    public string AuditActor(HttpContext ctx) => StaffActor(ctx) ?? "server-key";
    /// <inheritdoc/>
    public bool CanManageStaff(HttpContext ctx) => initialization.CanManageStaff(StaffActor(ctx));
    /// <inheritdoc/>
    public bool StaffOwner(HttpContext ctx) => initialization.IsOwner(StaffActor(ctx));
    /// <inheritdoc/>
    public string? GameOwnerClub(HttpContext ctx) => StaffOwner(ctx) ? initialization.Read()?.Club : null;
}
