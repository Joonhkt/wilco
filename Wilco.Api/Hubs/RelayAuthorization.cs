using Entities.Resources;
using Microsoft.AspNetCore.Authorization;
using Wilco.Api.Auth;

namespace Wilco.Api.Hubs;

/// <summary>
///     Common authorization of the WebSocket relays (console, Docker terminal, node shell): the relay's roles, and never a personal
///    token. A token has neither the arming, nor the passkey, nor the "Command" right that the UI asks for; an open
///     session survived its revocation. A client of the API or of the MCP server goes through the command tools, not through these relays.
/// </summary>
internal static class RelayAuthorization
{
    /// <summary>Relay roles and refusal of the personal token (message <see cref="Messages.Error_ApiToken_NoShell" />).</summary>
    public static TBuilder RequireRelayAuthorization<TBuilder>(this TBuilder builder, string roles) where TBuilder : IEndpointConventionBuilder =>
        builder.RequireAuthorization(new AuthorizeAttribute { Roles = roles })
            .RequireAuthorization(policy => policy.AddRequirements(new NotByTokenRequirement(nameof(Messages.Error_ApiToken_NoShell))));
}
