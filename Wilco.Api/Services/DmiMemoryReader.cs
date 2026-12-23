using Entities.Services;
using Wilco.Api.Auth;
using Wilco.Api.Data;

namespace Wilco.Api.Services;

/// <summary>Memory modules of a node read through the maintenance SSH key ("dmi-memory", dmidecode -t memory), when no board gives them.</summary>
internal interface IDmiMemoryReader
{
    /// <summary>
    ///     Memory slots of the node; null as soon as a condition is missing (no key, node not reached, script too old, failed read):
    ///     the read is optional, never an error. Never a first contact: the host key is retained by "Try" (Integrations).
    /// </summary>
    Task<IReadOnlyList<MemorySlot>?> ReadAsync(DatacenterRecord datacenter, string node, CancellationToken ct);
}

internal sealed class DmiMemoryReader(NodeSshService ssh, ILogger<DmiMemoryReader> logger) : IDmiMemoryReader
{
    public async Task<IReadOnlyList<MemorySlot>?> ReadAsync(DatacenterRecord datacenter, string node, CancellationToken ct)
    {
        try
        {
            if (!await ssh.IsReadyAsync(ct))
                return null;
            if (!(await ssh.JoinedAsync(datacenter.Id, ct)).TryGetValue(node, out var version) || version < NodeSshRules.MinVersion(NodeSshCommand.DmiMemory))
                return null;
            var run = await ssh.RunAsync(datacenter, node, NodeSshCommand.DmiMemory, AppUser.System, static _ => Task.CompletedTask, ct);
            return run.Success ? DmiMemoryRules.Parse(run.Output) : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogDebug("Barrettes de {Node} par la clé SSH illisibles : {Message}", node, ex.Message);
            return null;
        }
    }
}
