using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;

/// <summary>Локальный REST API обязательного мастера. Не использует admin.key или обычные сессии.
/// Регистрировать в production только вместе со шлюзом и готовой локальной страницей.
/// Все запросы и выдача нового локального кода сериализованы, включая длительные проверки.</summary>
internal sealed class InitializationEndpoints(ServerInitialization initialization,InitializationSession sessions,Store store,
    InitializationOwner owner,AdminAccounts accounts,InitializationTelegram binding,TelegramClub telegram,ClubStorage storage,InitializationTls? tls){
    readonly SemaphoreSlim operation=new(1,1);
    readonly InitializationReadiness readiness=new(store,owner,binding,telegram,storage,tls);
    internal sealed record CodeRequest(string Code);
    internal sealed record ClubRequest(string Name,bool Confirm);
    internal sealed record OwnerRequest(string Login,string Password,string? Name,string? RepeatPassword,bool Existing,bool Confirm);
    internal sealed record PinRequest(string Pin,string RepeatPin,bool Confirm);
    internal sealed record ConfirmRequest(bool Confirm);
    internal sealed record BotRequest(string? Token,bool RemoveWebhook,bool Confirm,TelegramClub.ProxySettings? Proxy=null);
    internal sealed record LinkRequest(string? Target);
    internal sealed record LinkConfirm(string ChallengeId,long UserId,bool Confirm);
    internal sealed record NasRequest(string Root,string User,string Password,bool Confirm);

    static IResult Error(string message,int code=400)=>Results.Json(new{error=message},statusCode:code);
    static string? Token(HttpContext ctx){
        var h=ctx.Request.Headers.Authorization.ToString();
        return h.StartsWith("Bearer ",StringComparison.Ordinal)&&h.Length==71?h[7..]:null;
    }
    static void NoStore(HttpContext ctx){
        ctx.Response.Headers.CacheControl="no-store";
        ctx.Response.Headers["Referrer-Policy"]="no-referrer";
        ctx.Response.Headers["X-Content-Type-Options"]="nosniff";
    }
    internal bool CanCopy(string code)=>sessions.CanCopy(code);
    internal async Task<string> IssueLocalCode(CancellationToken ct){
        await operation.WaitAsync(ct);
        try{binding.Revoke();return sessions.IssueLocalCode();}
        finally{operation.Release();}
    }
    async Task<IResult> Exchange(HttpContext ctx,CodeRequest req){
        NoStore(ctx);
        if(!InitializationSession.LocalRequest(ctx,true))return Results.StatusCode(403);
        if(!await operation.WaitAsync(0,ctx.RequestAborted))return Results.StatusCode(429);
        try{
            if(initialization.Read()!=null)return Results.NotFound();
            var grant=sessions.Exchange(ctx,req.Code);
            return grant==null?Results.Unauthorized():Results.Ok(grant);
        }finally{operation.Release();}
    }
    async Task<IResult> Run(HttpContext ctx,bool write,Func<CancellationToken,Task<IResult>> action){
        NoStore(ctx);
        if(!InitializationSession.LocalRequest(ctx,write))return Results.StatusCode(403);
        if(initialization.Read()!=null)return Results.NotFound();
        if(!sessions.Authorize(ctx,Token(ctx),write))return Results.Unauthorized();
        if(!await operation.WaitAsync(0,ctx.RequestAborted))return Results.StatusCode(429);
        try{
            if(initialization.Read()!=null)return Results.NotFound();
            if(!sessions.Authorize(ctx,Token(ctx),write))return Results.Unauthorized();
            return await action(ctx.RequestAborted);
        }catch(OperationCanceledException) when(ctx.RequestAborted.IsCancellationRequested){throw;}
        catch(InvalidDataException){return Error("Проверка настройки не пройдена. Проверьте введённые данные и состояние компонента.",409);}
        catch(Exception){return Error("Не удалось выполнить этап настройки. Проверьте состояние сервера.",500);}
        finally{operation.Release();}
    }
    IResult State(){
        var club=store.ClubState();var selected=owner.Current();
        var revision=club.Name==null?null:storage.Revision(club.Name);
        var storageLocal=club.Name==null||ClubStorage.LocalRevision(revision);
        return Results.Ok(new{club,owner=selected,existingAccounts=accounts.List().Length,
            pin=club.Name==null?null:store.InitializationPinRevision(club.Name),
            https=tls==null?null:new{origin=tls.Origin,fingerprint=tls.Fingerprint},
            ssh=DeploymentTrust.Status(),telegram=telegram.List(),
            link=telegram.OwnerLinkStatus(binding),
            storageLocal,nas=storageLocal?null:revision});
    }
    internal void Map(WebApplication app){
        var setup=app.MapGroup(F5.Shared.DeviceOpsDefaults.Protocol.Setup);
        setup.MapPost("/session",(HttpContext ctx,CodeRequest req)=>Exchange(ctx,req));
        setup.MapGet("/state", Task<IResult> (HttpContext ctx)=>Run(ctx,false,_=>Task.FromResult(State())));
        setup.MapPost("/club",(HttpContext ctx,ClubRequest req)=>Run(ctx,true,_=>Task.FromResult<IResult>(
            req.Confirm?Results.Ok(store.ConfigureClub(req.Name)):Error("Подтвердите название клуба."))));
        setup.MapPost("/owner",(HttpContext ctx,OwnerRequest req)=>Run(ctx,true,_=>{
            if(!req.Confirm||string.IsNullOrEmpty(req.Password)||(!req.Existing&&req.Password!=req.RepeatPassword))
                return Task.FromResult(Error("Подтвердите выбор аккаунта и повтор пароля."));
            if(!AdminAccounts.ValidPassword(req.Password))return Task.FromResult(Error($"Пароль должен содержать {AdminAccounts.PasswordRange}."));
            if(!accounts.AllowAttempt(ctx))return Task.FromResult<IResult>(Results.StatusCode(429));
            var selected=owner.Select(new(req.Login,req.Password,req.Name),req.Existing);
            return Task.FromResult<IResult>(selected==null?Error("Аккаунт не создан или реквизиты существующего владельца не подтверждены.",409):Results.Ok(selected));
        }));
        setup.MapPost("/pin",(HttpContext ctx,PinRequest req)=>Run(ctx,true,_=>{
            if(!req.Confirm||!AdminPins.Valid(req.Pin)||req.Pin!=req.RepeatPin)
                return Task.FromResult(Error("Введите и подтвердите единый PIN из 6–10 цифр."));
            store.SetClubPin(req.Pin);return Task.FromResult<IResult>(Results.NoContent());
        }));
        setup.MapPost("/https", Task<IResult> (HttpContext ctx)=>Run(ctx,true,async ct=>{
            var fingerprint=tls==null?null:await tls.Verify(ct);
            return fingerprint==null?Error("HTTPS не подтверждён. Настройте LAN HTTPS и повторите проверку.",409):Results.Ok(new{origin=tls!.Origin,fingerprint});
        }));
        setup.MapPost("/ssh",(HttpContext ctx,ConfirmRequest req)=>Run(ctx,true,async ct=>{
            if(!req.Confirm)return Error("Подтвердите подготовку SSH.");
            var prepared=await DeploymentTrust.Prepare(true,ct);
            if(prepared is IStatusCodeHttpResult status&&status.StatusCode is not 200)return prepared;
            var fingerprint=await SshDeployment.VerifyInitializationIdentity(ct);
            return fingerprint==null?Error("SSH-пара не подтверждена. Проверьте OpenSSH Client и права.",409):Results.Ok(new{publicKey=SshDeployment.SuggestedPublicKey(),fingerprint});
        }));
        setup.MapPost("/telegram",(HttpContext ctx,BotRequest req)=>Run(ctx,true,async ct=>{
            if(!req.Confirm)return Error("Подтвердите подключение бота.");
            binding.Revoke();
            try{return Results.Ok(await telegram.Configure(new(store.RequireClub(),req.Token??"",null,[],req.RemoveWebhook,req.Proxy),ct));}
            catch(InvalidDataException e){return Error(e.Message,409);}
        }));
        setup.MapPost("/telegram/link",(HttpContext ctx,LinkRequest req)=>Run(ctx,true,async ct=>{
            var challenge=await telegram.BeginOwnerLink(binding,req.Target,ct);
            return challenge==null?Error("Сначала выберите владельца и подключите бота. Проверьте Telegram ID или @username.",409):Results.Ok(challenge);
        }));
        setup.MapGet("/telegram/link", Task<IResult> (HttpContext ctx)=>Run(ctx,false,_=>Task.FromResult<IResult>(
            telegram.OwnerLinkStatus(binding) is {} status?Results.Ok(status):Results.NoContent())));
        setup.MapPost("/telegram/confirm",(HttpContext ctx,LinkConfirm req)=>Run(ctx,true,async ct=>{
            if(!req.Confirm||!Guid.TryParseExact(req.ChallengeId,"N",out _))return Error("Подтвердите полученный Telegram ID.");
            return await telegram.ConfirmOwnerLink(binding,req.ChallengeId,req.UserId,ct)?Results.NoContent():Error("Код истёк, получатель не совпадает или доставка не подтверждена.",409);
        }));
        setup.MapPost("/nas",(HttpContext ctx,NasRequest req)=>Run(ctx,true,async ct=>{
            if(!req.Confirm)return Error("Подтвердите настройку NAS.");
            if(ClubStorage.ConfigurationError(req.Root,req.User,req.Password) is {} reason)return Error(reason);
            await storage.Save(new(store.RequireClub(),req.Root,req.User,req.Password),ct,(_,_)=>{});
            return Results.NoContent();
        }));
        setup.MapPost("/nas/local",(HttpContext ctx,ConfirmRequest req)=>Run(ctx,true,async ct=>{
            if(!req.Confirm)return Error("Подтвердите переход на диск сервера.");
            await storage.Forget(store.RequireClub(),ct);
            return Results.NoContent();
        }));
        setup.MapPost("/nas/verify", Task<IResult> (HttpContext ctx)=>Run(ctx,true,async ct=>{
            var revision=await storage.VerifyForInitialization(store.RequireClub(),ct);
            return Results.Ok(new{revision});
        }));
        setup.MapPost("/check", Task<IResult> (HttpContext ctx)=>Run(ctx,true,async ct=>{
            var result=await readiness.Collect(ct);
            return Results.Ok(new{ready=result.Evidence!=null,missing=result.Missing});
        }));
        setup.MapPost("/complete",(HttpContext ctx,ConfirmRequest req)=>Run(ctx,true,async ct=>{
            if(!req.Confirm)return Error("Подтвердите завершение мастера.");
            var result=await readiness.Collect(ct);
            if(result.Evidence==null)return Results.Conflict(new{error="Обязательные проверки не завершены.",missing=result.Missing});
            ct.ThrowIfCancellationRequested();
            // The grant may expire while the live dependency probes are running.
            if(!sessions.Authorize(ctx,Token(ctx)))return Results.Unauthorized();
            var receipt=initialization.Complete(result.Evidence);
            sessions.Revoke();binding.Revoke();
            return Results.Ok(new{ready=true,receipt.CompletedUtc});
        }));
    }

    /// <summary>Реальный изолированный HTTP-тест без сети Telegram, NAS и создания ключей SSH.
    /// Не является альтернативным режимом запуска рабочего сервера.</summary>
    internal static async Task SelfTest(){
        var root=Path.Combine(Path.GetTempPath(),"f5-setup-http-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        try{
            var init=new ServerInitialization(root);var db=new Database(root);
            var store=new Store(db);var accounts=new AdminAccounts(root);var owner=new InitializationOwner(db,accounts,init);
            var sessions=new InitializationSession(init);var binding=new InitializationTelegram(init,owner,accounts,database:db);
            var protection=new EphemeralDataProtectionProvider();var telegram=new TelegramClub(root,protection,accounts);
            var controller=new InitializationEndpoints(init,sessions,store,owner,accounts,binding,telegram,new ClubStorage(root,protection),null);
            var builder=WebApplication.CreateBuilder(new WebApplicationOptions{Args=[],ContentRootPath=root});
            builder.WebHost.UseUrls("http://127.0.0.1:0");builder.Logging.ClearProviders();
            await using var app=builder.Build();var gate=new InitializationGate(init);
            app.Use((HttpContext ctx,RequestDelegate next)=>gate.Invoke(ctx,next));
            controller.Map(app);
            app.UseRouting();app.UseEndpoints(_=>{});
            // Isolated fixture routes are terminal middleware, not production API declarations.
            app.Run(async ctx=>{
                if(ctx.Request.Path=="/api/health"){await ctx.Response.WriteAsJsonAsync(new{status="ok"});return;}
                if(ctx.Request.Path=="/api/v1/admin/agents"){await ctx.Response.WriteAsJsonAsync(new{fixture=true});return;}
                ctx.Response.StatusCode=404;
            });
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));await app.StartAsync(timeout.Token);
            try{
                var origin=app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
                using var http=new HttpClient(new HttpClientHandler{UseProxy=false,AllowAutoRedirect=false}){BaseAddress=new Uri(origin),Timeout=TimeSpan.FromSeconds(10)};
                string? token=null;
                async Task<JsonElement> Call(string path,HttpMethod method,int expected,object? body=null,string? originOverride=null,string? authOverride=null){
                    using var request=new HttpRequestMessage(method,"/api/v1/setup/"+path);
                    if(method==HttpMethod.Post)request.Headers.TryAddWithoutValidation("Origin",originOverride??origin);
                    if((authOverride??token) is {} auth)request.Headers.TryAddWithoutValidation("Authorization","Bearer "+auth);
                    if(body!=null)request.Content=JsonContent.Create(body);
                    using var response=await http.SendAsync(request,timeout.Token);
                    if((int)response.StatusCode!=expected)throw new Exception("Setup HTTP "+path+" expected "+expected+" got "+(int)response.StatusCode);
                    if(response.Headers.CacheControl?.NoStore!=true)throw new Exception("Setup response cache policy missing");
                    var raw=await response.Content.ReadAsStringAsync(timeout.Token);
                    return raw.Length==0?default:JsonSerializer.Deserialize<JsonElement>(raw);
                }
                async Task Expect(string path,HttpMethod method,int code){
                    using var request=new HttpRequestMessage(method,path);
                    request.Headers.TryAddWithoutValidation("Authorization","Bearer "+new string('A',64));
                    using var response=await http.SendAsync(request,timeout.Token);
                    if((int)response.StatusCode!=code)throw new Exception("Initialization gate "+path+" expected "+code+" got "+(int)response.StatusCode);
                }
                // The normal login, emergency key, agents, hub, static files and unknown paths are closed.
                foreach(var path in new[]{"/api/v1/admin/agents","/api/v1/agent/a/heartbeat","/api/v1/service/a/heartbeat","/api/v1/bootstrap","/hubs/f5","/react/index.html","/api/openapi.json","/unknown"})
                    await Expect(path,HttpMethod.Get,503);
                await Expect("/api/v1/auth/session",HttpMethod.Post,503);
                await Expect("/api/v1/admin/session",HttpMethod.Post,503);
                await Expect("/",HttpMethod.Get,302);
                using(var health=await http.GetAsync("/api/health",timeout.Token)){
                    var status=await health.Content.ReadFromJsonAsync<JsonElement>(cancellationToken:timeout.Token);
                    if(status.GetProperty("status").GetString()!="initialization-required")throw new Exception("Setup health state");
                }
                var workerRan=false;
                var worker=gate.AfterReady(_=>{workerRan=true;return Task.CompletedTask;},timeout.Token);
                if(workerRan||worker.IsCompleted)throw new Exception("Operational worker started before initialization");
                await Call("state",HttpMethod.Get,401);
                var code=await controller.IssueLocalCode(timeout.Token);
                await Call("session",HttpMethod.Post,403,new{code},originOverride:"http://other.example");
                token=(await Call("session",HttpMethod.Post,200,new{code})).GetProperty("token").GetString();
                await Call("session",HttpMethod.Post,401,new{code});
                await Call("state",HttpMethod.Get,401,authOverride:new string('A',64));
                await Call("complete",HttpMethod.Post,409,new{confirm=true}); // No club: no external calls.
                if(init.Read()!=null)throw new Exception("Incomplete setup published a receipt");
                await Call("club",HttpMethod.Post,200,new{name="CI",confirm=true});
                var local=await Call("state",HttpMethod.Get,200);
                if(!local.GetProperty("storageLocal").GetBoolean()||local.GetProperty("nas").ValueKind!=JsonValueKind.Null)
                    throw new Exception("Fresh installation must default to server storage");
                var verified=await Call("nas/verify",HttpMethod.Post,200);
                if(!ClubStorage.LocalRevision(verified.GetProperty("revision").GetString()))throw new Exception("Storage proof missing");
                await Call("nas/local",HttpMethod.Post,400,new{confirm=false});
                await Call("nas/local",HttpMethod.Post,204,new{confirm=true});
                await Call("owner",HttpMethod.Post,400,new{login="owner",password="Fixture-password-123",name="Owner",repeatPassword="wrong",existing=false,confirm=true});
                await Call("owner",HttpMethod.Post,400,new{login="owner",password="short",name="Owner",repeatPassword="short",existing=false,confirm=true});
                const string ownerPassword="Qa6-xy";
                var selected=await Call("owner",HttpMethod.Post,200,new{login="owner",password=ownerPassword,name="Owner",repeatPassword=ownerPassword,existing=false,confirm=true});
                await Call("pin",HttpMethod.Post,400,new{pin="123456",repeatPin="654321",confirm=true});
                await Call("pin",HttpMethod.Post,204,new{pin="123456",repeatPin="123456",confirm=true});
                var state=await Call("state",HttpMethod.Get,200);
                if(state.GetProperty("owner").GetProperty("id").GetString()!=selected.GetProperty("id").GetString()||
                   state.GetProperty("pin").ValueKind!=JsonValueKind.String||state.GetRawText().Contains(ownerPassword))
                    throw new Exception("Setup state not restored or leaked password");
                _=await controller.IssueLocalCode(timeout.Token);await Call("state",HttpMethod.Get,401);
                // Synthetic proof is used ONLY inside this isolated self-test host. No production bypass.
                var receipt=init.Complete(new ServerInitialization.Evidence("CI",selected.GetProperty("id").GetString()!,0,0,
                    new string('A',64),new string('B',64),verified.GetProperty("revision").GetString()!,true,true,true,true,false,false,true,state.GetProperty("pin").GetString(),true));
                await worker;
                if(!workerRan||receipt.Schema!=3||!ClubStorage.LocalRevision(receipt.StorageRevision))throw new Exception("Operational worker did not resume");
                await Expect("/api/v1/admin/agents",HttpMethod.Get,200);
                await Expect("/setup",HttpMethod.Get,404);
                await Expect("/api/v1/setup/state",HttpMethod.Get,404);
                await Expect("/api/v1/setup/session",HttpMethod.Post,404);
                using(var health=await http.GetAsync("/api/health",timeout.Token)){
                    var status=await health.Content.ReadFromJsonAsync<JsonElement>(cancellationToken:timeout.Token);
                    if(status.GetProperty("status").GetString()!="ok")throw new Exception("Ready health state");
                }
                Console.WriteLine("PASS: setup REST, mandatory gate, worker isolation and one-time transition");
            }finally{await app.StopAsync(CancellationToken.None);}
        }finally{Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();Directory.Delete(root,true);}
    }
}
