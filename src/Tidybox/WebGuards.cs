namespace Tidybox;

public static class WebGuards
{
    private const string Csp = "default-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'self'";

    public static bool IsAllowedOrigin(string method, string? origin, IReadOnlySet<string> allowedOrigins)
    {
        if (HttpMethods.IsGet(method) || HttpMethods.IsHead(method)) return true;
        return !string.IsNullOrEmpty(origin) && allowedOrigins.Contains(origin);
    }

    public static void UseWebGuards(this WebApplication app, AppUrls urls) =>
        app.Use(async (ctx, next) =>
        {
            var headers = ctx.Response.Headers;
            headers.ContentSecurityPolicy = Csp;
            headers.XFrameOptions = "DENY";
            headers.XContentTypeOptions = "nosniff";
            headers["Referrer-Policy"] = "no-referrer";
            if (ctx.Request.Path.StartsWithSegments("/api")) headers.CacheControl = "no-store";

            var origin = ctx.Request.Headers.Origin.ToString();
            if (!IsAllowedOrigin(ctx.Request.Method, origin, urls.AllowedOrigins))
            {
                ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
            await next();
        });
}
