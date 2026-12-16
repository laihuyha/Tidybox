namespace Tidybox.Logging;

// One line per write the user makes. Strings never go in: a route may carry a sender domain, a result names labels or senders.
public sealed class UserActionFilter(ILogger<UserActionFilter> log) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var result = await next(context);
        var http = context.HttpContext;
        if (HttpMethods.IsGet(http.Request.Method)) return result;

        var value = result is IValueHttpResult valued ? valued.Value : result is IResult ? null : result;
        log.LogInformation("User action {Method} {Route} on {@Ids}: {@Counts}",
            http.Request.Method, (http.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText, Ids(http.Request.RouteValues), Counts(value));
        return result;
    }

    public static Dictionary<string, string> Ids(RouteValueDictionary values) =>
        values.Where(v => v.Value is string s && (long.TryParse(s, out _) || Guid.TryParse(s, out _)))
            .ToDictionary(v => v.Key, v => (string)v.Value!);

    public static Dictionary<string, object> Counts(object? value) =>
        value?.GetType().GetProperties()
            .Where(p => p.GetIndexParameters().Length == 0 && p.PropertyType is var t && (t == typeof(int) || t == typeof(long) || t == typeof(bool)))
            .ToDictionary(p => p.Name, p => p.GetValue(value)!) ?? [];
}
