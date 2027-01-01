using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Entities.Models;
using Entities.Services;
using Entities.Settings;

namespace Wilco.Services.Auth;

/// <summary>
///     What the wizard keeps server-side between two screens: uploaded files (theme, presets, certificate) and typed secrets (password,
///     provider secret, directory password). The page only sends back random markers: never a secret in the HTML
///     or in a hidden field. In memory, two hours at most (the lifetime of the installation code, doubled), emptied on "Finish".
/// </summary>
internal sealed class InstallationUploads(TimeProvider time)
{
    private static readonly TimeSpan _Lifetime = TimeSpan.FromHours(2);
    private const int MaxEntries = 64;
    private const long MaxTotalBytes = 48L * 1024 * 1024;

    private readonly ConcurrentDictionary<string, (byte[] Data, DateTimeOffset Expires)> _Items = new(StringComparer.Ordinal);

    /// <summary>Keeps the bytes and returns their marker; null if the store is full (a wizard never asks for that much).</summary>
    public string? Put(byte[] data)
    {
        Purge();
        if (_Items.Count >= MaxEntries || _Items.Values.Sum(v => (long)v.Data.Length) + data.Length > MaxTotalBytes)
            return null;
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        _Items[token] = (data, time.GetUtcNow() + _Lifetime);
        return token;
    }

    /// <summary>A text secret: same thing, in UTF-8.</summary>
    public string? PutText(string text) => Put(Encoding.UTF8.GetBytes(text));

    public byte[]? Get(string? token)
    {
        Purge();
        return token is { Length: > 0 } && _Items.TryGetValue(token, out var item) ? item.Data : null;
    }

    public string? GetText(string? token) => Get(token) is { } data ? Encoding.UTF8.GetString(data) : null;

    public void Remove(string? token)
    {
        if (token is { Length: > 0 })
            _Items.TryRemove(token, out _);
    }

    private void Purge()
    {
        var now = time.GetUtcNow();
        foreach (var (token, item) in _Items)
            if (item.Expires <= now)
                _Items.TryRemove(token, out _);
    }
}

/// <summary>What the wizard has entered so far (secrets and files by marker), the errors of the displayed screen and the connection test.</summary>
public sealed record FirstLaunchForm
{
    /// <summary>Fields entered (visible) on a screen: the others, with the file and secret markers, follow as hidden fields.</summary>
    internal static IReadOnlySet<string> Edited(InstallationStep step) => step switch
    {
        InstallationStep.Code => new HashSet<string> { "code" },
        InstallationStep.Brand => new HashSet<string> { "name", "language", "skin" },
        InstallationStep.SignIn => new HashSet<string>
        {
            "signIn", "buttonName", "tenant", "issuer", "clientId", "dirServer", "bindUser", "baseDn", "loginWith", "userFilter"
        },
        InstallationStep.Account => new HashSet<string> { "login" },
        InstallationStep.Address => new HashSet<string> { "address", "httpsMode", "httpsNames", "proxies" },
        InstallationStep.Connectors => new HashSet<string> { "remote", "tunnelAddress" },
        _ => new HashSet<string>()
    };

    public InstallationStep Step { get; init; }
    public string Code { get; init; } = "";

    // Marque
    public string Name { get; init; } = IdentitySettings.AppName.Default;
    public string Logo { get; init; } = "";
    public string LogoName { get; init; } = "";
    public string Language { get; init; } = InterfaceSettings.Language.Default;
    public string Skin { get; init; } = ThemeTokens.BaseId;
    public string SkinZip { get; init; } = "";
    public string SkinZipName { get; init; } = "";
    public string Preset { get; init; } = "";
    public string PresetName { get; init; } = "";

    // Connexion
    public FirstLaunchSignIn SignIn { get; init; }
    public string ButtonName { get; init; } = SignInRules.DefaultButtonName(SignInProviderKind.Entra);
    public string Tenant { get; init; } = "";
    public string Issuer { get; init; } = "";
    public string ClientId { get; init; } = "";
    public string ProviderSecret { get; init; } = "";
    public string DirServer { get; init; } = "";
    public string BindUser { get; init; } = "";
    public string DirPassword { get; init; } = "";
    public string BaseDn { get; init; } = "";
    public DirectoryLoginField LoginWith { get; init; }
    public string UserFilter { get; init; } = "";

    // Premier compte
    /// <summary>Nothing is proposed: "admin" is reserved for an account of the configuration, and "Finish" would refuse it.</summary>
    public string Login { get; init; } = "";
    public string Password { get; init; } = "";

    // Address and HTTPS
    public string Address { get; init; } = "";
    public string HttpsMode { get; init; } = InstallationSettings.HttpsAuto;
    public string HttpsNames { get; init; } = "";
    public string CertPfx { get; init; } = "";
    public string CertPass { get; init; } = "";
    public string CertSubject { get; init; } = "";
    public string CertNotAfter { get; init; } = "";
    public string Proxies { get; init; } = "";

    // Connecteurs
    public bool Remote { get; init; }
    public string TunnelAddress { get; init; } = "";

    /// <summary>Errors of the displayed screen, by field name.</summary>
    public IReadOnlyDictionary<string, string> Errors { get; init; } = new Dictionary<string, string>();

    /// <summary>Result of the last connection test ("Test" button), if it has just been run.</summary>
    public SignInTestResultDto? Test { get; init; }

    /// <summary>Offered themes (read again on each brand screen).</summary>
    public IReadOnlyList<SkinChoiceDto> Skins { get; init; } = [];

    public string? Error(string field) => Errors.GetValueOrDefault(field);

    // Fields typed by hand, in the order of the screens.
    private static readonly string[] _Typed = ["code", "name", "login", "pw", "pwConfirm", "address", "httpsNames", "proxies", "tunnelAddress"];

    internal static bool IsTyped(string field) => _Typed.Contains(field);

    /// <summary>What takes the focus when the screen opens: the first field in error, else the error of a file or a choice, else the first field.</summary>
    public string? Focus => _Typed.FirstOrDefault(Errors.ContainsKey) ?? Errors.Keys.FirstOrDefault() ?? (Test is not null ? null : Step switch
    {
        InstallationStep.Code => "code",
        InstallationStep.Brand => "name",
        InstallationStep.Account => "login",
        InstallationStep.Address => "address",
        _ => null
    });

    internal FirstLaunchForm WithError(string field, string? message) =>
        message is null ? this : this with { Errors = new Dictionary<string, string>(Errors) { [field] = message } };

    /// <summary>Values of each field to send back as a hidden field (the markers, never a secret).</summary>
    internal IEnumerable<(string Name, string Value)> Values() =>
    [
        ("code", Code), ("name", Name), ("logo", Logo), ("logoName", LogoName), ("language", Language), ("skin", Skin), ("skinZip", SkinZip),
        ("skinZipName", SkinZipName), ("preset", Preset), ("presetName", PresetName), ("signIn", SignIn.ToString()), ("buttonName", ButtonName),
        ("tenant", Tenant), ("issuer", Issuer), ("clientId", ClientId), ("providerSecret", ProviderSecret), ("dirServer", DirServer),
        ("bindUser", BindUser), ("dirPassword", DirPassword), ("baseDn", BaseDn), ("loginWith", LoginWith.ToString()), ("userFilter", UserFilter),
        ("login", Login), ("password", Password), ("address", Address), ("httpsMode", HttpsMode), ("httpsNames", HttpsNames), ("certPfx", CertPfx),
        ("certPass", CertPass), ("certSubject", CertSubject), ("certNotAfter", CertNotAfter), ("proxies", Proxies),
        ("remote", Remote ? "true" : "false"), ("tunnelAddress", TunnelAddress)
    ];

    internal static FirstLaunchForm Read(IFormCollection posted)
    {
        string Text(string name) => ((string?)posted[name] ?? "").Trim();
        return new FirstLaunchForm
        {
            Step = Enum.TryParse<InstallationStep>(posted["step"], out var step) && Enum.IsDefined(step) ? step : InstallationStep.Code,
            Code = Text("code"), Name = (string?)posted["name"] ?? "", Logo = Text("logo"), LogoName = Text("logoName"), Language = Text("language"),
            Skin = Text("skin"), SkinZip = Text("skinZip"), SkinZipName = Text("skinZipName"), Preset = Text("preset"), PresetName = Text("presetName"),
            SignIn = Enum.TryParse<FirstLaunchSignIn>(posted["signIn"], out var method) && Enum.IsDefined(method) ? method : FirstLaunchSignIn.Local,
            ButtonName = Text("buttonName"), Tenant = Text("tenant"), Issuer = Text("issuer"), ClientId = Text("clientId"), ProviderSecret = Text("providerSecret"),
            DirServer = Text("dirServer"), BindUser = Text("bindUser"), DirPassword = Text("dirPassword"), BaseDn = Text("baseDn"),
            LoginWith = Enum.TryParse<DirectoryLoginField>(posted["loginWith"], out var field) && Enum.IsDefined(field) ? field : DirectoryLoginField.Username,
            UserFilter = Text("userFilter"), Login = Text("login"), Password = Text("password"), Address = Text("address"), HttpsMode = Text("httpsMode"),
            HttpsNames = Text("httpsNames"), CertPfx = Text("certPfx"), CertPass = Text("certPass"), CertSubject = Text("certSubject"),
            CertNotAfter = Text("certNotAfter"), Proxies = Text("proxies"), Remote = Text("remote") == "true", TunnelAddress = Text("tunnelAddress")
        };
    }

    /// <summary>Initial form: the values in service (installation preset) and the offered themes.</summary>
    internal static FirstLaunchForm From(FirstLaunchDefaultsDto defaults, string? suggestedAddress)
    {
        var address = suggestedAddress ?? "";
        return new FirstLaunchForm
        {
            Name = string.IsNullOrWhiteSpace(defaults.Name) ? IdentitySettings.AppName.Default : defaults.Name,
            Language = string.IsNullOrWhiteSpace(defaults.Language) ? InterfaceSettings.Language.Default : defaults.Language,
            Skins = defaults.Skins, Address = address, TunnelAddress = FirstLaunchRules.TunnelAddressFor(address),
            Proxies = ""
        };
    }

    /// <summary>Entered provider setting (Entra ID or other OpenID); null with local accounts or the directory.</summary>
    internal SignInProviderRequest? ProviderRequest(InstallationUploads uploads) => SignIn switch
    {
        FirstLaunchSignIn.Entra => new SignInProviderRequest
        {
            Kind = SignInProviderKind.Entra, ButtonName = ButtonName, Tenant = Tenant, ClientId = ClientId, Secret = uploads.GetText(ProviderSecret)
        },
        FirstLaunchSignIn.OpenId => new SignInProviderRequest
        {
            Kind = SignInProviderKind.Other, ButtonName = ButtonName, Issuer = Issuer, ClientId = ClientId, Secret = uploads.GetText(ProviderSecret)
        },
        _ => null
    };

    /// <summary>Entered directory setting; null with another method.</summary>
    internal DirectorySettingsRequest? DirectoryRequest(InstallationUploads uploads) => SignIn == FirstLaunchSignIn.Directory
        ? new DirectorySettingsRequest
        {
            Server = DirServer, BindUser = BindUser, Password = uploads.GetText(DirPassword), BaseDn = BaseDn, LoginWith = LoginWith,
            UserFilter = string.IsNullOrWhiteSpace(UserFilter) ? null : UserFilter
        }
        : null;

    internal FirstLaunchSignInTestRequest ToTestRequest(InstallationUploads uploads) => new()
    {
        Code = Code, Method = SignIn, Provider = ProviderRequest(uploads), Directory = DirectoryRequest(uploads)
    };

    /// <summary>The "Finish" request; secrets and files read back from the store (null: a marker has expired).</summary>
    internal FirstLaunchRequest? ToRequest(InstallationUploads uploads)
    {
        if (uploads.GetText(Password) is not { Length: > 0 } password)
            return null;
        return new FirstLaunchRequest
        {
            Code = Code, Name = Name.Trim(), LogoBase64 = string.IsNullOrEmpty(Logo) ? null : Logo, Language = Language, Skin = SkinZip.Length > 0 ? "" : Skin,
            SkinZipBase64 = uploads.Get(SkinZip) is { } zip ? Convert.ToBase64String(zip) : null, SkinZipName = SkinZipName.Length > 0 ? SkinZipName : null,
            PresetJson = uploads.GetText(Preset), SignIn = SignIn, Provider = ProviderRequest(uploads), Directory = DirectoryRequest(uploads),
            Login = Login, Password = password, PublicAddress = Address, HttpsMode = HttpsMode, HttpsNames = HttpsMode == InstallationSettings.HttpsAuto ? HttpsNames : "",
            TrustedProxies = HttpsMode == InstallationSettings.HttpsOff ? Proxies : "", RemoteConnectors = Remote, TunnelAddress = Remote ? TunnelAddress : ""
        };
    }

    /// <summary>All the file and secret markers, to empty at the end.</summary>
    internal IEnumerable<string> Tokens => new[] { SkinZip, Preset, ProviderSecret, DirPassword, Password, CertPfx, CertPass }.Where(t => t.Length > 0);

    internal static string Format(int value) => value.ToString(CultureInfo.InvariantCulture);
}
