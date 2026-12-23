namespace Entities.Models;

/// <summary>
///     Directory of the portal customers (Entra External ID), created by wilco: steps and their status, operator sign-in in
///     progress, identifiers created. Never the application secret nor a token (<see cref="HasClientSecret" /> only).
/// </summary>
public sealed record ClientDirectoryStateDto
{
    /// <summary>Steps in order: Connexion, Locataire, ConnexionLocataire, Courriel, Application, Groupes, Principal, Secret, Parcours.</summary>
    public IReadOnlyList<ClientDirectoryStepDto> Steps { get; init; } = [];

    /// <summary>Device code sign-in waiting for the operator (code to enter at the Microsoft address), otherwise null.</summary>
    public ClientDirectorySignInDto? SignIn { get; init; }

    /// <summary>Reason the last sign-in was refused (code expired, refused, rights), otherwise null.</summary>
    public string? SignInError { get; init; }

    /// <summary>Operator signed in to Azure (ARM token in memory).</summary>
    public bool SignedIn { get; init; }

    /// <summary>Operator signed in to the new tenant (Graph token in memory).</summary>
    public bool SignedInTenant { get; init; }

    public string? TenantId { get; init; }
    public string? Domain { get; init; }
    public string? Authority { get; init; }
    public string? ClientId { get; init; }
    public bool HasClientSecret { get; init; }
    public DateTimeOffset? SecretExpiresAt { get; init; }

    /// <summary>Everything is done: the directory goes to the portal at the next push.</summary>
    public bool Ready { get; init; }

    /// <summary>Catalog keys to fill in before starting (empty: nothing is missing).</summary>
    public IReadOnlyList<string> MissingSettings { get; init; } = [];

    /// <summary>Directory name refused by Microsoft (already taken): the screen goes back to the form with three suggested names.</summary>
    public bool NameTaken { get; init; }

    /// <summary>Old secret still valid after a renewal, removed at this time; null otherwise.</summary>
    public DateTimeOffset? OldSecretRemovalAt { get; init; }

    /// <summary>Link to the portal configured (address given to the core).</summary>
    public bool PortalConfigured { get; init; }

    /// <summary>Link open: the portal receives the pushes (and the directory once ready).</summary>
    public bool PortalConnected { get; init; }

    /// <summary>Last successful exchange with the portal.</summary>
    public DateTimeOffset? PortalLastExchange { get; init; }

    /// <summary>Since when the link has been open, or since when it has been down.</summary>
    public DateTimeOffset? PortalSince { get; init; }
}

/// <summary>Azure subscription of the signed-in account (choice of the subscription that holds the directory).</summary>
public sealed record ClientDirectorySubscriptionDto
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
}

/// <summary>One step: Status = AFaire, EnCours, Faite or Erreur; Reason readable in case of an error.</summary>
public sealed record ClientDirectoryStepDto
{
    public string Step { get; init; } = "";
    public string Status { get; init; } = "";
    public string? Reason { get; init; }

    /// <summary>Error caused by the Microsoft account (missing rights): "Other account" rather than "Resume".</summary>
    public bool Rights { get; init; }
}

/// <summary>Device code for the operator to enter at <see cref="VerificationUri" />; Tenant: sign-in to the new tenant.</summary>
public sealed record ClientDirectorySignInDto
{
    public string UserCode { get; init; } = "";
    public string VerificationUri { get; init; } = "";
    public DateTimeOffset ExpiresAt { get; init; }
    public bool Tenant { get; init; }
}
