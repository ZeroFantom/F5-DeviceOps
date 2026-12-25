/// <summary>Управление только фиксированным переключателем VPN, выполняемым через серверный канал LANChat.</summary>
internal sealed class LangameVpnEndpoints(LangameVpnSwitch vpn,Store store,OperationTracker operations,EventStore events,IRequestAccess access) {
    /// <summary>Статус локальной настройки и однократное подтверждённое переключение. Секрет не возвращается.</summary>
    internal void Map(RouteGroupBuilder admin){
        admin.MapGet("/langame-vpn",(HttpContext ctx)=>{ctx.Response.Headers.CacheControl="no-store";return Results.Ok(new{configured=vpn.Configured(),canChange=access.StaffOwner(ctx)});});
        admin.MapPost("/langame-vpn/config",Configure);
        admin.MapPost("/langame-vpn/toggle",Toggle);
    }
    async Task<IResult> Configure(LangameVpnSwitch.Configuration req,HttpContext ctx){
        ctx.Response.Headers.CacheControl="no-store";
        if(!AdminSessions.SameOrigin(ctx)||!access.StaffOwner(ctx))return Results.StatusCode(403);
        var result=await vpn.Configure(req,ctx.RequestAborted);
        if(result is IStatusCodeHttpResult {StatusCode:200})try{events.Audit("langame-vpn-config actor="+access.AuditActor(ctx));}catch{}
        return result;
    }
    async Task<IResult> Toggle(LangameVpnSwitch.Request req,HttpContext ctx){
        if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
        return await vpn.Toggle(req,store,operations,events,access.AuditActor(ctx),ctx.RequestAborted);
    }
}
