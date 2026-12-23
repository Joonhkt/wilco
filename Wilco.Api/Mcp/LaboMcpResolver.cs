using Entities.Models;
using Wilco.Api.Auth;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using static Entities.Localization.Text;

namespace Wilco.Api.Mcp;

/// <summary>
///     A lab environment is designated by its name or its identifier in all MCP tools (`environment` parameter).
///     A single not-found message, which never says who another person's environment belongs to.
/// </summary>
internal static class LaboMcpResolver
{
    /// <summary>Identifier of the targeted environment: by identifier (the service hides another person's ones), otherwise by name among mine.</summary>
    public static async Task<string> IdAsync(ILaboService labo, AppUser user, EffectiveAccessDto access, string environment, CancellationToken ct)
    {
        var wanted = environment.Trim();
        try
        {
            return (await labo.GetEnvironmentAsync(wanted, user, access, ct)).Id;
        }
        catch (ApiException ex) when (ex.StatusCode is StatusCodes.Status403Forbidden or StatusCodes.Status404NotFound)
        {
            // Not a visible identifier: try by name among mine.
        }

        var mine = (await labo.GetAccueilAsync(user, access, ct)).Environments;
        return LaboMcpRules.Find(mine, wanted) is { } found && LaboMcpRules.IsMine(found, user.Id)
            ? found.Id
            : throw ApiException.NotFound(F(Messages.Error_Mcp_EnvironmentUnknown, wanted));
    }
}
