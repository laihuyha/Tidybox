using System.Diagnostics;

namespace Tidybox.Logging;

// One line per /api call: route template (never the query string, which can hold a search), status and duration.
// The screens poll their GETs every few seconds, so a GET that went fine is Debug; every change and every failure is Information.
public sealed class RequestLogMiddleware(RequestDelegate next, ILogger<RequestLogMiddleware> log)
{
    public async Task InvokeAsync(HttpContext context)
    {
        if (!context.Request.Path.StartsWithSegments("/api"))
        {
            await next(context);
            return;
        }

        var started = Stopwatch.GetTimestamp();
        var threw = false;
        try
        {
            await next(context);
        }
        catch
        {
            threw = true;
            throw;
        }
        finally
        {
            var route = (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? context.Request.Path.Value;
            var status = context.RequestAborted.IsCancellationRequested ? 499 : threw ? 500 : context.Response.StatusCode;
            var level = status >= 500 ? LogLevel.Warning
                : HttpMethods.IsGet(context.Request.Method) && status < 400 ? LogLevel.Debug
                : LogLevel.Information;
            log.Log(level, "API {Method} {Route} -> {Status} in {ElapsedMs} ms",
                context.Request.Method, route, status, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }
    }
}
