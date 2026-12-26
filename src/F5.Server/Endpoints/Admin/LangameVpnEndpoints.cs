/// <summary>Управление только фиксированным переключателем VPN, выполняемым через серверный канал LANChat.</summary>
internal sealed class LangameVpnEndpoints(LangameVpnSwitch vpn,Store store,OperationTracker operations,EventStore events,IRequestAccess access) {
    /// <summary>Статус локальной настройки и однократное подтверждённое переключение. Секрет не возвращается.</summary>
    internal void Map(RouteGroupBuilder admin){
        admin.MapGet("/langame-vpn",(HttpContext ctx)=>{ctx.Response.Headers.CacheControl="no-store";return Results.Ok(vpn.Status(access.StaffOwner(ctx)));});
        admin.MapPost("/langame-vpn/config",Configure);
        admin.MapPost("/langame-vpn/import",Import);
        admin.MapPost("/langame-vpn/toggle",Toggle);
    }
    async Task<IResult> Configure(LangameVpnSwitch.Configuration req,HttpContext ctx){
        ctx.Response.Headers.CacheControl="no-store";
        if(!AdminSessions.SameOrigin(ctx)||!access.StaffOwner(ctx))return Results.StatusCode(403);
        var result=await vpn.Configure(req,ctx.RequestAborted);
        if(result is IStatusCodeHttpResult {StatusCode:200})try{events.Audit("langame-vpn-config actor="+access.AuditActor(ctx));}catch{}
        return result;
    }
    async Task<IResult> Import(HttpContext ctx,bool confirm,string? sha256){
        ctx.Response.Headers.CacheControl="no-store";
        if(!AdminSessions.SameOrigin(ctx)||!access.StaffOwner(ctx))return Results.StatusCode(403);
        if(ctx.Request.ContentType!="application/octet-stream")return Results.StatusCode(415);
        if(ctx.Request.ContentLength>LangameVpnSwitch.MaxImportBytes)return Results.StatusCode(413);
        // Browser file selection only: no server-side path, process launch, or saved executable.
        using var buffer=new MemoryStream();
        var chunk=new byte[8192];
        try{
            while(true){
                var read=await ctx.Request.Body.ReadAsync(chunk.AsMemory(),ctx.RequestAborted);
                if(read==0)break;
                if(buffer.Length+read>LangameVpnSwitch.MaxImportBytes)return Results.StatusCode(413);
                buffer.Write(chunk,0,read);
            }
            var bytes=buffer.ToArray();
            try{
                var result=await vpn.Import(bytes,confirm,sha256,store,ctx.RequestAborted);
                if(confirm&&result is IStatusCodeHttpResult {StatusCode:200})
                    try{events.Audit("langame-vpn-import actor="+access.AuditActor(ctx));}catch{}
                return result;
            }finally{System.Security.Cryptography.CryptographicOperations.ZeroMemory(bytes);}
        }catch(IOException){return Results.BadRequest(new{error="Файл не получен полностью. Выберите его заново."});}
        finally{System.Security.Cryptography.CryptographicOperations.ZeroMemory(chunk);
            if(buffer.TryGetBuffer(out var content))System.Security.Cryptography.CryptographicOperations.ZeroMemory(content.AsSpan());}
    }
    async Task<IResult> Toggle(LangameVpnSwitch.Request req,HttpContext ctx){
        if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
        return await vpn.Toggle(req,store,operations,events,access.AuditActor(ctx),ctx.RequestAborted);
    }
}
