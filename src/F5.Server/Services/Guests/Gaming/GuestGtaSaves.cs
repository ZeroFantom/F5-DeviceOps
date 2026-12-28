using F5.Shared;
using Microsoft.AspNetCore.Http.Features;
using System.Security.Cryptography;

internal sealed class GuestGtaSaves(ClubStorage storage,GuestLanRooms rooms){
    // Include slow request bodies and response writes in the memory bound.
    readonly SemaphoreSlim transfers=new(3,3);
    const string Zip="application/zip";
    sealed record LanChange(bool? Enabled,bool Confirmed,string? Language=null,string? ExpectedLanguage=null);
    static string Hash(byte[] bytes)=>Convert.ToHexString(SHA256.HashData(bytes));
    static string Tag(byte[] bytes)=>"\""+Hash(bytes)+"\"";

    async Task<IResult> Transfer(HttpContext ctx,Func<Task<IResult>> action){
        if(!await transfers.WaitAsync(0,ctx.RequestAborted))return Results.StatusCode(429);
        try{return await action();}
        catch(BadHttpRequestException e){return Results.StatusCode(e.StatusCode);}
        catch(Exception e) when(!ctx.Response.HasStarted&&e is IOException or InvalidDataException or UnauthorizedAccessException
            or CryptographicException or System.ComponentModel.Win32Exception or System.Text.Json.JsonException){
            // A missing file is distinct from an invalid archive or inaccessible NAS.
            return Results.StatusCode(503);
        }finally{transfers.Release();}
    }

    async Task<IResult> Settings(HttpContext ctx){
        var bytes=await storage.GtaBase(ctx.RequestAborted);
        return Results.Ok(new{baseSha256=bytes==null?null:Hash(bytes),viceLink=rooms.ViceLink,
            viceLinkLanguage=storage.ReadViceLinkLanguage(),viceLinkRussian=ViceLinkEdition.Russian});
    }

    static async Task<IResult> Download(HttpContext ctx,byte[]? bytes,Func<bool> authorized){
        if(!authorized())return Results.StatusCode(403);
        if(bytes==null)return Results.NotFound();
        ctx.Response.Headers.ETag=Tag(bytes);
        ctx.Response.ContentType=Zip;
        ctx.Response.ContentLength=bytes.Length;
        await ctx.Response.Body.WriteAsync(bytes,ctx.RequestAborted);
        return Results.Empty;
    }

    static async Task<IResult> Receive(HttpContext ctx,bool starter,Func<byte[],Task<ClubStorage.SaveOutcome>> publish){
        var req=ctx.Request;
        if(!string.Equals(req.ContentType,Zip,StringComparison.OrdinalIgnoreCase))return Results.StatusCode(415);
        if(req.ContentLength is not long length)return Results.StatusCode(411);
        if(length<=0)return Results.BadRequest();
        var max=starter?ClubStorage.MaxGtaBaseBytes:GtaSaveArchive.MaxArchiveBytes;
        if(length>max)return Results.StatusCode(413);
        if(ctx.Features.Get<IHttpMaxRequestBodySizeFeature>() is {IsReadOnly:false} limit)limit.MaxRequestBodySize=max;
        var bytes=new byte[length];
        try{
            await req.Body.ReadExactlyAsync(bytes,ctx.RequestAborted);
            if(starter)GtaSaveArchive.ValidateBase(bytes);
            else GtaSaveArchive.Validate(bytes);
        }catch(Exception e) when(e is EndOfStreamException or InvalidDataException){return Results.BadRequest();}
        var result=await publish(bytes);
        if(result==ClubStorage.SaveOutcome.Revoked)return Results.StatusCode(403);
        if(result==ClubStorage.SaveOutcome.Stale)return Results.StatusCode(412);
        ctx.Response.Headers.ETag=Tag(bytes);
        return Results.NoContent();
    }

    async Task<IResult> UploadProgress(HttpContext ctx,string club,Guid profile,Func<bool> authorized){
        var headers=ctx.Request.Headers;
        if(headers["X-F5-Confirmed"].ToString()!="true")return Results.BadRequest();
        var match=headers.IfMatch.ToString();
        string? expected;
        if(!headers.ContainsKey("If-Match")&&headers.IfNoneMatch.ToString()=="*")expected=null;
        else if(!headers.ContainsKey("If-None-Match")&&match.Length==66&&match[0]=='"'&&match[^1]=='"'&&match[1..^1].All(Uri.IsHexDigit))
            expected=match[1..^1];
        else return Results.StatusCode(428);
        return await Receive(ctx,false,bytes=>storage.StoreGtaProgress(club,profile,bytes,expected,authorized,ctx.RequestAborted));
    }

    internal void Map(RouteGroupBuilder admin,RouteGroupBuilder agent,Store store,GuestSupport support,GuestAccounts accounts,
        Func<HttpContext,string> bearer,Func<HttpContext,bool> staffOwner){
        bool Owner(HttpContext ctx)=>AdminSessions.SameOrigin(ctx)&&staffOwner(ctx);
        admin.MapGet("/gta6",(Func<HttpContext,Task<IResult>>)(ctx=>
            Owner(ctx)?Transfer(ctx,()=>Settings(ctx)):Task.FromResult(Results.StatusCode(403))));
        admin.MapPost("/gta6",(Func<HttpContext,Task<IResult>>)(ctx=>
            Owner(ctx)?Transfer(ctx,()=>Receive(ctx,true,bytes=>storage.StoreGtaBase(bytes,()=>Owner(ctx),ctx.RequestAborted)))
                :Task.FromResult(Results.StatusCode(403))));
        admin.MapPost("/gta6/lan",async Task<IResult>(HttpContext ctx,LanChange req)=>{
            if(!Owner(ctx))return Results.StatusCode(403);
            if(!req.Confirmed)return Results.BadRequest();
            if(req.Language!=null||req.ExpectedLanguage!=null){
                if(req.Enabled!=null||req.Language is not {} language||req.ExpectedLanguage is not {} expected||
                   !ClubStorage.SupportsViceLinkLanguage(language)||!ClubStorage.SupportsViceLinkLanguage(expected))return Results.BadRequest();
                return await Transfer(ctx,async ()=>{
                    var result=await storage.StoreViceLinkLanguage(language,expected,()=>Owner(ctx),ctx.RequestAborted);
                    if(result==ClubStorage.SaveOutcome.Stale)return Results.Conflict();
                    return result==ClubStorage.SaveOutcome.Stored?Results.NoContent():Results.StatusCode(403);
                });
            }
            if(req.Enabled is not bool enabled)return Results.BadRequest();
            return await Transfer(ctx,async ()=>await storage.StoreGtaLan(enabled,()=>Owner(ctx),rooms.SetViceLink,ctx.RequestAborted)
                ==ClubStorage.SaveOutcome.Stored?Results.NoContent():Results.StatusCode(403));
        });
        agent.MapGet("/gta6-settings",(HttpContext ctx,string id)=>
            store.Auth(id,bearer(ctx))?Transfer(ctx,()=>Settings(ctx)):Task.FromResult(Results.Unauthorized()));
        agent.MapGet("/gta6-base",(HttpContext ctx,string id)=>{
            bool Auth()=>store.Auth(id,bearer(ctx));
            if(!Auth())return Task.FromResult(Results.Unauthorized());
            return Transfer(ctx,async ()=>await Download(ctx,await storage.GtaBase(ctx.RequestAborted),Auth));
        });
        Task<IResult> Progress(HttpContext ctx,string id,bool status){
            bool Station()=>store.Auth(id,bearer(ctx));
            if(!Station())return Task.FromResult(Results.Unauthorized());
            // The gaming-profile group uses WithGuestSession, including after a logout or move.
            if(store.ClubOf(id) is not {} club||accounts.RequestProfile(id) is not {} owner||
               !Guid.TryParseExact(owner.Id,"N",out var profile))return Task.FromResult(Results.StatusCode(403));
            bool Authorized()=>Station()&&support.AccountsEnabled(id)&&store.ClubOf(id)==club&&accounts.RequestProfile(id)==owner;
            return Transfer(ctx,async ()=>{
                if(HttpMethods.IsPut(ctx.Request.Method))return await UploadProgress(ctx,club,profile,Authorized);
                var save=await storage.GtaProgress(club,profile,ctx.RequestAborted);
                if(!status)return await Download(ctx,save?.Bytes,Authorized);
                if(!Authorized())return Results.StatusCode(403);
                return Results.Ok(new{saved=save!=null,updatedAt=save?.UpdatedAt,bytes=save?.Bytes.LongLength??0,slots=save?.Slots??0,viceLink=rooms.ViceLink});
            });
        }
        agent.MapGet("/gaming-profile/gta6",(HttpContext ctx,string id)=>Progress(ctx,id,false));
        agent.MapPut("/gaming-profile/gta6",(HttpContext ctx,string id)=>Progress(ctx,id,false));
        agent.MapGet("/gaming-profile/gta6/status",(HttpContext ctx,string id)=>Progress(ctx,id,true));
    }
}
