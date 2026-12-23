namespace Entities.Models;

/// <summary>Branding seen before any sign-in (sign-in page, logo, first launch wizard).</summary>
public sealed record BrandDto
{
    public string Name { get; init; } = "";

    /// <summary>Support link (empty: none).</summary>
    public string SupportUrl { get; init; } = "";

    /// <summary>Marker of the saved logo, which changes at each upload; null: default logo.</summary>
    public string? LogoStamp { get; init; }
}

/// <summary>New logo (Settings › Branding), in base64.</summary>
public sealed record BrandLogoRequest
{
    public string ContentBase64 { get; init; } = "";
}

/// <summary>Installation code entered (read in the container logs).</summary>
public sealed record FirstLaunchCodeRequest
{
    public string Code { get; init; } = "";
}

/// <summary>Steps of the first installation wizard, in order: the code from the logs, then six screens.</summary>
public enum InstallationStep
{
    Code,
    Brand,
    SignIn,
    Account,
    Address,
    Connectors,
    Summary
}

/// <summary>How the team signs in: local accounts only, or a provider in addition (the local emergency account always exists).</summary>
public enum FirstLaunchSignIn
{
    Local,
    Entra,
    Directory,
    OpenId
}

/// <summary>A theme offered at the Branding step (the base theme, or a shipped theme).</summary>
public sealed record SkinChoiceDto(string Id, string Name);

/// <summary>
///     Values in use that the wizard offers first (white label): those of an installation preset if one was provided, otherwise the catalog
///     defaults, and the shipped themes. Given only to the interface, as long as the wizard is still to be done.
/// </summary>
public sealed record FirstLaunchDefaultsDto
{
    public string Name { get; init; } = "";
    public string Language { get; init; } = "";

    /// <summary>Base theme first, then the shipped themes.</summary>
    public IReadOnlyList<SkinChoiceDto> Skins { get; init; } = [];
}

/// <summary>Test of a provider or the directory before "Finish": the installation code, and the setting as entered.</summary>
public sealed record FirstLaunchSignInTestRequest
{
    public string Code { get; init; } = "";
    public FirstLaunchSignIn Method { get; init; }
    public SignInProviderRequest? Provider { get; init; }
    public DirectorySettingsRequest? Directory { get; init; }

    public override string ToString() => $"FirstLaunchSignInTestRequest {{ Method = {Method} }}";
}

/// <summary>"Finish" of the wizard: everything it asked for, with the code; the local emergency account is always created.</summary>
public sealed record FirstLaunchRequest
{
    public string Code { get; init; } = "";

    // Marque
    public string Name { get; init; } = "";

    /// <summary>Chosen logo (base64), or null: default logo.</summary>
    public string? LogoBase64 { get; init; }

    public string Language { get; init; } = "";

    /// <summary>Identifier of the chosen theme (empty: base theme); ignored if a .zip is uploaded.</summary>
    public string Skin { get; init; } = "";

    /// <summary>Uploaded theme (.zip in base64), imported then selected; null: none.</summary>
    public string? SkinZipBase64 { get; init; }

    public string? SkinZipName { get; init; }

    /// <summary>Uploaded presets (.json), applied before the wizard choices; null: none.</summary>
    public string? PresetJson { get; init; }

    // Connexion
    public FirstLaunchSignIn SignIn { get; init; }
    public SignInProviderRequest? Provider { get; init; }
    public DirectorySettingsRequest? Directory { get; init; }

    // Premier compte (compte local de secours)
    public string Login { get; init; } = "";
    public string? Password { get; init; }

    // Address and HTTPS
    public string PublicAddress { get; init; } = "";

    /// <summary>"auto", "file" or "off" (<c>InstallationSettings.HttpsAuto</c>…).</summary>
    public string HttpsMode { get; init; } = "";

    public string HttpsNames { get; init; } = "";

    /// <summary>Trusted proxies of the interface ("off" mode: mandatory).</summary>
    public string TrustedProxies { get; init; } = "";

    // Connecteurs
    public bool RemoteConnectors { get; init; }
    public string TunnelAddress { get; init; } = "";

    /// <summary>The password and the secrets never appear in a log.</summary>
    public override string ToString() => $"FirstLaunchRequest {{ Name = {Name}, Login = {Login}, SignIn = {SignIn} }}";
}

/// <summary>First account created, to open its session.</summary>
public sealed record FirstLaunchResultDto
{
    public string? UserId { get; init; }
    public string? Login { get; init; }
    public string? DisplayName { get; init; }
}
