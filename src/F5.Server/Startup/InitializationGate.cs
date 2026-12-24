using System.Text.RegularExpressions;

/// <summary>Шлюз первого запуска перед статикой, авторизацией, REST и SignalR.
/// До готовности разрешает только локальную страницу и её ресурсы, setup API и обезличенный health.
/// Не зависит от admin.key, F5_DATA_DIR, заголовков клиента или режима запуска.</summary>
internal sealed class InitializationGate(ServerInitialization initialization){
    enum State{Pending,Ready,Damaged}
    readonly object stateLock=new();
    State state;
    State Current(){
        lock(stateLock){
            // A damaged receipt is latched until a controlled restart after local recovery.
            if(state!=State.Pending)return state;
            try{if(initialization.Read()!=null)state=State.Ready;}
            catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or System.Security.SecurityException or InvalidDataException){state=State.Damaged;}
            return state;
        }
    }
    internal bool Ready=>Current()==State.Ready;
    internal bool Damaged=>Current()==State.Damaged;
    // Workers await the same server-side receipt, not a browser signal. Once ready,
    // a temporary dependency outage cannot reopen the first-run wizard.
    internal async Task WaitReady(CancellationToken ct){
        while(!Ready)await Task.Delay(500,ct);
        ct.ThrowIfCancellationRequested();
    }
    internal async Task AfterReady(Func<CancellationToken,Task> work,CancellationToken ct){
        await WaitReady(ct);await work(ct);
    }
    static bool IsPage(PathString path)=>path=="/"||path=="/index.html"||path=="/setup";
    static bool ReadMethod(HttpContext ctx)=>HttpMethods.IsGet(ctx.Request.Method)||HttpMethods.IsHead(ctx.Request.Method);
    // Vite emits hashed JS/CSS files only; no arbitrary wwwroot or directory traversal.
    static bool IsAsset(string path)=>path=="/favicon.ico"||Regex.IsMatch(path,@"\A/react/assets/[A-Za-z0-9_-]+\.(?:js|css)\z",RegexOptions.CultureInvariant);
    internal async Task Invoke(HttpContext ctx,RequestDelegate next){
        var path=ctx.Request.Path;
        var setupApi=path.StartsWithSegments("/api/v1/setup",StringComparison.OrdinalIgnoreCase);
        var current=Current();
        if(current==State.Damaged){
            // Corrupt receipt is not a new install. Refuse all operations, including setup.
            ctx.Response.StatusCode=503;ctx.Response.Headers.CacheControl="no-store";
            await ctx.Response.WriteAsJsonAsync(new{error="Повреждена квитанция инициализации. Требуется локальное восстановление."});return;
        }
        if(current==State.Ready){
            if(setupApi||path=="/setup"){ctx.Response.StatusCode=404;ctx.Response.Headers.CacheControl="no-store";return;}
            await next(ctx);return;
        }
        ctx.Response.Headers.CacheControl="no-store";
        if(path=="/api/health"&&ReadMethod(ctx)){
            await ctx.Response.WriteAsJsonAsync(new{status="initialization-required",version=F5.Shared.ReleaseVersion.Current});return;
        }
        if(setupApi){
            // The endpoint itself checks its session and explicit Origin on POST.
            if(!InitializationSession.LocalRequest(ctx,false)){ctx.Response.StatusCode=403;return;}
            await next(ctx);return;
        }
        if(ReadMethod(ctx)&&IsPage(path)){
            if(!InitializationSession.LocalRequest(ctx,false)){ctx.Response.StatusCode=403;await ctx.Response.WriteAsync("F5 Server: откройте мастер на локальном ПК сервера.");return;}
            if(path!="/setup"){ctx.Response.Redirect("/setup");return;}
            ctx.Request.Path="/react/index.html";await next(ctx);return;
        }
        if(ReadMethod(ctx)&&IsAsset(path.Value??"")&&InitializationSession.LocalRequest(ctx,false)){
            await next(ctx);return;
        }
        ctx.Response.StatusCode=503;
        await ctx.Response.WriteAsJsonAsync(new{error="Обязательная инициализация F5 Server не завершена.",code="initialization-required"});
    }
}
