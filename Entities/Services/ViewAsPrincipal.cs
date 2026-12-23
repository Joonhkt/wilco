using System.Security.Claims;

namespace Entities.Services;

/// <summary>
///     "View as": the session person as the UI reads them during the mode (AuthorizeView, IsInRole). Same identity (name, identifier,
///     sign-in source: the API and the audit remain those of the admin), but their roles are removed and replaced by those of the
///     viewed person, already limited by the API to the admin's rights (<see cref="AccessRules.ViewedBy" />): never more than the
///     real person. Viewed roles unknown (rights not read yet): no role.
/// </summary>
public static class ViewAsPrincipal
{
    /// <summary>Claim types that carry a role (local account, Entra ID), in addition to the role type of each identity.</summary>
    private static readonly string[] _RoleTypes = [ClaimTypes.Role, "roles", "role"];

    public static ClaimsPrincipal Of(ClaimsPrincipal real, IEnumerable<string>? viewedRoles)
    {
        if (real.Identity?.IsAuthenticated != true)
            return real;
        var roles = (viewedRoles ?? []).Where(r => !string.IsNullOrWhiteSpace(r)).Distinct(StringComparer.Ordinal).ToList();
        var identities = real.Identities.Select((identity, index) =>
        {
            var copy = new ClaimsIdentity(identity.Claims.Where(c => !IsRole(identity, c)), identity.AuthenticationType, identity.NameClaimType,
                identity.RoleClaimType);
            if (index == 0)
                copy.AddClaims(roles.Select(r => new Claim(identity.RoleClaimType, r)));
            return copy;
        });
        return new ClaimsPrincipal(identities);
    }

    private static bool IsRole(ClaimsIdentity identity, Claim claim) =>
        claim.Type == identity.RoleClaimType || _RoleTypes.Contains(claim.Type, StringComparer.Ordinal);
}
