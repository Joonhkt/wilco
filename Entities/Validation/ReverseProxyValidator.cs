using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Entities.Validation;

/// <summary>
///     Proxy of the Reverse proxy page (Integrations), shared by the UI and the API (which always revalidates). Traefik: URL of its API,
///     optional account; HAProxy: SSH host, read-only account, file read. A saved password only goes to the saved address and
///     account: changing them requires typing it again.
/// </summary>
public static partial class ReverseProxyValidator
{
    public const int NameMax = FieldLimits.NameMax;
    public const int AddressMax = FieldLimits.AddressMax;
    public const int UsernameMax = FieldLimits.UsernameMax;
    public const int SecretMax = FieldLimits.SecretMax;
    public const int PathMax = 200;
    public const int NoteMax = 64;

    [GeneratedRegex("^/[A-Za-z0-9._/-]+\\z")]
    private static partial Regex ConfigPath();

    public static string? Validate(ReverseProxyRequest request, ReverseProxyDto? saved)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Name))
            return Messages.Validation_Proxy_Name;
        // Limit of the too-long field in the message (name and note: 64, address: 200…).
        if ((TooLong(request.Name.Trim().Length, NameMax) ?? TooLong(request.Note?.Trim().Length ?? 0, NoteMax) ?? TooLong(request.Secret?.Length ?? 0, SecretMax)
            ?? TooLong(request.Username?.Trim().Length ?? 0, UsernameMax) ?? TooLong(request.Address.Trim().Length, AddressMax)) is { } tooLong)
            return tooLong;
        if (HiddenCharacters.NameError(request.Name) is { } hidden)
            return hidden;
        if (!Enum.IsDefined(request.Kind))
            return Messages.Validation_Proxy_Kind;
        if (string.IsNullOrWhiteSpace(request.Address))
            return Messages.Validation_Proxy_Address;
        return request.Kind == ReverseProxyKind.Traefik ? Traefik(request, saved) : HaProxy(request);
    }

    private static string? TooLong(int length, int max) =>
        length > max ? string.Format(CultureInfo.CurrentCulture, Messages.Validation_Network_TooLong, max) : null;

    private static string? Traefik(ReverseProxyRequest request, ReverseProxyDto? saved)
    {
        if (!Uri.TryCreate(request.Address.Trim(), UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
                                                                               || uri.Host.Length == 0)
            return Messages.Validation_Proxy_Url;
        // The reading appends "/api/http/…" to the address: a query or an anchor would break it, and a password in the address would stay readable.
        if (uri.Query.Length > 0 || uri.Fragment.Length > 0 || uri.UserInfo.Length > 0)
            return Messages.Validation_Proxy_Url;
        // Same refusal as for a webhook: the API reads neither its own loopback nor a metadata service.
        if (OutboundAddressRules.IsForbiddenHost(uri.Host))
            return Messages.Validation_Webhook_Forbidden;
        if (string.IsNullOrWhiteSpace(request.Username))
            return null;
        if (string.IsNullOrEmpty(request.Secret) && saved is not { HasSecret: true })
            return Messages.Validation_Proxy_Password;
        return string.IsNullOrEmpty(request.Secret) && saved is not null && !KeepsDestination(saved, request) ? Messages.Validation_Network_SecretNewDestination : null;
    }

    private static string? HaProxy(ReverseProxyRequest request)
    {
        if (request.Address.Contains("://", StringComparison.Ordinal) || request.Address.Trim().Contains(' ', StringComparison.Ordinal))
            return Messages.Validation_Proxy_Host;
        if (OutboundAddressRules.IsForbiddenHost(request.Address))
            return Messages.Validation_Webhook_Forbidden;
        if (string.IsNullOrWhiteSpace(request.Username) || !RegexPatterns.SshUser().IsMatch(request.Username.Trim()))
            return Messages.Validation_Proxy_SshUser;
        if (request.Port is not (null or (>= 1 and <= 65535)))
            return Messages.Validation_Proxy_Port;
        return IsHaproxyConfigPath(request.ConfigPath) ? null : Messages.Validation_Proxy_ConfigPath;
    }

    /// <summary>Folder of the HAProxy files that wilco reads (read permission set as root) and writes (sudo rules).</summary>
    public const string HaproxyDirectory = "/etc/haproxy/";

    /// <summary>Folder of the Traefik static configuration (read as root through the sudo rules of the write account).</summary>
    public const string TraefikDirectory = "/etc/traefik/";

    /// <summary>
    ///     HAProxy file of a proxy: a ".cfg" file under <see cref="HaproxyDirectory" /> (<see cref="IsConfigPath" />, without "//");
    ///     never another system file: root sets on it the read permission of the read account and the sudo rules of the writing.
    /// </summary>
    public static bool IsHaproxyConfigPath(string? path) => IsUnder(path, HaproxyDirectory, ".cfg");

    /// <summary>
    ///     Traefik static configuration: a ".yml" or ".yaml" file under <see cref="TraefikDirectory" /> (wilco only reads its folder
    ///     in YAML; a TOML is prepared by hand).
    /// </summary>
    public static bool IsTraefikStaticConfigPath(string? path) => IsUnder(path, TraefikDirectory, ".yml") || IsUnder(path, TraefikDirectory, ".yaml");

    /// <summary>
    ///     Folder of the Traefik files (providers.file.directory, read on the server) where root writes through the sudo rules: safe path
    ///     (<see cref="IsConfigPath" />), <c>/etc/traefik</c> or one of its subfolders, without "//" or a "." segment; never another
    ///     system folder (/etc/cron.d, /etc/logrotate.d, /opt/…).
    /// </summary>
    public static bool IsTraefikFilesDirectory(string? directory)
    {
        if (!IsConfigPath(directory))
            return false;
        var d = directory!.Trim().TrimEnd('/');
        return !d.Contains("//", StringComparison.Ordinal) && !d.Split('/').Skip(1).Any(part => part is "" or ".")
               && (d == TraefikDirectory.TrimEnd('/') || d.StartsWith(TraefikDirectory, StringComparison.Ordinal));
    }

    private static bool IsUnder(string? path, string directory, string extension)
    {
        if (!IsConfigPath(path))
            return false;
        var p = path!.Trim();
        return p.StartsWith(directory, StringComparison.Ordinal) && p.EndsWith(extension, StringComparison.Ordinal) && !p.Contains("//", StringComparison.Ordinal)
               && p.Length > directory.Length + extension.Length && !p.EndsWith("/" + extension, StringComparison.Ordinal);
    }

    /// <summary>Absolute path of the HAProxy file: letters, digits, ". _ / -", without "..", 200 characters at most.</summary>
    public static bool IsConfigPath(string? path) =>
        !string.IsNullOrWhiteSpace(path) && path.Trim().Length <= PathMax && ConfigPath().IsMatch(path.Trim()) && !path.Contains("..", StringComparison.Ordinal);

    /// <summary>
    ///     Read command sent to the HAProxy host: <c>cat -- '&lt;chemin&gt;'</c>, path revalidated and quoted; null if invalid (otherwise
    ///     a path imported without validation, "/x;…", would run another command).
    /// </summary>
    public static string? ReadCommand(string? path) =>
        IsConfigPath(path) ? $"cat -- '{path!.Trim()}'" : null;

    /// <summary>Does the input keep the destination of the saved password (type, address, account, certificate verification)?</summary>
    public static bool KeepsDestination(ReverseProxyDto saved, ReverseProxyRequest request)
    {
        ArgumentNullException.ThrowIfNull(saved);
        ArgumentNullException.ThrowIfNull(request);
        return saved.Kind == request.Kind && saved.SkipTlsVerification == request.SkipTlsVerification
                                          && string.Equals(saved.Address.Trim().TrimEnd('/'), request.Address.Trim().TrimEnd('/'), StringComparison.OrdinalIgnoreCase)
                                          && string.Equals(saved.Username ?? "", request.Username?.Trim() ?? "", StringComparison.Ordinal);
    }
}
