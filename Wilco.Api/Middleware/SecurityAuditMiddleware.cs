using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Middleware;

/// <summary>
///     Audits access refusals (401, 403) and quota overruns (429). Placed right after authentication (Program.cs), it sees
///     role refusals (authorization), those of "view as" (ViewAsGuard), those of the limiter, and business refusals thrown as exceptions
///     (<see cref="ApiException" /> 401/403, before the error handler turns them into a response). A refusal already traced during
///     the request (FunctionFilter, controller: <see cref="MarkAudited" />) is not traced a second time; nor is a locked datacenter
///     when the operation has traced its failure (<see cref="MarkFailureAudited" />), otherwise it is traced here: no arming refusal goes unnoticed.
///     429s are grouped (<see cref="RefusalAuditThrottle" />): per address on /mcp, per person on the rest of the API.
/// </summary>
public sealed class SecurityAuditMiddleware(RequestDelegate next)
{
    /// <summary>Set by GlobalExceptionHandler: error code of the response (a locked datacenter is first audited by the operation).</summary>
    public const string HandledErrorCodeKey = "ApiErrorCode";

    /// <summary>Set as soon as an access refusal is traced during the request (<see cref="IAuditService" />).</summary>
    internal const string AuditedKey = "wilco.accessDeniedAudited";

    /// <summary>Set as soon as an operation traces a failure during the request (<see cref="IAuditService" />).</summary>
    internal const string FailureAuditedKey = "wilco.failureAudited";

    /// <summary>The refusal of this request is already in the audit: do not trace it a second time.</summary>
    public static void MarkAudited(HttpContext? context)
    {
        if (context is not null)
            context.Items[AuditedKey] = true;
    }

    /// <summary>The operation of this request has traced its failure (locked datacenter included): do not trace it a second time.</summary>
    public static void MarkFailureAudited(HttpContext? context)
    {
        if (context is not null)
            context.Items[FailureAuditedKey] = true;
    }

    /// <summary>
    ///     Read-ahead (<c>/api/prefetch</c>): a refusal (rate exceeded by several tabs of the same account, missing right) is not an
    ///     access denied to trace, the page simply skips the read (339 "Access denied" in 24 h).
    /// </summary>
    public static bool IsQuiet(PathString path) => path.StartsWithSegments("/api/prefetch", StringComparison.OrdinalIgnoreCase);

    public async Task InvokeAsync(HttpContext context, IAuditService audit, RefusalAuditThrottle throttle)
    {
        try
        {
            await next(context);
        }
        catch (ApiException ex) when (ex.StatusCode is StatusCodes.Status401Unauthorized or StatusCodes.Status403Forbidden)
        {
            if (!IsQuiet(context.Request.Path) && !context.Items.ContainsKey(AuditedKey) && (ex.Code != ApiErrorCodes.DatacenterLocked || !context.Items.ContainsKey(FailureAuditedKey)))
                await AuditAsync(context, audit, ex.StatusCode, ex.Message);
            throw;
        }

        var status = context.Response.StatusCode;
        if (status is not (StatusCodes.Status401Unauthorized or StatusCodes.Status403Forbidden or StatusCodes.Status429TooManyRequests))
            return;
        if (context.Items.ContainsKey(AuditedKey) || IsQuiet(context.Request.Path))
            return;
        if (context.Items.TryGetValue(HandledErrorCodeKey, out var code) && code as string == ApiErrorCodes.DatacenterLocked
                                                                         && context.Items.ContainsKey(FailureAuditedKey))
            return;

        // /mcp (published by the UI's relay): repeated refusals (call without a token, rate) grouped, one audit per address and per window.
        // Elsewhere, the exceeded rate is grouped per person (without sign-in: per address).
        var mcp = context.Request.Path.StartsWithSegments(Mcp.LaboMcpExtensions.Path, StringComparison.OrdinalIgnoreCase);
        var admitted = status switch
        {
            StatusCodes.Status403Forbidden => 0,
            StatusCodes.Status429TooManyRequests when mcp => throttle.Admit(context, RefusalAuditThrottle.RateLimited),
            StatusCodes.Status429TooManyRequests => AppUser.ResolveId(context.User) is { } person
                ? throttle.AdmitPerson(person, RefusalAuditThrottle.ApiRateLimited)
                : throttle.Admit(context, RefusalAuditThrottle.ApiRateLimited),
            _ when mcp => throttle.Admit(context, RefusalAuditThrottle.NoToken),
            _ => 0
        };
        if (admitted is not { } grouped)
            return;

        await AuditAsync(context, audit, status, null, grouped);
    }

    private static Task AuditAsync(HttpContext context, IAuditService audit, int status, string? reason, int grouped = 0)
    {
        var user = AppUser.FromHttpContext(context);
        var details = status switch
        {
            StatusCodes.Status401Unauthorized => AuditDetail.Of(nameof(Messages.AuditText_Http_NoAuth)),
            StatusCodes.Status403Forbidden => user.Roles.Count > 0
                ? AuditDetail.Of(nameof(Messages.AuditText_Http_Roles), string.Join(", ", user.Roles))
                : AuditDetail.Of(nameof(Messages.AuditText_Http_RolesNone)),
            _ => AuditDetail.Of(nameof(Messages.AuditText_Http_Quota))
        };
        if (reason is not null)
            details = reason + " (" + details + ")";

        MarkAudited(context);
        return audit.LogAsync(user, AuditActions.AccessDenied, AuditEntityTypes.Security, $"{context.Request.Method} {context.Request.Path}",
            new AuditContext { Success = false, Detail = $"HTTP {status} — " + details + RefusalAuditThrottle.GroupedDetail(grouped) });
    }
}
