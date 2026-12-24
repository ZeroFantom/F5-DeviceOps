using System.Collections.Frozen;
using System.Net;
using Microsoft.AspNetCore.StaticFiles;
using static F5.Shared.DeviceOpsDefaults;
using static RequestProtocol;

/// <summary>Применяет защиту транспорта, допуск установки, проверку сессии и аудит до раздачи файлов.</summary>
internal static class HttpPipeline
{
    private const string AdminPrefix = Protocol.Admin + "/";
    private const string SessionPath = AdminPrefix + "session";
    private const string BootstrapPath = "/api/bootstrap";
    private const string ReactEntry = "/react/index.html";
    private const string NoStore = "no-store";
    private const string AccountItem = "f5-admin-account";
    private const string RecordingPollItem = "recording-poll";
    private const string ContentPolicy =
        "default-src 'self'; style-src 'self'; script-src 'self'; connect-src 'self' ws: wss:; " +
        "frame-ancestors 'none'; base-uri 'none'; form-action 'none'";

    private static readonly string ServicePrefix = StationPrefix(Protocol.Service);
    private static readonly string AgentPrefix = StationPrefix(Protocol.Agent);

    private static readonly FrozenSet<string> RetiredAssets = new[]
    {
        "/app.js", "/telegram-admin.js", "/guest-support.js", "/guest-scenarios.js",
        "/scenario-studio.js", "/scenario-graph.js", "/scenario-studio.css", "/visuals.js", "/realtime.js"
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Подключает middleware в порядке, обязательном для защиты API и панели.</summary>
    internal static void UseDeviceOps(
        this WebApplication app,
        AutomaticLocalHttps? automaticHttps,
        DiagnosticStore diagnosticStore,
        InitializationGate initializationGate,
        AdminSessions adminSessions,
        AdminAccounts accounts,
        IRequestAccess access,
        RealtimeSignals signals,
        EventStore events)
    {
        var requests = new AdminRequests(adminSessions, accounts, access, signals, events, app.Logger, diagnosticStore);
        app.Use((HttpContext context, RequestDelegate next) =>
            ApiDiagnostics.InvokeAsync(context, next, app.Logger, diagnosticStore));
        app.Use((HttpContext context, RequestDelegate next) =>
            ProtectTransportAsync(context, next, automaticHttps));
        app.Use(initializationGate.Invoke);
        app.Use(requests.InvokeAsync);
        app.Use(UseReactEntryAsync);
        app.UseDefaultFiles();
        app.UseStaticFiles(new StaticFileOptions { OnPrepareResponse = SetAssetCachePolicy });
    }

    /// <summary>Отделяет префикс маршрута станции от последнего сегмента с идентификатором, сохраняя слеш.</summary>
    private static string StationPrefix(string route) => route[..(route.LastIndexOf('/') + 1)];

    /// <summary>Разрешает HTTP только на loopback и проверяет область доступа к автоматически настроенному HTTPS.</summary>
    private static async Task ProtectTransportAsync(
        HttpContext context,
        RequestDelegate next,
        AutomaticLocalHttps? automaticHttps)
    {
        var request = context.Request;
        var response = context.Response;
        if (!request.IsHttps && (context.Connection.RemoteIpAddress is not { } ip || !IPAddress.IsLoopback(ip)))
        {
            response.StatusCode = StatusCodes.Status403Forbidden;
            await response.WriteAsync("HTTPS required");
            return;
        }

        if (automaticHttps != null && request.IsHttps && context.Connection.RemoteIpAddress is { } source &&
            !IPAddress.IsLoopback(source) && !BootstrapBundles.AllowLanHttps(context))
        {
            if (request.Path.StartsWithSegments(BootstrapPath))
                response.Headers["X-F5-Bootstrap-Reason"] = "network";
            response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        response.Headers["X-Content-Type-Options"] = "nosniff";
        response.Headers["Referrer-Policy"] = "no-referrer";
        response.Headers["X-Frame-Options"] = "DENY";

        // Telegram использует виджеты Bot API. Старые маршруты Mini App закрыты даже до первого запуска.
        if (request.Path.StartsWithSegments("/telegram", StringComparison.OrdinalIgnoreCase) ||
            request.Path.StartsWithSegments("/api/v1/telegram", StringComparison.OrdinalIgnoreCase))
        {
            response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        response.Headers["Content-Security-Policy"] = ContentPolicy;
        if (request.Path.StartsWithSegments("/api"))
            response.Headers.CacheControl = NoStore;
        await next(context);
    }

    /// <summary>Выбирает уведомления панели после успешного изменения данных администратором или станцией.</summary>
    private static void NotifyChanges(HttpContext context, RealtimeSignals signals)
    {
        if (context.Response.StatusCode is < 200 or >= 300 || context.Request.Method == HttpMethods.Get)
            return;

        var path = context.Request.Path.Value ?? "";
        if (path.StartsWith(AdminPrefix, StringComparison.Ordinal) &&
            !path.Contains("/process-view", StringComparison.Ordinal) &&
            !path.EndsWith("/recording", StringComparison.Ordinal))
        {
            signals.Fleet();
            signals.Events();
        }
        else if ((path.StartsWith(ServicePrefix, StringComparison.Ordinal) ||
                  path.StartsWith(AgentPrefix, StringComparison.Ordinal)) &&
                 (path.EndsWith("/events", StringComparison.Ordinal) ||
                  path.Contains("/component-events/", StringComparison.Ordinal)))
        {
            signals.Events();
        }
    }

    /// <summary>Связывает запрос с сотрудником до выполнения операции и записывает её итог после ответа.</summary>
    private sealed class AdminRequests(
        AdminSessions sessions,
        AdminAccounts accounts,
        IRequestAccess access,
        RealtimeSignals signals,
        EventStore events,
        ILogger logger,
        DiagnosticStore diagnostics)
    {
        /// <summary>Проверяет доступ к административным маршрутам. Восстановление сессии проверяет сам обработчик.</summary>
        internal async Task InvokeAsync(HttpContext context, RequestDelegate next)
        {
            var request = context.Request;
            var admin = request.Path.StartsWithSegments(Protocol.Admin);
            var restore = request.Path == SessionPath && HttpMethods.IsGet(request.Method);
            if (admin && !restore && !sessions.Authorize(context, Bearer(context)))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return;
            }

            // Выход из сессии и смена пароля могут отозвать доступ в ходе обработки запроса.
            var actor = admin ? access.StaffActor(context) : null;
            if (actor != null && accounts.FindActive(actor) is { } member)
                context.Items[AccountItem] = member;

            await next(context);
            NotifyChanges(context, signals);
            AuditOperation(context, actor);
        }

        /// <summary>Пишет шаблон маршрута без параметров запроса. Сбой аудита учитывает отдельно от результата операции.</summary>
        private void AuditOperation(HttpContext context, string? actor)
        {
            if (!context.Request.Path.StartsWithSegments(Protocol.Admin) ||
                context.Request.Method == HttpMethods.Get ||
                context.Response.StatusCode == StatusCodes.Status401Unauthorized ||
                context.Items.ContainsKey(RecordingPollItem))
                return;

            try
            {
                var route = (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? "admin";
                events.Audit($"{context.Request.Method} {route} : {context.Response.StatusCode} actor={actor ?? "server-key"}");
            }
            catch (Exception error)
            {
                ApiDiagnostics.AuditFailure(context, logger, error, diagnostics);
            }
        }
    }

    /// <summary>Открывает React по обоим адресам входа и блокирует ресурсы прежней панели до раздачи файлов.</summary>
    private static Task UseReactEntryAsync(HttpContext context, RequestDelegate next)
    {
        var path = context.Request.Path.Value ?? "";
        if (path == "/" || path.Equals("/index.html", StringComparison.OrdinalIgnoreCase))
        {
            context.Request.Path = ReactEntry;
        }
        else if (RetiredAssets.Contains(path))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return Task.CompletedTask;
        }

        return next(context);
    }

    /// <summary>Отключает хранение страниц и кода панели в кеше браузера при смене выпуска.</summary>
    private static void SetAssetCachePolicy(StaticFileResponseContext file)
    {
        var extension = Path.GetExtension(file.File.Name);
        if (extension.Equals(".html", StringComparison.OrdinalIgnoreCase) ||
            extension.Equals(".css", StringComparison.OrdinalIgnoreCase) ||
            extension.Equals(".js", StringComparison.OrdinalIgnoreCase))
            file.Context.Response.Headers.CacheControl = NoStore;
    }
}
