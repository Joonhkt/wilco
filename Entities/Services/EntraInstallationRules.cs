using System.Text.RegularExpressions;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Tag of the installation for "Connect to Entra ID" (optional tag, chosen by
///     the administrator): empty, the Azure application is that of the common tag (the production installation keeps its own); set, each
///     installation has its own application. Also: redirect addresses of another wilco installation on the application. Shared by
///     the interface and the API (the API revalidates).
/// </summary>
public static partial class EntraInstallationRules
{
    /// <summary>Common tag set on the created application: it is how wilco finds it again (never by its name).</summary>
    public const string CommonTag = "WilcoTeamSignIn";

    /// <summary>Maximum length of the installation tag.</summary>
    public const int MaxLength = 20;

    /// <summary>Redirect paths set by wilco (sign-in and Entra mode of the server): what lets another installation be recognized.</summary>
    private static readonly string[] _ReturnPaths = [SignInRules.ReturnPath, SignInRules.LegacyReturnPath, "/signin-oidc", "/signout-callback-oidc"];

    /// <summary>Entered tag, lowercase and without surrounding spaces; null if empty.</summary>
    public static string? Normalize(string? input) => string.IsNullOrWhiteSpace(input) ? null : input.Trim().ToLowerInvariant();

    /// <summary>Input error (null: good, or empty): letters, digits and hyphens, 20 characters at most, no hyphen at the edge.</summary>
    public static string? Error(string? input) =>
        Normalize(input) is not { } tag || TagPattern().IsMatch(tag) ? null : string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Error_EntraApp_Tag, MaxLength);

    /// <summary>Tag set on the Azure application: the common one without a tag, otherwise "WilcoTeamSignIn-&lt;tag&gt;".</summary>
    public static string AppTag(string? installationTag) => Normalize(installationTag) is { } tag ? CommonTag + "-" + tag : CommonTag;

    /// <summary>
    ///     Is the application read that of this installation? It carries exactly the wanted tag; without a tag read, only
    ///     the common tag keeps it (application from before the tags, the production installation loses nothing).
    /// </summary>
    public static bool KeepsApplication(IReadOnlyList<string>? tags, string wanted) =>
        tags is null || tags.Count == 0 ? string.Equals(wanted, CommonTag, StringComparison.Ordinal) : tags.Contains(wanted, StringComparer.Ordinal);

    /// <summary>Tag proposed from the public address: the first word of the host ("labo-wilco.example.org" → "labo-wilco").</summary>
    public static string? Suggest(string? publicAddress)
    {
        if (!Uri.TryCreate(publicAddress?.Trim(), UriKind.Absolute, out var uri) || uri.Host.Length == 0)
            return null;
        var word = uri.HostNameType == UriHostNameType.Dns ? uri.Host.Split('.')[0] : uri.Host.Replace('.', '-').Replace(':', '-');
        var tag = NotAllowed().Replace(word.ToLowerInvariant(), "-").Trim('-');
        tag = tag.Length > MaxLength ? tag[..MaxLength].TrimEnd('-') : tag;
        return tag.Length == 0 || Error(tag) is not null ? null : tag;
    }

    /// <summary>Root of a wilco installation read in a redirect address (without the redirect path); null: not a wilco address.</summary>
    public static string? InstallationRoot(string? redirectUri)
    {
        if (!Uri.TryCreate(redirectUri?.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            return null;
        var full = uri.GetLeftPart(UriPartial.Path).TrimEnd('/');
        var path = _ReturnPaths.FirstOrDefault(p => full.EndsWith(p, StringComparison.OrdinalIgnoreCase));
        return path is null ? null : full[..^path.Length];
    }

    /// <summary>Root of this installation from its public address (null: unusable address).</summary>
    public static string? OwnRoot(string? publicAddress) =>
        Uri.TryCreate(publicAddress?.Trim(), UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" ? uri.GetLeftPart(UriPartial.Path).TrimEnd('/') : null;

    /// <summary>
    ///     Other wilco installations registered on the application (roots, in order, without duplicate): a wilco redirect address
    ///     on another public address than ours. An address added by hand (other path) is not one. Empty without a public address.
    /// </summary>
    public static IReadOnlyList<string> OtherInstallations(IReadOnlyList<string>? registered, string? publicAddress)
    {
        if (OwnRoot(publicAddress) is not { } own)
            return [];
        var roots = new List<string>();
        foreach (var root in (registered ?? []).Select(InstallationRoot).OfType<string>())
            if (!string.Equals(root, own, StringComparison.OrdinalIgnoreCase) && !roots.Contains(root, StringComparer.OrdinalIgnoreCase))
                roots.Add(root);
        return roots;
    }

    /// <summary>"Replace": the wilco redirect addresses of these installations removed, all others kept in their order.</summary>
    public static IReadOnlyList<string> WithoutInstallations(IReadOnlyList<string> registered, IReadOnlyCollection<string> roots)
    {
        ArgumentNullException.ThrowIfNull(registered);
        ArgumentNullException.ThrowIfNull(roots);
        return [.. registered.Where(a => InstallationRoot(a) is not { } root || !roots.Contains(root, StringComparer.OrdinalIgnoreCase))];
    }

    /// <summary>Confirmation of "Replace": the address of the other installation typed again (case and trailing "/" indifferent).</summary>
    public static bool ConfirmsRoot(string? typed, string root) =>
        !string.IsNullOrWhiteSpace(typed) && string.Equals(typed.Trim().TrimEnd('/'), root.TrimEnd('/'), StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex("^[a-z0-9](?:[a-z0-9-]{0,18}[a-z0-9])?$", RegexOptions.CultureInvariant)]
    private static partial Regex TagPattern();

    [GeneratedRegex("[^a-z0-9-]+", RegexOptions.CultureInvariant)]
    private static partial Regex NotAllowed();
}
