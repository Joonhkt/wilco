using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Settings;
using Entities.Validation;

namespace Entities.Services;

/// <summary>What the database already contains: enough to tell whether it is installed (<see cref="FirstLaunchRules.IsInstalled" />).</summary>
/// <param name="Done">First launch already completed (marker kept in the database).</param>
/// <param name="Accounts">Local accounts (break-glass accounts included).</param>
/// <param name="People">People who came through OpenID or the directory.</param>
/// <param name="Assignments">Granted roles.</param>
/// <param name="Endpoints">Datacenters and PBS servers.</param>
public sealed record InstallationFacts(bool Done, int Accounts, int People, int Assignments, int Endpoints);

/// <summary>
///     Pure core of the first launch (empty database): install code written to the logs (alphabet without ambiguous letters, tolerant
///     input), database already installed, and checking of each step of the first-install wizard (brand, sign-in, first account, address
///     and HTTPS, connectors).
/// </summary>
/// <remarks>
///     The lifetime and number of attempts of the code are constants, not settings: before the first launch, nobody can open Settings, and
///     afterwards the wizard never comes back.
/// </remarks>
public static partial class FirstLaunchRules
{
    /// <summary>Crockford alphabet: digits and letters, without I, L, O or U.</summary>
    public const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

    /// <summary>Characters of the code (40 bits).</summary>
    public const int CodeLength = 8;

    /// <summary>Wrong attempts allowed on a single code; beyond that, it is replaced by a new one.</summary>
    public const int MaxAttempts = 5;

    /// <summary>Lifetime of a code; once expired, it is replaced by a new one.</summary>
    public static readonly TimeSpan CodeLifetime = TimeSpan.FromHours(1);

    /// <summary>New code; <paramref name="pick" /> draws an integer from 0 (inclusive) to n (exclusive), from cryptographic randomness.</summary>
    public static string NewCode(Func<int, int> pick)
    {
        ArgumentNullException.ThrowIfNull(pick);
        var chars = new char[CodeLength];
        for (var i = 0; i < chars.Length; i++)
            chars[i] = Alphabet[pick(Alphabet.Length)];
        return new string(chars);
    }

    /// <summary>Code as written in the logs: "7KQ2-M9XA".</summary>
    public static string Display(string code) =>
        code.Length == CodeLength ? string.Concat(code.AsSpan(0, CodeLength / 2), "-", code.AsSpan(CodeLength / 2)) : code;

    /// <summary>
    ///     Typed code, brought back to the shape of the code (uppercase, no space or dash, O read as 0, I and L read as 1), or null if it
    ///     cannot be one (length, character outside the alphabet).
    /// </summary>
    public static string? Normalize(string? input)
    {
        if (string.IsNullOrWhiteSpace(input) || input.Length > CodeLength * 3)
            return null;
        var code = new StringBuilder(CodeLength);
        foreach (var c in input.ToUpperInvariant())
        {
            if (c is ' ' or '-' or '_' or '\t' or '.')
                continue;
            var read = c switch { 'O' => '0', 'I' or 'L' => '1', _ => c };
            if (!Alphabet.Contains(read, StringComparison.Ordinal))
                return null;
            code.Append(read);
        }

        return code.Length == CodeLength ? code.ToString() : null;
    }

    /// <summary>
    ///     Installed database: first launch completed, or a database predating the wizard that already has an account, a person, a granted role
    ///     or a datacenter. The wizard never opens on such a database.
    /// </summary>
    public static bool IsInstalled(InstallationFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        return facts.Done || facts.Accounts > 0 || facts.People > 0 || facts.Assignments > 0 || facts.Endpoints > 0;
    }

    /// <summary>Next step, or the same one on the last.</summary>
    public static InstallationStep Next(InstallationStep step) => step == InstallationStep.Summary ? step : step + 1;

    /// <summary>Previous step, or the same one on the code.</summary>
    public static InstallationStep Previous(InstallationStep step) => step == InstallationStep.Code ? step : step - 1;

    /// <summary>Number of a step after the code (Brand 1 … Summary 6); 0 for the code.</summary>
    public static int Number(InstallationStep step) => (int)step;

    /// <summary>Number of steps after the code.</summary>
    public static int StepCount => (int)InstallationStep.Summary;

    /// <summary>"Brand" step: the application name, required.</summary>
    public static string? NameError(string? name) =>
        string.IsNullOrWhiteSpace(name) ? Messages.FirstLaunch_NameRequired
        : AppIdentity.IsValid(name) ? null
        : string.Format(CultureInfo.CurrentCulture, Messages.FirstLaunch_NameInvalid, AppIdentity.MaxLength);

    /// <summary>"Brand" step: known default language.</summary>
    public static string? LanguageError(string? language) => Languages.Normalize(language) is null ? Messages.FirstLaunch_Language : null;

    /// <summary>"Brand" step: theme identifier (empty: base theme); the API checks that it exists.</summary>
    public static string? SkinError(string? skin) =>
        string.IsNullOrEmpty(skin) || SkinIdRegex().IsMatch(skin) ? null : Messages.FirstLaunch_Skin;

    /// <summary>"Connection" step: the setting of the chosen method (none with local accounts).</summary>
    public static string? SignInError(FirstLaunchSignIn method, SignInProviderRequest? provider, DirectorySettingsRequest? directory) => method switch
    {
        FirstLaunchSignIn.Local => null,
        FirstLaunchSignIn.Entra => provider is null || provider.Kind != SignInProviderKind.Entra ? Messages.FirstLaunch_SignInMissing : SignInValidator.Provider(provider, false),
        FirstLaunchSignIn.OpenId => provider is null || provider.Kind == SignInProviderKind.Entra ? Messages.FirstLaunch_SignInMissing : SignInValidator.Provider(provider, false),
        FirstLaunchSignIn.Directory => directory is null ? Messages.FirstLaunch_SignInMissing : SignInValidator.Directory(directory, false),
        _ => Messages.FirstLaunch_SignInMethod
    };

    /// <summary>"First account" step: valid login, password matching the policy, typed twice identically.</summary>
    public static (string? Login, string? Password, string? Confirm) AccountErrors(string? login, string? password, string? confirm) =>
    (
        RightsValidator.Login(login?.Trim()),
        PasswordPolicy.Validate(password, login?.Trim()),
        string.Equals(password, confirm, StringComparison.Ordinal) ? null : Messages.FirstLaunch_PasswordConfirm
    );

    /// <summary>
    ///     Address first suggested at the "Address" step: the one the browser opened, always in https (HTTP port 8080 redirects to 8443),
    ///     without a path. Null if the host is empty or unreadable.
    /// </summary>
    public static string? SuggestAddress(string? host)
    {
        if (string.IsNullOrWhiteSpace(host) || !Uri.TryCreate("https://" + host.Trim(), UriKind.Absolute, out var uri) || uri.Host.Length == 0)
            return null;
        var port = uri.Port == TlsPlan.HttpPort ? TlsPlan.HttpsPort : uri.Port;
        return port == 443 ? $"https://{uri.Host}" : $"https://{uri.Host}:{port}";
    }

    /// <summary>"Address" step: required public address (full https, no path).</summary>
    public static string? AddressError(string? address) =>
        string.IsNullOrWhiteSpace(address) ? Messages.FirstLaunch_AddressRequired : PublicAddressRules.Error(address);

    /// <summary>"Address" step: known HTTPS mode.</summary>
    public static string? HttpsModeError(string? mode) =>
        mode is InstallationSettings.HttpsAuto or InstallationSettings.HttpsFile or InstallationSettings.HttpsOff ? null : Messages.FirstLaunch_HttpsMode;

    /// <summary>Names of the wilco certificate: host names or IP addresses separated by commas (30 at most); empty: the host of the address.</summary>
    public static string? HttpsNamesError(string? names)
    {
        var all = (names ?? "").Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return all.Length <= 30 && (names ?? "").Length <= 500 && all.All(n => Uri.CheckHostName(n.Trim('[', ']')) != UriHostNameType.Unknown)
            ? null
            : Messages.FirstLaunch_HttpsNames;
    }

    /// <summary>Proxies in front of the interface: one address or network per entry; required when a proxy terminates HTTPS.</summary>
    public static string? ProxiesError(string? mode, string? proxies)
    {
        if (TrustedProxies.Error(proxies) is { } wrong)
            return string.Format(CultureInfo.CurrentCulture, Messages.Error_Setting_ProxyList, Text.T(SecuritySettings.WebTrustedProxies.Label), wrong);
        // Same bound as the setting written afterwards: refused here rather than on save.
        if (SettingRules.Validate(SecuritySettings.WebTrustedProxies, proxies?.Trim()) is { } refused)
            return refused;
        return mode == InstallationSettings.HttpsOff && string.IsNullOrWhiteSpace(proxies) ? Messages.FirstLaunch_ProxiesRequired : null;
    }

    /// <summary>Tunnel address that connectors of other sites reach, derived from the application address; empty if it is unreadable.</summary>
    public static string TunnelAddressFor(string? address) =>
        Uri.TryCreate(address?.Trim(), UriKind.Absolute, out var uri) && uri.Host.Length > 0 ? $"wss://{uri.Host}:{TunnelPort}/tunnel" : "";

    /// <summary>Listening port of the tunnel of the remote connectors.</summary>
    public const int TunnelPort = 7424;

    /// <summary>"Connectors" step: with connectors of other sites, a tunnel address in wss://.</summary>
    public static string? ConnectorsError(bool remote, string? tunnelAddress) =>
        !remote || (Uri.TryCreate(tunnelAddress?.Trim(), UriKind.Absolute, out var uri) && uri.Scheme == "wss" && uri.Host.Length > 0 && tunnelAddress!.Length <= 300
                    && uri.Query.Length == 0 && uri.Fragment.Length == 0 && uri.UserInfo.Length == 0)
            ? null
            : Messages.FirstLaunch_TunnelAddress;

    /// <summary>
    ///     The whole request (the API validates again what the interface checked step by step): first error, or null. The local break-glass
    ///     account is always required, whatever the sign-in method.
    /// </summary>
    public static string? RequestError(FirstLaunchRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var account = AccountErrors(request.Login, request.Password, request.Password);
        return NameError(request.Name)
               ?? LanguageError(request.Language)
               ?? SkinError(request.Skin)
               ?? SignInError(request.SignIn, request.Provider, request.Directory)
               ?? account.Login ?? account.Password
               ?? AddressError(request.PublicAddress)
               ?? HttpsModeError(request.HttpsMode)
               ?? HttpsNamesError(request.HttpsNames)
               ?? ProxiesError(request.HttpsMode, request.TrustedProxies)
               ?? ConnectorsError(request.RemoteConnectors, request.TunnelAddress);
    }

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{0,39}$")]
    private static partial Regex SkinIdRegex();
}
