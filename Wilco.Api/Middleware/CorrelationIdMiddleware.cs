using Entities.Services;
using Microsoft.Extensions.Primitives;
using Serilog.Context;

namespace Wilco.Api.Middleware;

/// <summary>
///     Tracking number of a request. The one that the caller sends in <c>X-Correlation-ID</c> is reused if it is reasonable (64 characters
///     at most, without the prefix reserved for the reads of the Logs page), otherwise a new one is generated. It is returned in the response, stored in <c>HttpContext.Items</c> and added to each log
///     line written during the request.
/// </summary>
public sealed class CorrelationIdMiddleware(RequestDelegate next)
{
    private const string HeaderName = "X-Correlation-ID";
    private const string ItemKey = "CorrelationId";
    private const int LongestAccepted = 64;

    public async Task InvokeAsync(HttpContext context)
    {
        var id = Choose(context.Request.Headers[HeaderName]);
        context.Items[ItemKey] = id;
        context.Response.OnStarting(EchoAsync, (context.Response, id));

        using var _ = LogContext.PushProperty(ItemKey, id);
        await next(context);
    }

    private static string Choose(StringValues received)
    {
        var candidate = received.FirstOrDefault();
        // The prefix of the Logs reads is only set by the server: a caller cannot use it to get their writes throttled or collapsed in the audit.
        return string.IsNullOrEmpty(candidate) || candidate.Length > LongestAccepted || AuditLogsRead.IsRead(candidate) ? Guid.NewGuid().ToString("N") : candidate;
    }

    private static Task EchoAsync(object state)
    {
        var (response, id) = ((HttpResponse, string))state;
        response.Headers[HeaderName] = id;
        return Task.CompletedTask;
    }
}
