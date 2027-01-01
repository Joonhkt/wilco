using System.Globalization;
using System.Security.Claims;
using Entities.Services;
using Entities.Validation;

namespace Wilco.Api.Auth;

/// <summary>User behind a request: identity for arming, audit and tasks.</summary>
public sealed record AppUser(string Id, string Email, IReadOnlyList<string> Roles, string? IpAddress, string? CorrelationId)
{
    /// <summary>
    ///     Code of the client on whose behalf the portal's service account acts: it goes in the signed order, and the connector picks that
    ///     client's Proxmox account. Null for any other user.
    /// </summary>
    public string? PortalClient { get; init; }

    /// <summary>Technical user of background processes (task tracking).</summary>
    public static AppUser System { get; } = new("system", "system", [], null, null);

    /// <summary>Settings put in place by the demo at startup: counted as default values on the Settings page.</summary>
    public static AppUser Demo { get; } = new(AdministrationOverview.DemoAuthor, AdministrationOverview.DemoAuthor, [], null, null);

    private const string ObjectIdClaim = "http://schemas.microsoft.com/identity/claims/objectidentifier";

    /// <summary>Claims that can carry the email address, in order of preference (Entra ID v2 then v1 tokens, local accounts).</summary>
    private static readonly string[] _MailClaims = ["preferred_username", ClaimTypes.Upn, "upn", ClaimTypes.Email, "email", "unique_name", ClaimTypes.Name];

    /// <summary>
    ///     Valid email address of the person, if their identity gives one (lab reminders, answer to a request); null otherwise. An
    ///     Entra ID v1 token has no "preferred_username": the address is then read from "upn", "email" or "unique_name".
    /// </summary>
    public string? MailAddress { get; init; }

    /// <summary>
    ///     Number of the API token making the call, null without a token: an arming granted to this token (request approved through a link)
    ///     applies to it alone, and follows its jobs.
    /// </summary>
    public long? TokenId { get; init; }

    /// <summary>
    ///     Arming key (<see cref="Services.IArmingService" />): the person in the interface, or this token alone ("personne#jeton:n°").
    ///     Arming is specific to the key and to the person: the person's arming does not make their tokens write,
    ///     and that of a token (approval of an MCP tool, job it starts) applies neither to the person nor to their other tokens.
    /// </summary>
    public string ArmingId => TokenId is { } token ? ArmingIdOf(Id, token) : Id;

    /// <summary>Arming key of token <paramref name="tokenId" /> of the person <paramref name="userId" />.</summary>
    public static string ArmingIdOf(string userId, long tokenId) => $"{userId}#jeton:{tokenId.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>
    ///     Origin (screen, token, MCP, <see cref="Entities.Models.AuditOrigins" />) of the request that started the action, taken along with
    ///     the person: a job run after the request has ended keeps it for each audit line of its steps. Null: no request
    ///     (scheduled task, resume at startup), the audit falls back to the current request, otherwise "system".
    /// </summary>
    public string? AuditOrigin { get; init; }

    /// <summary>
    ///     True for a scheduled or automatic action started by the person (scheduled maintenance, planned action, resume at startup):
    ///     its writes go with their <c>!auto</c> Proxmox token, not their <c>!wilco</c> token.
    /// </summary>
    public bool Automated { get; init; }

    /// <summary>Someone at the screen: neither an API key, nor a scheduled action, nor the application itself.</summary>
    internal bool IsPerson => TokenId is null && !Automated && Id != System.Id;

    internal static string? ResolveId(ClaimsPrincipal principal) =>
        principal.FindFirst("oid")?.Value
        ?? principal.FindFirst(ObjectIdClaim)?.Value
        ?? principal.FindFirst(ClaimTypes.NameIdentifier)?.Value
        ?? principal.FindFirst("sub")?.Value;

    internal static string ResolveEmail(ClaimsPrincipal principal) =>
        principal.FindFirst("preferred_username")?.Value
        ?? principal.FindFirst(ClaimTypes.Upn)?.Value
        ?? principal.FindFirst("upn")?.Value
        ?? principal.FindFirst(ClaimTypes.Email)?.Value
        ?? principal.Identity?.Name
        ?? "inconnu";

    /// <summary>First claim that is a valid email address (see <see cref="MailAddress" />), otherwise null.</summary>
    internal static string? ResolveMailAddress(ClaimsPrincipal principal) =>
        _MailClaims.SelectMany(type => principal.FindAll(type)).Select(c => c.Value.Trim()).FirstOrDefault(v => IntegrationValidator.Email(v) is null);

    internal static AppUser FromHttpContext(HttpContext context)
    {
        var principal = context.User;
        var roles = principal.Claims
            .Where(c => c.Type is ClaimTypes.Role or "roles")
            .Select(c => c.Value)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        return new AppUser(
            ResolveId(principal) ?? "anonymous",
            ResolveEmail(principal),
            roles,
            Entities.Services.LocalLoginRules.Ip(context.Connection.RemoteIpAddress?.ToString()),
            context.Items.TryGetValue("CorrelationId", out var correlation) ? correlation as string : context.TraceIdentifier)
        {
            AuditOrigin = Services.AuditService.OriginOf(context),
            MailAddress = ResolveMailAddress(principal),
            TokenId = PersonalTokenAuthenticationHandler.IsTokenRequest(context)
                      && long.TryParse(principal.FindFirst(Services.ApiTokenService.TokenIdClaim)?.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var token)
                ? token
                : null
        };
    }
}
