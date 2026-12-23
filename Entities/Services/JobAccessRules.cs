using Entities.Constants;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Buttons of a job in the interface (pure core), set as the API checks them: the function on the whole datacenter of the job, or a job
///     started by the person ("IsMine"). The API decides anyway; this avoids showing what would be refused.
/// </summary>
public static class JobAccessRules
{
    /// <summary>The function on this whole datacenter (or on "all"): write buttons of a datacenter (tools, maintenance, reports).</summary>
    public static bool OnDatacenter(IEnumerable<AccessGrant> grants, string capability, string datacenterId) =>
        AccessRules.Allows(grants, capability, ScopeType.Datacenter, datacenterId, datacenterId);

    /// <summary>Job started by this person.</summary>
    public static bool IsMine(EffectiveAccessDto access, string? requestedById) =>
        requestedById is not null && string.Equals(access.PrincipalId, requestedById, StringComparison.Ordinal);

    /// <summary>
    ///     "Stop" a job: the "Stop" function on its datacenter, or its launcher, even without it (they have what it takes to start a job:
    ///     tools, node maintenance, or "Stop" elsewhere).
    /// </summary>
    public static bool CanInterrupt(EffectiveAccessDto access, string datacenterId, string? requestedById) =>
        OnDatacenter(access.Grants, Capabilities.TasksStop, datacenterId)
        || (IsMine(access, requestedById)
            && access.Grants.Any(g => g.Capability is Capabilities.TasksStop or Capabilities.Tools or Capabilities.NodesMaintenance));

    /// <summary>
    ///     Answering a job (manual action: "Done", "Skip"): the function on its datacenter, or its launcher if they have this
    ///     function somewhere.
    /// </summary>
    public static bool CanAct(EffectiveAccessDto access, string capability, string datacenterId, string? requestedById) =>
        OnDatacenter(access.Grants, capability, datacenterId) || (IsMine(access, requestedById) && access.Grants.Any(g => g.Capability == capability));
}
