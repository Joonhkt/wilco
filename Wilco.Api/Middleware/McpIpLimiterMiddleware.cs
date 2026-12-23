using System.Globalization;
using System.Threading.RateLimiting;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Middleware;

/// <summary>
///     Rate limit of "/mcp" per IP address, BEFORE authentication (Program.cs): a loop of requests without a token or with a fake
///     "wlc_…" gets 429 without any database read or token check. The refusal is audited at most once per address and per window
///     (<see cref="RefusalAuditThrottle" />); the rate comes from "securite.jetons.debit-ip".
/// </summary>
internal sealed class McpIpLimiterMiddleware : IDisposable
{
    private readonly RequestDelegate _Next;
    private readonly PartitionedRateLimiter<HttpContext> _Limiter;

    public McpIpLimiterMiddleware(RequestDelegate next, ISettingsService settings)
    {
        _Next = next;
        _Limiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
            RateLimitPartition.GetFixedWindowLimiter(context.Connection.RemoteIpAddress?.ToString() ?? "?", _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = (int)Math.Max(1, settings.GetInteger(ApiTokenSettings.McpPerIpPerMinute)),
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));
    }

    public async Task InvokeAsync(HttpContext context, RefusalAuditThrottle throttle, IAuditService audit, ILogger<McpIpLimiterMiddleware> logger)
    {
        if (!context.Request.Path.StartsWithSegments(Mcp.LaboMcpExtensions.Path, StringComparison.OrdinalIgnoreCase))
        {
            await _Next(context);
            return;
        }

        using var lease = _Limiter.AttemptAcquire(context);
        if (lease.IsAcquired)
        {
            await _Next(context);
            return;
        }

        context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        if (lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
            context.Response.Headers.RetryAfter = ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
        if (throttle.Admit(context, RefusalAuditThrottle.RateLimited) is not { } grouped)
            return;
        var target = $"{context.Request.Method} {context.Request.Path}";
        logger.LogWarning("Débit de /mcp dépassé par {Ip}", context.Connection.RemoteIpAddress);
        await audit.LogAsync(AppUser.FromHttpContext(context), AuditActions.AccessDenied, AuditEntityTypes.Security, target,
            new AuditContext { Success = false, Detail = "HTTP 429 — " + AuditDetail.Of(nameof(Messages.AuditText_McpIpRate)) + RefusalAuditThrottle.GroupedDetail(grouped) });
    }

    public void Dispose() => _Limiter.Dispose();
}
