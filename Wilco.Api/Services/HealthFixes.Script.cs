using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Services;

/// <summary>
///     Health actions through a verb of the SSH key script: one node at a time, arming and audit by
///     <see cref="NodeSshService.RunAsync" />, stop at the first failure (nothing else is attempted), reason returned as is.
/// </summary>
internal static class HealthFixScript
{
    /// <summary>
    ///     Runs the command on a node; its output goes to the console of the action (<see cref="HealthFixOutput" />). Failure: <see cref="ApiException" />
    ///     with the node and the script's reason, the console (bounded) as technical details.
    /// </summary>
    public static async Task<NodeSshRun> RunAsync(NodeSshService ssh, DatacenterRecord datacenter, string node, NodeSshCommand command, AppUser user,
        CancellationToken ct, string? argument = null, string? auditDetails = null, NodeSshAuditGuest? auditGuest = null)
    {
        var run = await ssh.RunAsync(datacenter, node, command, user, static _ => Task.CompletedTask, ct, argument, auditDetails: auditDetails,
            auditGuest: auditGuest);
        var console = HealthFixOutput.Current;
        console?.Add(node, command, run.Output, run.Stderr);
        if (!run.Success)
            throw new ApiException(ApiErrorCodes.InvalidState, string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_Ssh_Failed, node,
                    run.Tail is { Length: > 0 } tail ? $"{run.Error} {tail}" : run.Error), StatusCodes.Status409Conflict,
                console?.Text ?? (HealthFixOutput.Block(node, command, run.Output, run.Stderr) is { } block ? HealthFixOutput.Bounded(block) : null));
        return run;
    }

    /// <summary>
    ///     Nodes whose script is older than <paramref name="minVersion" /> and can update itself (version read at the last
    ///     contact): the diagnosis then offers "Update the script" instead of a greyed action.
    /// </summary>
    public static async Task<IReadOnlyList<string>> OutdatedAsync(NodeSshService ssh, string datacenterId, IEnumerable<string> nodes, int minVersion, CancellationToken ct) =>
        NodeSshRules.OutdatedNodes(await ssh.JoinedAsync(datacenterId, ct), nodes, minVersion);

    /// <summary>"Update the script" diagnosis: the cause (nodes concerned) and the action, without a block.</summary>
    public static HealthFixDiagnosis UpdateDiagnosis(IReadOnlyList<string> nodes) =>
        new(string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_Script_Outdated, ObjectList.Block(nodes)), Messages.Sante_Fix_Script_Gesture,
            "bi-arrow-repeat", ObjectList.Lines(nodes));

    /// <summary>Updates the script of each node by the key (<see cref="NodeSshService.UpdateScriptAsync" />: arming, audit); stop at the first
    /// failure.</summary>
    public static async Task UpdateAsync(NodeSshService ssh, string datacenterId, IEnumerable<string> nodes, AppUser user, CancellationToken ct)
    {
        foreach (var node in nodes)
        {
            var update = await ssh.UpdateScriptAsync(datacenterId, node, user, ct);
            if (!update.Success)
                throw ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_Ssh_Failed, node, update.Message));
        }
    }

    /// <summary>Same command on each node, one by one, stop at the first failure.</summary>
    public static async Task<OperationResult> EachAsync(NodeSshService ssh, DatacenterRecord datacenter, IReadOnlyList<string> nodes, NodeSshCommand command,
        AppUser user, CancellationToken ct)
    {
        foreach (var node in nodes)
            await RunAsync(ssh, datacenter, node, command, user, ct);
        return new OperationResult();
    }
}
