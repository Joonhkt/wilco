using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace Wilco.Services.Auth;

/// <summary>Dev mode: the user is always authenticated as Authentication:DevUser / DevRoles.</summary>
internal sealed class DevUiAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    IOptions<UiAuthenticationOptions> settings) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "Dev";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var value = settings.Value;
        var name = string.IsNullOrWhiteSpace(value.DevName) ? value.DevUser : value.DevName.Trim();
        var claims = new List<Claim> { new(ClaimTypes.Name, name), new("preferred_username", value.DevUser) };
        claims.AddRange(value.DevRoles.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(role => new Claim(ClaimTypes.Role, role)));
        var identity = new ClaimsIdentity(claims, SchemeName, ClaimTypes.Name, ClaimTypes.Role);
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
    }
}
