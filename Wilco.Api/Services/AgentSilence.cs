using System.Collections.Concurrent;

using Wilco.Api.Exceptions;

namespace Wilco.Api.Services;

/// <summary>
///     Memory of silent guest agents: when a read through the agent of a VM exceeds its timeout, the following reads of the same VM
///     (volumes, addresses…) do not each wait for it: a single wait per page opening instead of three. The silence lasts the timeout
///     of agent calls ("Guest agent timeout" setting); once this time has passed, the agent is queried again.
/// </summary>
internal sealed class AgentSilence(TimeProvider time)
{
    private readonly ConcurrentDictionary<(string DatacenterId, int VmId), DateTimeOffset> _SilentUntil = new();

    /// <summary>The VM's agent has just gone silent: no point querying it before the end of its silence.</summary>
    public bool IsSilent(string datacenterId, int vmId) =>
        _SilentUntil.TryGetValue((datacenterId, vmId), out var until) && until > time.GetUtcNow();

    /// <summary>Notes the agent's silence for the given duration (the timeout of agent calls).</summary>
    public void MarkSilent(string datacenterId, int vmId, TimeSpan duration)
    {
        var now = time.GetUtcNow();
        _SilentUntil[(datacenterId, vmId)] = now + duration;
        // Housekeeping: finished silences do not stay in memory.
        foreach (var (key, until) in _SilentUntil)
            if (until <= now)
                _SilentUntil.TryRemove(key, out _);
    }

    /// <summary>The agent answered: its silence is lifted.</summary>
    public void MarkAnswered(string datacenterId, int vmId) => _SilentUntil.TryRemove((datacenterId, vmId), out _);

    /// <summary>The failure is a timeout (504), not a Proxmox refusal (agent absent, missing right: immediate answer).</summary>
    public static bool IsTimeout(Exception exception) => exception is ApiException { StatusCode: 504 };
}
