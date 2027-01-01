using System.Security.Claims;
using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.AspNetCore.Authentication;
using Wilco.Api.Controllers;
using Wilco.Api.Services;

namespace Wilco.Api.Auth;

/// <summary>Rights of the current request (set by <see cref="WilcoClaimsTransformation" />).</summary>
public interface IAccessContext
{
    EffectiveAccessDto? Current { get; }

    /// <summary>Does the capability apply on this scope for the caller?</summary>
    bool Allows(string capability, ScopeType scopeType = ScopeType.All, string? scopeId = null, string? datacenterId = null);

    /// <summary>
    ///     Scope of a function for the caller, to filter a read. Outside a request (background process) or under
    ///     <see cref="Unrestricted" />: all; request without computed rights: nothing.
    /// </summary>
    AccessScope Scope(string function);

    /// <summary>
    ///     Computation shared between several people (health report kept for a minute…): no scope filter until Dispose; the
    ///     result is then filtered for each caller.
    /// </summary>
    IDisposable Unrestricted();

    /// <summary>
    ///     Background read for a person (bell kept warm): until Dispose, their rights replace those of the request, even
    ///     outside a request (otherwise a background process sees everything). Set inside the background task itself.
    /// </summary>
    IDisposable As(EffectiveAccessDto access);
}

internal static class AccessContextExtensions
{
    /// <summary>Rights of the request; 403 if they have not been computed.</summary>
    public static EffectiveAccessDto Required(this IAccessContext access) =>
        access.Current ?? throw Exceptions.ApiException.Forbidden(Messages.Error_Access_Unavailable);
}

internal sealed class AccessContext(IHttpContextAccessor http) : IAccessContext
{
    private static readonly AsyncLocal<bool> _Unrestricted = new();
    private static readonly AsyncLocal<EffectiveAccessDto?> _As = new();

    public EffectiveAccessDto? Current => _As.Value ?? http.ReadLive(c => c.Items[WilcoClaimsTransformation.AccessItem] as EffectiveAccessDto);

    public bool Allows(string capability, ScopeType scopeType = ScopeType.All, string? scopeId = null, string? datacenterId = null) =>
        Current is { } access && AccessRules.Allows(access.Grants, capability, scopeType, scopeId, datacenterId);

    public AccessScope Scope(string function)
    {
        if (_Unrestricted.Value)
            return AccessScope.Everything;
        if (_As.Value is { } person)
            return AccessScope.Of(person.Grants, function);
        if (http.HttpContext is null)
            return AccessScope.Everything;
        return Current is { } access ? AccessScope.Of(access.Grants, function) : AccessScope.Nothing;
    }

    public IDisposable Unrestricted()
    {
        var previous = _Unrestricted.Value;
        _Unrestricted.Value = true;
        return new Restore(previous);
    }

    public IDisposable As(EffectiveAccessDto access)
    {
        ArgumentNullException.ThrowIfNull(access);
        var previous = _As.Value;
        _As.Value = access;
        return new RestorePerson(previous);
    }

    private sealed class Restore(bool previous) : IDisposable
    {
        public void Dispose() => _Unrestricted.Value = previous;
    }

    private sealed class RestorePerson(EffectiveAccessDto? previous) : IDisposable
    {
        public void Dispose() => _As.Value = previous;
    }
}

/// <summary>
///     On each authenticated request: computes the caller's rights from the database and adds the roles that follow from them
///     (infra Admin → DevOps, lab, clients), so that the basic authorizations remain valid.
///     "View as": an admin sends the <see cref="ViewAsHeader" /> header; the request is then evaluated with the rights of
///     that person, and any modification is refused (<see cref="ViewAsGuard" />).
/// </summary>
internal sealed class WilcoClaimsTransformation(IAccessResolver resolver, IHttpContextAccessor http,
    Services.Connexion.ExternalPresenceService presence) : IClaimsTransformation
{
    public const string ViewAsHeader = "X-Wilco-View-As";

    internal const string AccessItem = "wilco.access";
    internal const string ViewAsItem = "wilco.viewAs";
    internal const string ViewAsDeniedItem = "wilco.viewAsDenied";

    /// <summary>Inputs of the rights computation (<see cref="AccessInputs" />), kept for the duration of the request.</summary>
    internal const string AccessInputsItem = "wilco.accessInputs";

    /// <summary>Inputs of the rights computation of this request (absent outside an authenticated request).</summary>
    internal static AccessInputs? InputsOf(HttpContext context) => context.Items[AccessInputsItem] as AccessInputs;

    private const string MarkerClaim = Entities.Constants.Product.Id + ":access";

    public async Task<ClaimsPrincipal> TransformAsync(ClaimsPrincipal principal)
    {
        var context = http.HttpContext;
        if (context is null || principal.Identity is not { IsAuthenticated: true } || principal.HasClaim(c => c.Type == MarkerClaim))
            return principal;

        var roles = principal.Claims.Where(c => c.Type is ClaimTypes.Role or "roles").Select(c => c.Value).Distinct(StringComparer.Ordinal).ToList();
        // Technical role of the interface: only for its own token (or the Dev mode, which signs nothing). An application role of the same name given
        // to a person at their provider opens nothing: they go on as a person, without it.
        if (roles.Remove(UserRoles.WilcoWeb) && IsInterface(principal))
            return principal;

        var id = AppUser.ResolveId(principal) ?? "anonymous";
        var groups = principal.Claims.Where(c => c.Type == "groups").Select(c => c.Value).ToList();
        // Account of the Permissions page: its rights come from the database, never from the token roles (copy from the cookie, which may date from before
        // a revocation or a deactivation). Disabled account: no role, everything is refused.
        // Person who came through OpenID or the directory: likewise, their rights come from the database (their identifier and linked groups).
        var account = id.StartsWith(RightsService.UserPrincipalPrefix, StringComparison.Ordinal)
                      || principal.HasClaim(c => c.Type == SignInRules.SourceClaim)
                      || AccountRules.KindOf(id, false) is AccountKind.OpenId or AccountKind.Directory;
        // Person from the directory or OpenID that their source no longer finds (re-read at most at the Settings interval): API tokens
        // revoked, no right, session closed by the interface (Active false), like a disabled local account.
        if (!await presence.StillPresentAsync(id, context.RequestAborted))
        {
            context.Items[AccessItem] = new EffectiveAccessDto { PrincipalId = id, DisplayName = AppUser.ResolveEmail(principal), Active = false };
            return Rebuild(principal, []);
        }

        // Limited API/MCP key (rights, object groups): rights of the person ∩ those of the key; losing a right therefore also removes it
        // from the key. The received principal, not context.User: the latter is only set after the transformation (otherwise the limit never applied).
        // The limit goes into the inputs: each recomputation after the request (real time, console, scheduled) applies it again.
        var key = PersonalTokenAuthenticationHandler.IsTokenPrincipal(principal)
            ? KeyLimit.Of(principal.FindFirst(ApiTokenService.ScopeClaim)?.Value, principal.FindFirst(ApiTokenService.PerimeterClaim)?.Value)
            : null;
        // Number of the key: a scheduling made by this call keeps it and refuses to start if the key no longer exists or no longer opens it.
        long? keyId = PersonalTokenAuthenticationHandler.IsTokenPrincipal(principal)
                      && long.TryParse(principal.FindFirst(ApiTokenService.TokenIdClaim)?.Value, System.Globalization.NumberStyles.None,
                          System.Globalization.CultureInfo.InvariantCulture, out var tokenId)
            ? tokenId
            : null;
        var inputs = new AccessInputs(id, AppUser.ResolveEmail(principal), account ? [] : roles, groups, key, keyId);
        var access = await resolver.ResolvePresentAsync(inputs, context.RequestAborted);
        // Token roles are never added to those of a limited key (they would give back what the limit removed).
        var tokenLimited = key is not null && (key.Functions() is not null || key.Groups() is not null);
        context.Items[AccessInputsItem] = inputs;

        var target = ViewAsTarget(context.Request.Headers);
        if (!string.IsNullOrWhiteSpace(target))
        {
            if (!AccessRules.Allows(access.Grants, Capabilities.ViewAs, ScopeType.All, null))
            {
                context.Items[ViewAsDeniedItem] = true;
            }
            else
            {
                // The rights of the person viewed, without the admin's roles: their pages and data, as they see them (once their
                // temporary password is changed, if it is not yet: the interface reports it), limited to the caller's rights.
                var seen = AccessRules.ViewedBy(await resolver.PreviewAsync(target, context.RequestAborted), access.Grants);
                context.Items[ViewAsItem] = target;
                context.Items[AccessItem] = seen;
                return Rebuild(principal, seen.Roles);
            }
        }

        context.Items[AccessItem] = access;
        // Blocked also wins over the token roles (DevOps from Entra ID…): no role.
        return Rebuild(principal, account || access.Blocked || tokenLimited ? access.Roles : roles.Union(access.Roles, StringComparer.Ordinal));
    }

    private static bool IsInterface(ClaimsPrincipal principal) =>
        principal.Identity?.AuthenticationType == DevAuthenticationHandler.SchemeName || AppUser.ResolveId(principal) == LocalAuth.WebSubject;

    /// <summary>Person requested by "View as": empty if none.</summary>
    internal static string ViewAsTarget(IHeaderDictionary headers) =>
        headers[ViewAsHeader].ToString();

    /// <summary>Same identity, roles replaced ("roles" claims and ClaimTypes.Role, read by both authentication modes).</summary>
    private static ClaimsPrincipal Rebuild(ClaimsPrincipal principal, IEnumerable<string> roles)
    {
        var source = principal.Identity as ClaimsIdentity;
        var claims = principal.Claims.Where(c => c.Type is not (ClaimTypes.Role or "roles")).ToList();
        foreach (var role in roles.Distinct(StringComparer.Ordinal))
        {
            claims.Add(new Claim(ClaimTypes.Role, role));
            claims.Add(new Claim("roles", role));
        }

        claims.Add(new Claim(MarkerClaim, "1"));
        var identity = new ClaimsIdentity(claims, source?.AuthenticationType ?? "Wilco", source?.NameClaimType ?? ClaimTypes.Name,
            source?.RoleClaimType ?? ClaimTypes.Role);
        return new ClaimsPrincipal(identity);
    }
}

/// <summary>"View as": read-only, and reserved for whoever has the "View as" function.</summary>
internal static class ViewAsGuard
{
    public static IApplicationBuilder UseViewAsGuard(this IApplicationBuilder app) =>
        app.Use(async (context, next) =>
        {
            var denied = context.Items.ContainsKey(WilcoClaimsTransformation.ViewAsDeniedItem);
            // The real-time hub writes nothing (subscriptions to live updates only): its negotiation and sends (POST) remain allowed.
            var readOnly = context.Items.ContainsKey(WilcoClaimsTransformation.ViewAsItem)
                           && !(HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method) || HttpMethods.IsOptions(context.Request.Method))
                           && !context.Request.Path.StartsWithSegments(HubMethods.HubPath, StringComparison.OrdinalIgnoreCase);
            if (denied || readOnly)
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                await context.Response.WriteAsJsonAsync(ApiResponse<object>.Fail(new ErrorDetail
                {
                    Code = ApiErrorCodes.Forbidden, Message = denied ? Messages.Error_ViewAs_Forbidden : Messages.Error_ViewAs_ReadOnly
                }));
                return;
            }

            // Reading through the header alone (token included, without going through the recorded start): recorded too, once per window.
            if (context.Items.TryGetValue(WilcoClaimsTransformation.ViewAsItem, out var item) && item is string target)
            {
                var caller = AppUser.FromHttpContext(context);
                if (context.RequestServices.GetRequiredService<ViewAsAuditThrottle>().Admit(caller.Id, target))
                {
                    var seen = context.Items[WilcoClaimsTransformation.AccessItem] as EffectiveAccessDto;
                    await context.RequestServices.GetRequiredService<IAuditService>().LogAsync(caller, AuditActions.ViewAsStart,
                        ViewAsController.EntityType(target), target,
                        new AuditContext { EntityName = seen?.DisplayName, Detail = AuditDetail.Of(nameof(Messages.AuditText_ViewAsStart), seen?.DisplayName ?? target) });
                }
            }

            await next();
        });
}
