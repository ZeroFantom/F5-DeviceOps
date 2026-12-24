using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging.Abstractions;

internal static class ApiDiagnostics
{
    /// <summary>
    /// Защищает границу HTTP API: непредвиденные исключения превращаются
    /// в безопасный ответ, а серверные отказы регистрируются без содержимого запроса.
    /// </summary>
    /// <remarks>
    /// Не меняет штатные ответы маршрутов и не повторяет операции после ошибки.
    /// Не перехватывает ошибку протокола или отмену со стороны клиента.
    /// </remarks>
    internal static async Task InvokeAsync(HttpContext context, RequestDelegate next, ILogger logger, DiagnosticStore? diagnostics = null)
    {
        if (!context.Request.Path.StartsWithSegments("/api"))
        {
            await next(context);
            return;
        }

        try
        {
            await next(context);
            if (context.Response.StatusCode >= 500)
            {
                logger.LogWarning("API response failure: {Method} {Route} {StatusCode}",
                    Method(context), Route(context), context.Response.StatusCode);
                diagnostics?.Record("API_RESPONSE_FAILURE", "server", Method(context) + " " + Route(context), status: context.Response.StatusCode);
            }
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            throw;
        }
        catch (BadHttpRequestException)
        {
            // Kestrel retains its own HTTP protocol error handling (e.g. 413).
            throw;
        }
        catch (Exception exception)
        {
            var errorId = Guid.NewGuid().ToString("N");
            // Do not pass the exception object: messages and stack traces can contain secrets.
            logger.LogError("Unhandled API failure: {ErrorId} {Method} {Route} {ExceptionType} {ResponseStarted}",
                errorId, Method(context), Route(context), exception.GetType().Name, context.Response.HasStarted);

            diagnostics?.Record("API_UNHANDLED", "server", Method(context) + " " + Route(context), errorId, 500);

            if (context.Response.HasStarted)
            {
                context.Abort();
                return;
            }

            context.Response.Clear();
            context.Response.StatusCode = StatusCodes.Status500InternalServerError;
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers["X-Content-Type-Options"] = "nosniff";
            context.Response.Headers["X-F5-Error-Id"] = errorId;
            await context.Response.WriteAsJsonAsync(
                new { error = "Внутренняя ошибка сервера.", errorId },
                cancellationToken: context.RequestAborted);
        }
    }

    /// <summary>
    /// Регистрирует недоступность журнала аудита отдельно от результата уже выполненной операции.
    /// </summary>
    internal static void AuditFailure(HttpContext context, ILogger logger, Exception exception, DiagnosticStore? diagnostics = null)
    {
        logger.LogError("Audit persistence failure: {Method} {Route} {StatusCode} {ExceptionType}",
            Method(context), Route(context), context.Response.StatusCode, exception.GetType().Name);
        diagnostics?.Record("AUDIT_WRITE_FAILED", "server", Method(context) + " " + Route(context), status: context.Response.StatusCode);
    }

    // Only the registered route template, never a concrete path or query string.
    private static string Route(HttpContext context) =>
        (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? "(unmatched)";

    private static string Method(HttpContext context) => context.Request.Method switch
    {
        "GET" => "GET", "POST" => "POST", "PUT" => "PUT", "DELETE" => "DELETE",
        "PATCH" => "PATCH", "HEAD" => "HEAD", "OPTIONS" => "OPTIONS", _ => "OTHER"
    };

    /// <summary>Проверяет безопасный HTTP-ответ, неизменность штатных ошибок и отмену запроса.</summary>
    internal static async Task SelfTestAsync()
    {
        using var services = new ServiceCollection().AddOptions().BuildServiceProvider();
        using var stream = new MemoryStream();
        var context = new DefaultHttpContext { RequestServices = services };
        context.Request.Path = "/api/test";
        context.Request.Method = "GET";
        context.Response.Body = stream;
        var logger = new RecordingLogger();
        const string sentinel = "synthetic-secret-must-not-leak";
        await InvokeAsync(context, _ => throw new InvalidOperationException(sentinel), logger);
        using var json = System.Text.Json.JsonDocument.Parse(stream.ToArray());
        var id = json.RootElement.GetProperty("errorId").GetString();
        if (context.Response.StatusCode != 500 || !Guid.TryParseExact(id, "N", out _) ||
            context.Response.Headers["X-F5-Error-Id"].ToString() != id ||
            context.Response.Headers.CacheControl.ToString() != "no-store" ||
            System.Text.Encoding.UTF8.GetString(stream.ToArray()).Contains(sentinel, StringComparison.Ordinal) ||
            logger.Messages.Count != 1 || !logger.Messages[0].Contains(id!, StringComparison.Ordinal) ||
            logger.Messages[0].Contains(sentinel, StringComparison.Ordinal))
            throw new InvalidOperationException("API diagnostic error contract failed.");

        var expected = new DefaultHttpContext();
        expected.Request.Path = "/api/test";
        await InvokeAsync(expected, ctx => { ctx.Response.StatusCode = 409; return Task.CompletedTask; }, logger);
        if (expected.Response.StatusCode != 409 || logger.Messages.Count != 1)
            throw new InvalidOperationException("Expected rejection was modified.");
        expected = new DefaultHttpContext();
        expected.Request.Path = "/api/test";
        await InvokeAsync(expected, ctx => { ctx.Response.StatusCode = 502; return Task.CompletedTask; }, logger);
        if (expected.Response.StatusCode != 502 || logger.Messages.Count != 2)
            throw new InvalidOperationException("Upstream failure diagnostic missing.");

        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var cancelled = new DefaultHttpContext { RequestAborted = cancellation.Token };
        cancelled.Request.Path = "/api/test";
        try
        {
            await InvokeAsync(cancelled, _ => throw new OperationCanceledException(cancellation.Token), NullLogger.Instance);
            throw new InvalidOperationException("Cancellation was swallowed.");
        }
        catch (OperationCanceledException) { }
    }

    private sealed class RecordingLogger : ILogger
    {
        internal List<string> Messages { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state,
            Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (exception is not null) throw new InvalidOperationException("Raw exception was logged.");
            Messages.Add(formatter(state, exception));
        }
    }
}
