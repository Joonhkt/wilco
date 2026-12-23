using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using Wilco.Api.Configuration;

namespace Wilco.Api.Auth;

/// <summary>
///     Dev mode: every request is authenticated as a fixed user (Authentication:DevUser / DevRoles).
///     Refused outside the Development environment unless explicitly opted in (cf. Program.cs).
/// </summary>
internal sealed class DevAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    IOptions<AuthenticationModeOptions> authOptions) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "Dev";

    /// <summary>Identifier of the Dev mode user ("oid" claim): that of their lab environments.</summary>
    internal static string PrincipalId(string devUser) => "dev-" + devUser;

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var settings = authOptions.Value;
        var claims = new List<Claim>
        {
            new("oid", PrincipalId(settings.DevUser)),
            new("preferred_username", settings.DevUser),
            new(ClaimTypes.Name, settings.DevUser)
        };
        if (!string.IsNullOrWhiteSpace(settings.DevName))
            claims.Add(new Claim("name", settings.DevName.Trim()));
        claims.AddRange(settings.DevRoles
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(role => new Claim(ClaimTypes.Role, role)));
        claims.AddRange(settings.DevGroups
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(group => new Claim("groups", group)));

        // TV of a display link (/tv): the interface has no technical token in Dev or demo mode (nothing to sign); it therefore calls
        // the API without a token and Dev mode gives it the technical role of this single route (the display token itself is always judged).
        // Same for re-reading the interface configuration (every 30 s): without this role, each re-read would be an "Access denied" in the audit.
        if (Request.Path.StartsWithSegments("/api/wall-display", StringComparison.OrdinalIgnoreCase)
            || Request.Path.StartsWithSegments("/api/web-configuration", StringComparison.OrdinalIgnoreCase))
            claims.Add(new Claim(ClaimTypes.Role, Entities.Constants.UserRoles.WilcoWeb));

        var identity = new ClaimsIdentity(claims, SchemeName, ClaimTypes.Name, ClaimTypes.Role);
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
    }
}
