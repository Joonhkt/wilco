using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Entities.Validation;

/// <summary>Sign-in methods (Settings › Security): shared by the assistant and the API, which always revalidates.</summary>
public static partial class SignInValidator
{
    /// <summary>
    ///     OpenID provider: button name, tenant (Entra ID) or https issuer, client identifier, secret (mandatory when
    ///     adding, <paramref name="hasSecret" />: a secret is already saved), scopes and groups claim.
    /// </summary>
    public static string? Provider(SignInProviderRequest request, bool hasSecret)
    {
        if (request.ButtonName.Trim() is not { Length: >= 1 and <= 40 })
            return Messages.Connexion_Validation_ButtonName;
        if (request.Kind == SignInProviderKind.Entra && !TenantRegex().IsMatch(request.Tenant?.Trim() ?? ""))
            return Messages.Connexion_Validation_Tenant;
        if (request.Kind is not (SignInProviderKind.Entra or SignInProviderKind.Google) && Issuer(request.Issuer) is { } issuerError)
            return issuerError;
        if (!ClientRegex().IsMatch(request.ClientId.Trim()))
            return Messages.Connexion_Validation_ClientId;
        if (string.IsNullOrWhiteSpace(request.Secret) && !hasSecret)
            return Messages.Connexion_Validation_SecretRequired;
        if (request.Secret is { Length: > 500 })
            return Messages.Connexion_Validation_SecretTooLong;
        if (request.SecretExpiresOn is { } expires && (expires.Year < 2000 || expires.Year > 2100))
            return Messages.Connexion_Validation_SecretExpiry;
        if (!string.IsNullOrWhiteSpace(request.Scopes) && !ScopesRegex().IsMatch(request.Scopes.Trim()))
            return Messages.Connexion_Validation_Scopes;
        if (!string.IsNullOrWhiteSpace(request.GroupsClaim) && !ClaimRegex().IsMatch(request.GroupsClaim.Trim()))
            return Messages.Connexion_Validation_GroupsClaim;
        return null;
    }

    /// <summary>Issuer address: https (http only on the machine itself, for a test), without query or fragment.</summary>
    public static string? Issuer(string? issuer)
    {
        if (!Uri.TryCreate(issuer?.Trim(), UriKind.Absolute, out var uri) || issuer!.Trim().Length > 300 || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
            return Messages.Connexion_Validation_Issuer;
        return uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback) ? null : Messages.Connexion_Validation_IssuerHttps;
    }

    /// <summary>
    ///     Directory: server (and fallback) in LDAPS or StartTLS, read account, password (mandatory at the first setup), search
    ///     base, optional filter in parentheses.
    /// </summary>
    public static string? Directory(DirectorySettingsRequest request, bool hasPassword)
    {
        if (SignInRules.ParseServer(request.Server) is null)
            return Messages.Connexion_Validation_Server;
        if (!string.IsNullOrWhiteSpace(request.BackupServer) && SignInRules.ParseServer(request.BackupServer) is null)
            return Messages.Connexion_Validation_BackupServer;
        if (request.BindUser.Trim() is not { Length: >= 1 and <= 200 })
            return Messages.Connexion_Validation_BindUser;
        if (string.IsNullOrEmpty(request.Password) && !hasPassword)
            return Messages.Connexion_Validation_PasswordRequired;
        if (request.Password is { Length: > 256 })
            return Messages.Connexion_Validation_PasswordTooLong;
        if (request.BaseDn.Trim() is not { Length: >= 3 and <= 300 } baseDn || !baseDn.Contains('=', StringComparison.Ordinal))
            return Messages.Connexion_Validation_BaseDn;
        if (!string.IsNullOrWhiteSpace(request.UserFilter) && !IsFilter(request.UserFilter.Trim()))
            return Messages.Connexion_Validation_Filter;
        return null;
    }

    /// <summary>Identifier typed in "Test an account": an e-mail address or a directory username.</summary>
    public static string? PreviewLogin(string? login) =>
        (login ?? "").Trim() is { Length: >= 2 and <= 200 } text && !text.Any(char.IsControl) ? null : Messages.Connexion_Validation_PreviewLogin;

    /// <summary>LDAP filter in parentheses, balanced parentheses, 500 characters at most.</summary>
    private static bool IsFilter(string filter)
    {
        if (filter.Length > 500 || !filter.StartsWith('(') || !filter.EndsWith(')'))
            return false;
        var depth = 0;
        for (var i = 0; i < filter.Length; i++)
        {
            if (filter[i] == '\\')
            {
                i++;
                continue;
            }

            depth += filter[i] switch { '(' => 1, ')' => -1, _ => 0 };
            if (depth < 0 || (depth == 0 && i < filter.Length - 1))
                return false;
        }

        return depth == 0;
    }

    [GeneratedRegex(@"^([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}|[A-Za-z0-9]([A-Za-z0-9\-]*[A-Za-z0-9])?(\.[A-Za-z0-9]([A-Za-z0-9\-]*[A-Za-z0-9])?)+)\z")]
    private static partial Regex TenantRegex();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9_.:@/\-]{0,199}\z")]
    private static partial Regex ClientRegex();

    [GeneratedRegex(@"^[A-Za-z0-9_.:/\-]+( [A-Za-z0-9_.:/\-]+)*\z")]
    private static partial Regex ScopesRegex();

    [GeneratedRegex(@"^[A-Za-z0-9_.:/\-]{1,100}\z")]
    private static partial Regex ClaimRegex();
}
