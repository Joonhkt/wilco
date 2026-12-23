using System.Text.Json.Serialization;

namespace Entities.Models;

// Clients area, recovery: failed deployment of a new client (retry or abandon) and Semaphore environment of a client kept up to date by
// the application (company name and application version, environment created from the registry).

/// <summary>Where the deployment of a registry entry stands (deployment wizard).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ClientDeployState>))]
public enum ClientDeployState
{
    /// <summary>Nothing to recover: client active, destroyed, imported or created by hand, or deployed successfully.</summary>
    None,

    /// <summary>Deployment task in progress: the entry becomes active if it succeeds.</summary>
    Running,

    /// <summary>
    ///     Failed deployment: entry inactive, not destroyed, last deployment task ended without success (error, stopped or not found), none in
    ///     progress. Can be retried or abandoned.
    /// </summary>
    Failed
}

/// <summary>Result of a write by the application to a client's Semaphore environment (created, matched or updated).</summary>
public sealed record ClientSemaphoreSyncDto
{
    /// <summary>False: Semaphore refused or did not respond (the entry is saved anyway, the failure is recorded).</summary>
    public bool Success { get; init; }

    /// <summary>What was done, or why it was not done, in one sentence.</summary>
    public string Message { get; init; } = "";
}

/// <summary>Failed deployment of a client: the last attempt, what is needed to retry or abandon it.</summary>
public sealed record ClientDeployRecoveryDto
{
    public required ClientDto Client { get; init; }
    public required DatacenterRef Datacenter { get; init; }
    public ClientDeployState State { get; init; }

    /// <summary>Last deployment attempt (Semaphore task, person, status, end message).</summary>
    public ClientRunDto? LastRun { get; init; }

    /// <summary>Number of deployment attempts launched from the application for this code.</summary>
    public int Attempts { get; init; }

    /// <summary>"Deployment" operation of the catalog (its parameters and confirmation also apply to the retry).</summary>
    public ClientOperationDto? Operation { get; init; }

    /// <summary>Parameters of the previous attempt, to pre-fill (a secret, never kept, must be typed again).</summary>
    public IReadOnlyDictionary<string, string?> Values { get; init; } = new Dictionary<string, string?>();

    /// <summary>Why the retry is impossible for now (Semaphore, environment gone, operation missing…), otherwise null.</summary>
    public string? RetryUnavailable { get; init; }

    /// <summary>Why abandoning is impossible (pool still present in Proxmox: destroy the client), otherwise null.</summary>
    public string? AbandonUnavailable { get; init; }

    /// <summary>The client's pool exists in Proxmox (or has VMs): abandoning redirects to "Destroy a client".</summary>
    public bool PoolExists { get; init; }
}

/// <summary>Retry of a failed deployment: parameters (pre-filled with those of the previous attempt) and code typed again.</summary>
public sealed record ClientDeployRetryRequest
{
    public IReadOnlyDictionary<string, string?> Values { get; init; } = new Dictionary<string, string?>();

    /// <summary>Client code typed again ("typed again" confirmation of the deployment operation).</summary>
    public string? ConfirmCode { get; init; }
}

/// <summary>Abandoning a failed deployment: client code typed again.</summary>
public sealed record ClientDeployAbandonRequest
{
    public string? ConfirmCode { get; init; }
}

/// <summary>Deployment abandoned: the Semaphore environment deleted (or left, and why), the entry removed, the code released.</summary>
public sealed record ClientDeployAbandonResultDto
{
    public required string Code { get; init; }
    public required string Name { get; init; }

    /// <summary>Semaphore environment created by the wizard and deleted; null if there was none to delete.</summary>
    public string? EnvironmentDeleted { get; init; }

    /// <summary>Deployment tasks removed with the entry (the audit log keeps track of them).</summary>
    public int RunsRemoved { get; init; }
}
