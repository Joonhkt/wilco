using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Pure core of the accounts: origin of an account from its identifier, identifiers reserved for the configuration accounts, rights
///     withheld as long as a temporary password is not changed.
/// </summary>
public static class AccountRules
{
    /// <summary>Prefix of the local accounts in the database (Rights page).</summary>
    public const string LocalPrefix = "user:";

    /// <summary>Prefix of the accounts from the server configuration (Authentication:LocalUsers).</summary>
    public const string ConfigurationPrefix = "local:";

    /// <summary>Identifier reserved by default: that of the administrator account of the configuration.</summary>
    public const string DefaultReservedLogins = "admin";

    /// <summary>Origin of an account: "user:" (database), "local:" (configuration), "oidc:" (OpenID), "ldap:" (directory), otherwise Entra ID, or the fixed user of Dev mode.</summary>
    public static AccountKind KindOf(string principalId, bool devMode)
    {
        if (principalId.StartsWith(LocalPrefix, StringComparison.Ordinal))
            return AccountKind.Local;
        if (principalId.StartsWith(ConfigurationPrefix, StringComparison.Ordinal))
            return AccountKind.Configuration;
        if (principalId.StartsWith(SignInRules.OpenIdPrefix, StringComparison.Ordinal))
            return AccountKind.OpenId;
        if (principalId.StartsWith(SignInRules.DirectoryPrefix, StringComparison.Ordinal))
            return AccountKind.Directory;
        return devMode ? AccountKind.Development : AccountKind.Entra;
    }

    /// <summary>Person coming from outside (directory, OpenID, Entra ID): whether they still exist is checked again with their source.</summary>
    public static bool RereadAtSource(string principalId) => KindOf(principalId, false) is AccountKind.Directory or AccountKind.OpenId or AccountKind.Entra;

    /// <summary>Identifier of the local account ("user:&lt;id&gt;" → "&lt;id&gt;"), or null for another account.</summary>
    public static string? LocalId(string principalId) =>
        principalId.StartsWith(LocalPrefix, StringComparison.Ordinal) && principalId.Length > LocalPrefix.Length ? principalId[LocalPrefix.Length..] : null;

    /// <summary>
    ///     Reserved identifiers (setting Authentication:ReservedLogins, separated by commas; "admin" if it is empty), compared
    ///     case-insensitively as at sign-in.
    /// </summary>
    public static IReadOnlySet<string> ParseReservedLogins(string? setting)
    {
        var logins = (string.IsNullOrWhiteSpace(setting) ? DefaultReservedLogins : setting)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return new HashSet<string>(logins, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    ///     Rights of an account that must change its temporary password: no profile, space, role or capability (only the
    ///     "api/me" routes respond to it); unchanged otherwise.
    /// </summary>
    public static EffectiveAccessDto WithheldUntilPasswordChange(EffectiveAccessDto access) =>
        access.MustChangePassword ? access with { Profiles = [], Spaces = [], Roles = [], Grants = [], HeldFunctions = [] } : access;
}
