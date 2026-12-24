using F5.Shared;

/// <summary>Один временный запрос навигации на гостевой сеанс. Не удалённый WebDriver.</summary>
sealed class GuestBrowserRequests {
    sealed record Entry(string Session,GuestBrowserRequest Request);
    readonly object gate=new();
    readonly Dictionary<string,Entry> rows=new(StringComparer.Ordinal);
    Entry? Current(string id,string? session){
        if(!rows.TryGetValue(id,out var e))return null;
        if(session==null||e.Session!=session){rows.Remove(id);return null;}
        if(e.Request.Expires<=DateTimeOffset.UtcNow&&e.Request.State is ("queued" or "offered" or "approved")){
            e=e with{Request=e.Request with{State="expired"}};rows[id]=e;
        }
        return e;
    }
    public void Map(RouteGroupBuilder admin,RouteGroupBuilder agent,Store store,GuestAccounts accounts,Func<string,bool> enabled,Func<HttpContext,string> bearer){
        admin.MapGet("/guest-support/{id}/browser-request",(string id)=>{
            if(!store.Exists(id))return Results.NotFound();
            var session=accounts.BrowserRequestSession(id);lock(gate)return Results.Ok(new{sessionId=session,request=Current(id,session)?.Request});
        });
        admin.MapPost("/guest-support/{id}/browser-request",(HttpContext ctx,string id,GuestBrowserSubmit req)=>{
            if(!AdminSessions.SameOrigin(ctx))return Results.Unauthorized();
            if(!req.Confirm||!GuestBrowserCommands.Valid(req.Kind,req.Value))return Results.BadRequest();
            if(!store.Exists(id))return Results.NotFound();
            var session=accounts.BrowserRequestSession(id);
            if(session==null||session!=req.SessionId||!enabled(id)||!store.Views().Any(x=>x.Id==id&&x.Online))return Results.Conflict(new{error="Нет актуального гостевого сеанса или Agent недоступен."});
            lock(gate){
                if(Current(id,session)?.Request.State is ("queued" or "offered" or "approved"))return Results.Conflict(new{error="Есть активный запрос."});
                foreach(var old in rows.Where(x=>x.Value.Request.Expires<DateTimeOffset.UtcNow.AddHours(-1)).Select(x=>x.Key).ToArray())rows.Remove(old);
                var request=new GuestBrowserRequest(Guid.NewGuid().ToString("N"),req.Kind,req.Value,DateTimeOffset.UtcNow.AddMinutes(2),"queued");rows[id]=new(session,request);return Results.Ok(request);
            }
        });
        agent.MapPost("/guest-browser-request/claim",(HttpContext ctx,string id)=>{
            if(!store.Auth(id,bearer(ctx)))return Results.Unauthorized();
            var session=accounts.BrowserRequestSession(id);if(session==null||!enabled(id))return Results.StatusCode(403);
            lock(gate){var e=Current(id,session);if(e==null||e.Request.State!="queued")return Results.NoContent();
                var request=e.Request with{State="offered"};rows[id]=e with{Request=request};return Results.Ok(request);}
        });
        agent.MapPost("/guest-browser-request/decision",(HttpContext ctx,string id,GuestBrowserDecision req)=>{
            if(!store.Auth(id,bearer(ctx)))return Results.Unauthorized();
            var session=accounts.BrowserRequestSession(id);if(session==null||!enabled(id))return Results.StatusCode(403);
            if(!Guid.TryParseExact(req.Id,"N",out _))return Results.BadRequest();
            lock(gate){var e=Current(id,session);if(e==null||e.Request.Id!=req.Id)return Results.NotFound();
                var state=e.Request.State;
                if(state==req.State&&state is ("declined" or "requested" or "completed" or "failed"))return Results.NoContent();
                if(!(state=="offered"&&req.State is ("approved" or "declined")||state=="approved"&&(req.State=="failed"||(e.Request.Kind=="browser_wiki_sections"?req.State=="completed":req.State=="requested"))))return Results.Conflict();
                rows[id]=e with{Request=e.Request with{State=req.State}};return Results.NoContent();}
        });
    }
}
