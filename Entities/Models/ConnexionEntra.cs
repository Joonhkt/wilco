namespace Entities.Models;

/// <summary>
///     "Connect to Entra ID" (team sign-in, Integrations): wilco creates the application itself after the operator signs in with a device
///     code. Never a secret or a token here.
/// </summary>
public sealed record EntraAppStateDto
{
    /// <summary>Steps in order (Sign-in, Tenant, Application, Principal, Consent, Secret, Test).</summary>
    public IReadOnlyList<ClientDirectoryStepDto> Steps { get; init; } = [];

    public ClientDirectorySignInDto? SignIn { get; init; }
    public string? SignInError { get; init; }

    /// <summary>Valid Microsoft Graph token of the operator (in API memory only).</summary>
    public bool SignedIn { get; init; }

    /// <summary>Team tenant (initial domain).</summary>
    public string? Tenant { get; init; }

    /// <summary>(Client) identifier of the application created.</summary>
    public string? ClientId { get; init; }

    /// <summary>Entra ID provider filled in by wilco.</summary>
    public string? ProviderId { get; init; }

    /// <summary>Return addresses set on the application (in English), from wilco's public address.</summary>
    public IReadOnlyList<string> RedirectUris { get; init; } = [];

    /// <summary>Unusable public address: "missing" (unknown) or "https" (http outside localhost); null: fine.</summary>
    public string? AddressProblem { get; init; }

    /// <summary>Everything is done, including the test.</summary>
    public bool Ready { get; init; }

    /// <summary>Something is already done (the window resumes instead of starting over).</summary>
    public bool Started { get; init; }

    /// <summary>Application name read in Azure (null: never read).</summary>
    public string? AzureName { get; init; }

    /// <summary>Name wilco gives to the application.</summary>
    public string? ExpectedName { get; init; }

    /// <summary>Name read in Azure when it differs from the expected one ("Run again" fixes it).</summary>
    public string? NameToFix { get; init; }

    /// <summary>Expected return addresses not registered on the application ("Run again" adds them).</summary>
    public IReadOnlyList<string> MissingRedirectUris { get; init; } = [];

    /// <summary>Label of the installation; null: the shared application.</summary>
    public string? InstallationTag { get; init; }

    /// <summary>Label proposed from the public address (first word of the host).</summary>
    public string? SuggestedTag { get; init; }

    /// <summary>Tag the application has in Azure ("WilcoTeamSignIn" or "WilcoTeamSignIn-&lt;label&gt;").</summary>
    public string? AppTag { get; init; }

    /// <summary>Pending question: the application already serves these other installations (addresses); nothing is written before the answer.</summary>
    public IReadOnlyList<string> SharedWith { get; init; } = [];

    /// <summary>Other installations read on the application at the last reading (Health item).</summary>
    public IReadOnlyList<string> OtherInstallations { get; init; } = [];

    /// <summary>A separate application was found or created for this installation: admin consent is given once.</summary>
    public bool NewApplication { get; init; }

    /// <summary>Installations whose return addresses have just been removed by "Replace" (result of the action only).</summary>
    public IReadOnlyList<string> RemovedInstallations { get; init; } = [];

    /// <summary>Return addresses registered on the application and unknown to wilco: reported, never removed automatically.</summary>
    public IReadOnlyList<string> ExtraRedirectUris { get; init; } = [];
}

/// <summary>Result of "Disconnect": Entra accounts removed, and those whose admin removal waits for another admin.</summary>
public sealed record EntraAppDisconnectDto
{
    public int Removed { get; init; }
    public int Pending { get; init; }
}

/// <summary>Label of the installation for "Connect to Entra ID" (empty: the shared application).</summary>
public sealed record EntraAppTagRequest
{
    [System.ComponentModel.DataAnnotations.StringLength(Services.EntraInstallationRules.MaxLength + 10)]
    public string? Tag { get; init; }
}

/// <summary>Teams app package (zip: manifest.json + icons) and its file name; the content travels as base64 in the JSON.</summary>
public sealed record TeamsAppPackageDto(string FileName, byte[] Content);
