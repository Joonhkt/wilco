using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Entities.Models;

namespace Entities.Services;

/// <summary>Address of a directory server: host, port, and LDAPS (TLS from the start) or StartTLS (never in clear text).</summary>
public sealed record DirectoryServer(string Host, int Port, bool Ldaps);

/// <summary>State of an Entra ID provider's secret with regard to its expiry date (typed in: Graph is not called).</summary>
public enum SecretExpiryState
{
    /// <summary>No date entered: nothing to say.</summary>
    Unknown,

    Valid,

    /// <summary>Expires within the warning period (today included).</summary>
    Soon,

    Expired
}

/// <summary>
///     Pure core of the sign-in through OpenID Connect and through the directory (tested): provider addresses, default settings of the wizard,
///     keys of groups and people, escaped LDAP filters, readable names taken from a DN.
/// </summary>
public static partial class SignInRules
{
    /// <summary>Source of the people and groups of the directory.</summary>
    public const string DirectorySource = "ldap";

    /// <summary>Entra ID provider read from the server configuration (AzureAd section), as a fallback as long as Settings has none.</summary>
    public const string ConfigurationProviderId = "config";

    /// <summary>Prefix of the people and groups of the directory.</summary>
    public const string DirectoryPrefix = "ldap:";

    /// <summary>Prefix of the people and groups of an OpenID provider other than Entra ID.</summary>
    public const string OpenIdPrefix = "oidc:";

    /// <summary>Claim of the API call token: the person comes from a provider or from the directory, their permissions come from the database.</summary>
    public const string SourceClaim = Entities.Constants.Product.Id + ":src";

    /// <summary>Callback path of all providers, in English.</summary>
    public const string ReturnPath = "/signin/callback";

    /// <summary>
    ///     Old callback path, still served for one version: already registered at providers, it receives the code
    ///     (never redirected: the code and the state would be read again elsewhere).
    /// </summary>
    public const string LegacyReturnPath = "/connexion/retour";

    /// <summary>Callback path registered for a provider: the old one only if it is requested as such, otherwise the English one.</summary>
    public static string StoredReturnPath(string? path) => string.Equals(path, LegacyReturnPath, StringComparison.Ordinal) ? LegacyReturnPath : ReturnPath;

    /// <summary>
    ///     Callback address to send to the provider: the one received (new or old path at the end), its path replaced by the one registered
    ///     at this provider; null if the received address is not a callback address.
    /// </summary>
    public static string? RedirectFor(string? requested, string? providerPath)
    {
        if (!Uri.TryCreate(requested, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(uri.Query)
            || !IsReturnPath(uri.AbsolutePath))
            return null;
        var path = uri.AbsolutePath;
        var root = path[..^(path.EndsWith(ReturnPath, StringComparison.Ordinal) ? ReturnPath.Length : LegacyReturnPath.Length)];
        return uri.GetLeftPart(UriPartial.Authority) + root + StoredReturnPath(providerPath);
    }

    /// <summary>Recognized callback path (new or old) at the end of a callback address.</summary>
    public static bool IsReturnPath(string absolutePath) =>
        absolutePath.EndsWith(ReturnPath, StringComparison.Ordinal) || absolutePath.EndsWith(LegacyReturnPath, StringComparison.Ordinal);

    /// <summary>
    ///     Callback address in http outside the local machine: Entra ID refuses it (for example on an installation without HTTPS). Localhost and
    ///     127.0.0.1 pass, they are used for development.
    /// </summary>
    public static bool RedirectNeedsHttps(string? redirectUri) =>
        Uri.TryCreate(redirectUri, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttp && !uri.IsLoopback;

    /// <summary>
    ///     Date suggested for "Replace the secret": that of the current secret as long as it has not expired (the Azure portal often gives the
    ///     same duration), nothing if it has expired or has no date: a past date would be immediately "expired".
    /// </summary>
    public static DateOnly? ReplacementExpiry(SignInProviderDto provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        return provider.SecretExpiry is SecretExpiryState.Valid or SecretExpiryState.Soon ? provider.SecretExpiresOn : null;
    }

    /// <summary>
    ///     Graph permissions requested by the Entra ID wizard (application): read a person and their groups, search for a group, and
    ///     send a Teams notification to a person (<c>TeamsActivity.Send</c>, "My Teams" of My account).
    /// </summary>
    public static readonly IReadOnlyList<string> GraphPermissions = ["User.Read.All", "GroupMember.Read.All", "TeamsActivity.Send"];

    /// <summary>Page of the application's permissions in the Azure portal ("Grant in Entra ID").</summary>
    public static string GraphConsentUrl(string clientId) => GraphConsentPrefix + Uri.EscapeDataString(clientId.Trim());

    /// <summary>Start of <see cref="GraphConsentUrl" /> (the Health page recognizes the "Grant in Entra ID" button by it).</summary>
    public const string GraphConsentPrefix = "https://portal.azure.com/#view/Microsoft_AAD_RegisteredApps/ApplicationMenuBlade/~/CallAnAPI/appId/";

    /// <summary>
    ///     Does the kept secret of a provider go to the same place? Same type, same issuer (tenant or address) and
    ///     same client identifier; otherwise an empty secret is refused: "Test" or "Save" would send the kept secret to the typed address.
    /// </summary>
    public static bool SameProviderDestination(SignInProviderKind keptKind, string? keptTenant, string? keptIssuer, string keptClientId, SignInProviderRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return keptKind == request.Kind
               && string.Equals(Authority(keptKind, keptTenant, keptIssuer), Authority(request.Kind, request.Tenant, request.Issuer), StringComparison.OrdinalIgnoreCase)
               && string.Equals((keptClientId ?? "").Trim(), request.ClientId.Trim(), StringComparison.Ordinal);
    }

    /// <summary>
    ///     Does the kept bind password go to the same directory? Same server and same fallback (host, port, LDAPS) and
    ///     same bind account; otherwise an empty password is refused.
    /// </summary>
    public static bool SameDirectoryDestination(string keptServer, string? keptBackup, string keptBindUser, DirectorySettingsRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return SameServer(keptServer, request.Server) && SameServer(keptBackup, request.BackupServer)
               && string.Equals((keptBindUser ?? "").Trim(), request.BindUser.Trim(), StringComparison.OrdinalIgnoreCase);

        static bool SameServer(string? a, string? b) =>
            string.IsNullOrWhiteSpace(a) && string.IsNullOrWhiteSpace(b)
            || ParseServer(a) is { } x && ParseServer(b) is { } y && string.Equals(x.Host, y.Host, StringComparison.OrdinalIgnoreCase) && x.Port == y.Port && x.Ldaps == y.Ldaps;
    }

    /// <summary>Issuer address: Entra ID (tenant), Google, otherwise the one entered (without the trailing slash).</summary>
    public static string? Authority(SignInProviderKind kind, string? tenant, string? issuer) => kind switch
    {
        SignInProviderKind.Entra => string.IsNullOrWhiteSpace(tenant) ? null : $"https://login.microsoftonline.com/{tenant.Trim()}/v2.0",
        SignInProviderKind.Google => "https://accounts.google.com",
        _ => string.IsNullOrWhiteSpace(issuer) ? null : issuer.Trim().TrimEnd('/')
    };

    public static string DefaultButtonName(SignInProviderKind kind) => kind switch
    {
        SignInProviderKind.Entra => "Microsoft",
        SignInProviderKind.Google => "Google",
        SignInProviderKind.Keycloak => "Keycloak",
        SignInProviderKind.Authentik => "Authentik",
        _ => ""
    };

    /// <summary>Requested scopes: "openid" always first, then those entered (profile and mail by default).</summary>
    public static string Scopes(string? scopes)
    {
        var wanted = (string.IsNullOrWhiteSpace(scopes) ? "openid profile email" : scopes).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return string.Join(' ', wanted.Where(s => s != "openid").Prepend("openid").Distinct(StringComparer.Ordinal));
    }

    /// <summary>Name of the groups claim: the one entered, otherwise "groups" (Google gives none).</summary>
    public static string? GroupsClaim(SignInProviderKind kind, string? claim) =>
        !string.IsNullOrWhiteSpace(claim) ? claim.Trim() : kind == SignInProviderKind.Google ? null : "groups";

    /// <summary>Name of the source as displayed ("Entra ID", "Directory" for Active Directory as for OpenLDAP, otherwise the button name).</summary>
    public static string SourceLabel(SignInProviderKind? kind, string? buttonName) => kind switch
    {
        null => Resources.Messages.SignIn_Source_Directory,
        SignInProviderKind.Entra => "Entra ID",
        _ => string.IsNullOrWhiteSpace(buttonName) ? kind.Value.ToString() : buttonName.Trim()
    };

    /// <summary>
    ///     Identifier of the person in wilco: for Entra ID, their object identifier ("oid"), as in Entra mode (the permissions
    ///     granted to them so far follow them); elsewhere "oidc:&lt;fournisseur&gt;:&lt;sub&gt;".
    /// </summary>
    public static string OpenIdPrincipal(SignInProviderKind kind, string providerId, string subject, string? objectId) =>
        kind == SignInProviderKind.Entra && !string.IsNullOrWhiteSpace(objectId) ? objectId.Trim().ToLowerInvariant() : $"{OpenIdPrefix}{providerId}:{subject}";

    /// <summary>Identifier of a person of the directory: "ldap:" and their object identifier (objectGUID, entryUUID), otherwise their DN.</summary>
    public static string DirectoryPrincipal(string? objectId, string dn) =>
        DirectoryPrefix + (string.IsNullOrWhiteSpace(objectId) ? dn.Trim().ToLowerInvariant() : objectId.Trim().ToLowerInvariant());

    /// <summary>
    ///     Key of a group: its object identifier for Entra ID (that of the Entra groups already linked), "ldap:&lt;dn&gt;" for the directory,
    ///     "oidc:&lt;fournisseur&gt;:&lt;nom&gt;" elsewhere (Keycloak: "/labo-dev" and "labo-dev" are the same group).
    /// </summary>
    public static string GroupKey(SignInProviderKind? kind, string providerId, string value)
    {
        var trimmed = value.Trim();
        return kind switch
        {
            null => DirectoryPrefix + trimmed.ToLowerInvariant(),
            // A group name (claim "sAMAccountName") has no prefix otherwise: "ldap:cn=…" would take the key of a directory group.
            SignInProviderKind.Entra when Guid.TryParse(trimmed, out _) => trimmed.ToLowerInvariant(),
            _ => $"{OpenIdPrefix}{providerId}:{trimmed.TrimStart('/')}"
        };
    }

    /// <summary>Readable name of a group as it arrives in the token (Keycloak: "/lab/dev" → "labo/dev").</summary>
    public static string GroupName(string value) => value.Trim().TrimStart('/');

    /// <summary>Source of a group key ("ldap", a provider); Entra ID has no prefix: null.</summary>
    public static string? SourceOfKey(string key)
    {
        if (key.StartsWith(DirectoryPrefix, StringComparison.Ordinal))
            return DirectorySource;
        if (key.StartsWith(OpenIdPrefix, StringComparison.Ordinal) && key.IndexOf(':', OpenIdPrefix.Length) is var at and > 0)
            return key[OpenIdPrefix.Length..at];
        return null;
    }

    /// <summary>
    ///     Directory server: "ldaps://host:636" (TLS from the start) or "ldap://host:389" (StartTLS, enforced). Without a scheme: LDAPS. Null if
    ///     the address is unreadable.
    /// </summary>
    public static DirectoryServer? ParseServer(string? value)
    {
        var text = (value ?? "").Trim();
        if (text.Length is 0 or > 300)
            return null;
        var ldaps = true;
        if (text.StartsWith("ldaps://", StringComparison.OrdinalIgnoreCase))
            text = text["ldaps://".Length..];
        else if (text.StartsWith("ldap://", StringComparison.OrdinalIgnoreCase))
            (text, ldaps) = (text["ldap://".Length..], false);
        else if (text.Contains("://", StringComparison.Ordinal))
            return null;

        text = text.TrimEnd('/');
        var port = ldaps ? 636 : 389;
        var colon = text.LastIndexOf(':');
        if (colon > 0 && !text.EndsWith(']'))
        {
            if (!int.TryParse(text[(colon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out port) || port is < 1 or > 65535)
                return null;
            text = text[..colon];
        }

        return HostRegex().IsMatch(text) ? new DirectoryServer(text, port, ldaps) : null;
    }

    /// <summary>Value placed in an LDAP filter, escaped (RFC 4515): "* ( ) \" and the null character cannot inject anything.</summary>
    public static string EscapeFilter(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (var c in value)
        {
            builder.Append(c switch
            {
                '\\' => @"\5c",
                '*' => @"\2a",
                '(' => @"\28",
                ')' => @"\29",
                '\0' => @"\00",
                _ => c.ToString()
            });
        }

        return builder.ToString();
    }

    /// <summary>
    ///     Login typed for the directory: "EXAMPLE\jdupont" or "jdupont@example.local" → "jdupont" when signing in with the
    ///     user name; the mail address stays whole.
    /// </summary>
    public static string NormalizeDirectoryLogin(string login, DirectoryLoginField with)
    {
        var text = login.Trim();
        if (with == DirectoryLoginField.Mail)
            return text;
        if (text.LastIndexOf('\\') is var slash and >= 0)
            text = text[(slash + 1)..];
        if (text.IndexOf('@', StringComparison.Ordinal) is var at and > 0)
            text = text[..at];
        return text;
    }

    /// <summary>Search filter of a person of the directory by their login, with the optional filter from Settings.</summary>
    public static string PersonFilter(DirectoryLoginField with, string login, string? extraFilter)
    {
        var value = EscapeFilter(NormalizeDirectoryLogin(login, with));
        var match = with == DirectoryLoginField.Mail ? $"(|(mail={value})(userPrincipalName={value}))" : $"(|(sAMAccountName={value})(uid={value}))";
        return $"(&{PersonClass}{match}{(string.IsNullOrWhiteSpace(extraFilter) ? "" : extraFilter.Trim())})";
    }

    /// <summary>
    ///     Account name carried by a typed login, to compare it with the local accounts: "DOMAIN\name", "name@domain", case, accents, compatibility
    ///     and invisible characters all come down to the same name (a directory finds the person under each of these forms). Empty if nothing is left.
    /// </summary>
    public static string LocalNameOf(string? login)
    {
        string text;
        try
        {
            text = (login ?? "").Normalize(NormalizationForm.FormKD);
        }
        catch (ArgumentException)
        {
            text = login!; // invalid Unicode: compared as is
        }

        text = string.Concat(text.Where(c => char.GetUnicodeCategory(c) is not (UnicodeCategory.Control or UnicodeCategory.Format
            or UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark))).Trim();
        text = text[(text.LastIndexOf('\\') + 1)..];
        if (text.IndexOf('@', StringComparison.Ordinal) is > 0 and var at)
            text = text[..at];
        return text.Trim().ToLowerInvariant();
    }

    /// <summary>
    ///     Identifier for the presence re-check: in "mail address" mode, the address kept at sign-in (the kept identifier is the user
    ///     name, which the filter by address would never find); null without an address: unknown, the person is kept.
    /// </summary>
    public static string? PresenceLogin(DirectoryLoginField with, string login, string? email) =>
        with == DirectoryLoginField.Mail ? TextRules.NullIfBlank(email) : login;

    /// <summary>Disabled Active Directory account: ACCOUNTDISABLE bit (2) of userAccountControl.</summary>
    public static bool AccountDisabled(string? userAccountControl) =>
        long.TryParse(userAccountControl, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var flags) && (flags & 2) != 0;

    /// <summary>People of the directory (Active Directory, OpenLDAP).</summary>
    public const string PersonClass = "(|(&(objectCategory=person)(objectClass=user))(objectClass=inetOrgPerson))";

    /// <summary>Groups of the directory (Active Directory, OpenLDAP).</summary>
    public const string GroupClass = "(|(objectClass=group)(objectClass=groupOfNames)(objectClass=groupOfUniqueNames)(objectClass=posixGroup))";

    /// <summary>Groups whose name starts with <paramref name="text" />.</summary>
    public static string GroupSearchFilter(string text) => $"(&{GroupClass}(cn={EscapeFilter(text.Trim())}*))";

    /// <summary>Groups that contain the person (direct member, in all forms of membership).</summary>
    public static string MemberGroupsFilter(string dn, string? uid) =>
        $"(&{GroupClass}(|(member={EscapeFilter(dn)})(uniqueMember={EscapeFilter(dn)}){(string.IsNullOrWhiteSpace(uid) ? "" : $"(memberUid={EscapeFilter(uid)})")}))";

    /// <summary>Domain name taken from the search base: "DC=example,DC=local" → "example.local"; otherwise the base as is.</summary>
    public static string DomainOf(string? baseDn)
    {
        var parts = SplitDn(baseDn ?? "").Where(p => p.StartsWith("DC=", StringComparison.OrdinalIgnoreCase)).Select(p => p[3..]).ToList();
        return parts.Count > 0 ? string.Join('.', parts) : (baseDn ?? "").Trim();
    }

    /// <summary>First element of a DN ("CN=Support,OU=Groupes,DC=…" → "Support"), without the escapes.</summary>
    public static string CommonName(string dn)
    {
        var parts = SplitDn(dn);
        var first = parts.Count > 0 ? parts[0] : dn;
        var equal = first.IndexOf('=', StringComparison.Ordinal);
        var value = equal >= 0 ? first[(equal + 1)..] : first;
        return EscapedRegex().Replace(value, m => m.Groups[1].Value).Trim();
    }

    /// <summary>Elements of a DN, an escaped comma ("\,") not splitting.</summary>
    public static IReadOnlyList<string> SplitDn(string dn)
    {
        var parts = new List<string>();
        var current = new StringBuilder();
        for (var i = 0; i < dn.Length; i++)
        {
            if (dn[i] == '\\' && i + 1 < dn.Length)
            {
                current.Append(dn[i]).Append(dn[i + 1]);
                i++;
            }
            else if (dn[i] == ',')
            {
                parts.Add(current.ToString().Trim());
                current.Clear();
            }
            else
                current.Append(dn[i]);
        }

        if (current.Length > 0)
            parts.Add(current.ToString().Trim());
        return parts.Where(p => p.Length > 0).ToList();
    }

    /// <summary>Readable Active Directory object identifier (objectGUID, 16 bytes), in GUID format; null if it is not one.</summary>
    public static string? ObjectGuid(byte[]? bytes) => bytes is { Length: 16 } ? new Guid(bytes).ToString() : null;

    /// <summary>
    ///     Entra ID secret: "expired" from the day after the entered date, "soon" at <paramref name="warnDays" /> days or less from the date
    ///     (the day itself included), otherwise "valid"; without a date, "unknown".
    /// </summary>
    public static SecretExpiryState SecretExpiry(DateOnly? expiresOn, DateOnly today, int warnDays) => expiresOn switch
    {
        null => SecretExpiryState.Unknown,
        { } on when on < today => SecretExpiryState.Expired,
        { } on when on.DayNumber - today.DayNumber <= Math.Max(0, warnDays) => SecretExpiryState.Soon,
        _ => SecretExpiryState.Valid
    };

    /// <summary>Days left before the expiry date (negative: expired since).</summary>
    public static int SecretDaysLeft(DateOnly expiresOn, DateOnly today) => expiresOn.DayNumber - today.DayNumber;

    /// <summary>Entra ID error code ("AADSTS7000215") taken from an error message, otherwise null.</summary>
    public static string? EntraErrorCode(string? text) => text is null ? null : AadstsRegex().Match(text) is { Success: true } m ? m.Value : null;

    /// <summary>
    ///     The provider gives no token to an application: its secret is only verified at the first sign-in. A 401 is a wrong secret, except the one of
    ///     Keycloak for a client without a service account: it answers so once the secret is accepted.
    /// </summary>
    public static bool SecretSeenAtSignIn(string error, string? description, bool isUnauthorized) =>
        error is "unauthorized_client" or "unsupported_grant_type" or "invalid_scope" or "invalid_grant" or "access_denied" or "no_token"
        && (!isUnauthorized || (error == "unauthorized_client" && description == "Client not enabled to retrieve service account"));

    [GeneratedRegex(@"^(\[[0-9A-Fa-f:]+\]|[A-Za-z0-9]([A-Za-z0-9\-\.]*[A-Za-z0-9])?)\z")]
    private static partial Regex HostRegex();

    [GeneratedRegex(@"\\(.)")]
    private static partial Regex EscapedRegex();

    [GeneratedRegex(@"AADSTS\d+")]
    private static partial Regex AadstsRegex();
}
