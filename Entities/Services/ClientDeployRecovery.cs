using Entities.Models;
using Entities.Resources;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>
///     Pure core for recovering a failed client deployment: deployment state of a record from the tasks launched by
///     the wizard (in progress, failed, nothing to recover), allowed actions, parameters of the previous attempt to prefill,
///     Semaphore environment created by the wizard (the only one that abandoning deletes) and what prevents abandoning (pool still present).
/// </summary>
public static class ClientDeployRecovery
{
    /// <summary>Unsuccessful end of a task: error, stopped (or rejected, not executed), not found in Semaphore.</summary>
    public static bool IsFailure(SemaphoreTaskStatus status) =>
        status is SemaphoreTaskStatus.Error or SemaphoreTaskStatus.Stopped or SemaphoreTaskStatus.Unknown;

    /// <summary>Deployment tasks of a client, most recent first (descending launch number).</summary>
    public static IReadOnlyList<ClientRunDto> Deploys(IEnumerable<ClientRunDto> runs) =>
        [.. runs.Where(r => r.Kind == ClientRunKind.Deploy).OrderByDescending(r => r.Id)];

    /// <summary>
    ///     Deployment state of a record: <see cref="ClientDeployState.Running" /> if a deployment task is still running,
    ///     <see cref="ClientDeployState.Failed" /> if the record is inactive, not destroyed, and its last deployment task ended
    ///     unsuccessfully; <see cref="ClientDeployState.None" /> otherwise (client active, destroyed, imported or created by hand, deployed
    ///     successfully).
    /// </summary>
    public static ClientDeployState State(bool active, bool destroyed, IEnumerable<ClientRunDto> runs)
    {
        if (active || destroyed)
            return ClientDeployState.None;
        var deploys = Deploys(runs);
        if (deploys.Any(r => r.EndedAt is null))
            return ClientDeployState.Running;
        return deploys is [var last, ..] && IsFailure(last.Status) ? ClientDeployState.Failed : ClientDeployState.None;
    }

    public static ClientDeployState State(ClientDto client, IEnumerable<ClientRunDto> runs) => State(client.Active, client.IsDestroyed, runs);

    /// <summary>
    ///     What prevents a rerun: deployment not failed, record without a Semaphore environment, environment gone from Semaphore;
    ///     null if the rerun is possible. The Semaphore checks (configured, operation in the catalog) are done by the caller.
    /// </summary>
    public static string? RetryBlocker(ClientDto client, ClientDeployState state, bool environmentExists) =>
        state != ClientDeployState.Failed ? NotFailed(client, state)
        : client.SemaphoreEnvironmentId is null ? F(Messages.ClientRecovery_Error_NoEnvironment, client.Name)
        : !environmentExists ? F(Messages.ClientRecovery_Error_EnvironmentGone, client.SemaphoreEnvironmentName ?? client.Code, client.SemaphoreEnvironmentId)
        : null;

    /// <summary>
    ///     What prevents abandoning: deployment not failed, or client pool present in Proxmox (the deployment has started creating
    ///     the environment: it is destroyed with "Destroy a client", which remains allowed on an inactive record); null if abandoning is possible.
    /// </summary>
    /// <param name="client">Client record.</param>
    /// <param name="state">State of its deployment.</param>
    /// <param name="poolExists">The client pool exists in the datacenter.</param>
    /// <param name="poolVms">VMs (and templates) placed in this pool.</param>
    /// <param name="datacenter">Name of the datacenter (message).</param>
    public static string? AbandonBlocker(ClientDto client, ClientDeployState state, bool poolExists, int poolVms, string datacenter) =>
        state != ClientDeployState.Failed ? NotFailed(client, state)
        : poolExists || poolVms > 0 ? F(Messages.ClientRecovery_Error_PoolExists, client.Pool, datacenter, poolVms)
        : null;

    /// <summary>Message for a deployment that has not failed (in progress, or nothing to recover).</summary>
    public static string NotFailed(ClientDto client, ClientDeployState state) =>
        F(state == ClientDeployState.Running ? Messages.ClientRecovery_Error_Running : Messages.ClientRecovery_Error_NotFailed, client.Name);

    /// <summary>
    ///     Parameters of the previous attempt to prefill: the default of each requested parameter, replaced by the value of the attempt
    ///     (the label of a choice becomes its value again); a secret, never kept, has to be entered again.
    /// </summary>
    public static Dictionary<string, string?> PreviousValues(IReadOnlyList<ClientOperationParameter> parameters, IReadOnlyList<ClientRunValue> previous)
    {
        var values = ClientOperationRules.Defaults(parameters);
        foreach (var (name, value) in ClientOperationRules.RawValues(parameters, previous))
            values[name] = value;
        return values;
    }

    /// <summary>
    ///     Semaphore environment that abandoning deletes: that of the deployment tasks (created by the wizard), if it still exists and is still
    ///     named after the client code (case-insensitive). An environment that was renamed or attached by hand is never
    ///     deleted; null if there is nothing to delete.
    /// </summary>
    /// <param name="code">Client code.</param>
    /// <param name="deployEnvironments">Environment of each deployment task of the client.</param>
    /// <param name="environments">Environments of the Semaphore project, re-read.</param>
    public static SemaphoreEnvironmentDto? EnvironmentToDelete(string code, IEnumerable<int?> deployEnvironments, IEnumerable<SemaphoreEnvironmentDto> environments)
    {
        var ids = deployEnvironments.OfType<int>().ToHashSet();
        return environments.Where(e => ids.Contains(e.Id) && string.Equals(e.Name.Trim(), code, StringComparison.OrdinalIgnoreCase))
            .OrderBy(e => e.Id).FirstOrDefault();
    }
}
