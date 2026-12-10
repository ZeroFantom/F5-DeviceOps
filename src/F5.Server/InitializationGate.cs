using System.Text.RegularExpressions;

/// <summary>Шлюз первого запуска перед статикой, авторизацией, REST и SignalR.
/// До готовности разрешает только локальную страницу и её ресурсы, setup API и обезличенный health.
/// Не зависит от admin.key, F5_DATA_DIR, заголовков клиента или режима запуска.</summary>
internal sealed class InitializationGate(ServerInitialization initialization){
    int ready;
    internal bool Ready{
        get{
            if(Volatile.Read(ref ready)!=0)return true;
            if(initialization.Read()==null)return false;
            Interlocked.Exchange(ref ready,1);return true;
        }
    }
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
        bool enabled;
        try{enabled=Ready;}
        catch(Exception) {
            // Corrupt receipt is not a new install. Refuse all operations, including setup.
            ctx.Response.StatusCode=503;ctx.Response.Headers.CacheControl="no-store";
            await ctx.Response.WriteAsJsonAsync(new{error="Повреждена квитанция инициализации. Требуется локальное восстановление."});return;
        }
        if(enabled){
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
