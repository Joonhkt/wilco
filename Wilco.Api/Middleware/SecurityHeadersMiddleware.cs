namespace Wilco.Api.Middleware;

/// <summary>
///     Headers set on all the API's responses: it only serves JSON, so nothing to execute, nothing to frame, nothing to keep in
///     cache unless the route decides otherwise. Only the Swagger pages (development) escape the content policy,
///     otherwise their scripts would not load.
/// </summary>
public sealed class SecurityHeadersMiddleware(RequestDelegate next)
{
    private static readonly KeyValuePair<string, string>[] _Always =
    [
        new("X-Content-Type-Options", "nosniff"),
        new("X-Frame-Options", "DENY"),
        new("Referrer-Policy", "strict-origin-when-cross-origin"),
        new("Permissions-Policy", "accelerometer=(), camera=(), geolocation=(), gyroscope=(), magnetometer=(), microphone=(), payment=(), usb=()")
    ];

    private const string ContentPolicy = "default-src 'none'; frame-ancestors 'none'";

    public Task InvokeAsync(HttpContext context)
    {
        var headers = context.Response.Headers;
        foreach (var (name, value) in _Always)
            headers[name] = value;

        if (!IsSwagger(context.Request.Path))
            headers.ContentSecurityPolicy = ContentPolicy;

        headers.TryAdd("Cache-Control", "no-store");
        return next(context);
    }

    private static bool IsSwagger(PathString path) => path.StartsWithSegments("/swagger", StringComparison.OrdinalIgnoreCase);
}
