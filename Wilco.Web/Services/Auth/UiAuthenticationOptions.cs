namespace Wilco.Services.Auth;

/// <summary>Authentication mode of the interface ("Authentication" section), same contract as the API.</summary>
public sealed class UiAuthenticationOptions
{
    public const string SectionName = "Authentication";

    /// <summary>
    ///     Empty (default): local accounts, directory and OpenID providers configured in the application, same <see cref="LocalSigningKey" />
    ///     as the API; "Dev": fixed user (demo, developer machine; the API in Dev too) (<see cref="Entities.Services.AuthModeRules" />).
    /// </summary>
    public string Mode { get; set; } = "";

    public string DevUser { get; set; } = "dev@local";

    /// <summary>Display name of the Dev mode user (empty: their identifier).</summary>
    public string DevName { get; set; } = "";

    public string DevRoles { get; set; } = "DevOps";

    public bool AllowDevModeOutsideDevelopment { get; set; }

    /// <summary>Local mode: key shared with the API (base64, at least 32 bytes).</summary>
    public string? LocalSigningKey { get; set; }

    /// <summary>
    ///     Configuration accounts (LOCAL_ADMIN_*, hash from "hash-password"). Break-glass administrators read at
    ///     sign-in; a new installation creates its break-glass account in the wizard.
    /// </summary>
    public List<LocalUserOptions> LocalUsers { get; set; } = [];

    /// <summary>Local mode: session duration without activity.</summary>
    public int LocalSessionHours { get; set; } = 8;

    public bool IsDev => Entities.Services.AuthModeRules.IsDev(Mode);

    /// <summary>Local accounts, directory and providers: any mode except Dev.</summary>
    public bool IsLocal => !IsDev;
}

/// <summary>Compte local (Authentication:LocalUsers:N).</summary>
public sealed class LocalUserOptions
{
    public string Name { get; set; } = "";

    /// <summary>"PBKDF2-SHA256:..." hash produced by "dotnet Wilco.Web.dll hash-password".</summary>
    public string PasswordHash { get; set; } = "";

    /// <summary>Comma-separated roles (DevOps, IT, Proxmox, Support).</summary>
    public string Roles { get; set; } = "DevOps";
}
