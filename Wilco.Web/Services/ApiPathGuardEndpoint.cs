using Entities.Models;
using Entities.Resources;

namespace Wilco.Services;

/// <summary>
///     "/api/…" requested from the interface (the API has its own port, docs/compte.md): <see cref="ApiResponse{T}" /> response as JSON, never
///     the redirect to /login that the default page gave (a script was reading HTML). Without a session or with an Authorization
///     header (token, even a valid one: the interface does not judge it): 401; with a session: 404. The relays declared more
///     precisely (/api/enrolement/…, /api/modules/enrolment…) keep control.
/// </summary>
internal static class ApiPathGuardEndpoint
{
    public const string Pattern = "/api/{**rest}";

    public static void MapApiPathGuard(this WebApplication app) =>
        app.Map(Pattern, AnswerAsync).AllowAnonymous().DisableAntiforgery();

    internal static Task AnswerAsync(HttpContext context)
    {
        var signedIn = context.User.Identity?.IsAuthenticated == true && !context.Request.Headers.ContainsKey("Authorization");
        context.Response.StatusCode = signedIn ? StatusCodes.Status404NotFound : StatusCodes.Status401Unauthorized;
        if (!signedIn)
            context.Response.Headers.WWWAuthenticate = "Bearer";
        return context.Response.WriteAsJsonAsync(ApiResponse<object>.Fail(new ErrorDetail
        {
            Code = signedIn ? ApiErrorCodes.NotFound : ApiErrorCodes.Unauthorized, Message = Messages.Error_Api_NotOnInterface
        }), context.RequestAborted);
    }
}
