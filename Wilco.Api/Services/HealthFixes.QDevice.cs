using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     quorum-two-nodes: "Add a QDevice" in one dialog. The third host is chosen among the PBS servers known to
///     wilco, outside the cluster, reached by the SSH key (IPv4 address). A three-step job, through the key (arming, audit): 1. qnetd installed
///     on the host and the root key of each node authorized for root ("root-pubkey", "qnetd-install"); 2. corosync-qdevice on each
///     node; 3. <c>pvecm qdevice setup</c> from the first node, then the node keys removed from the host ("qnetd-remove keys").
///     Each step is a precondition (Guard): on failure, rollback (corosync-qdevice removed from the nodes where it was installed, qnetd removed
///     if it was installed, keys removed) and stop. Never done on its own. Docker hosts are not offered (qnetd would ask for root through
///     sudo there): to be revisited.
/// </summary>
internal sealed class TwoNodesQDeviceFix(IInventoryService inventory, IPbsServerRepository pbsServers, NodeSshService ssh, IProxmoxClientFactory clients,
    IJobRunner jobs, ILogger<TwoNodesQDeviceFix>? logger = null) : IHealthFix
{
    public IReadOnlyCollection<string> Checks { get; } = [HealthCheckIds.TwoNodes];
    public bool IsSafeAuto => false;
    public bool IsDeletion => false;

    /// <summary>Offered hosts (PBS): reached by the key with an IPv4 address, otherwise the reason that greys it.</summary>
    private async Task<(DatacenterRecord Datacenter, IReadOnlyList<string> Nodes, IReadOnlyList<(HealthFixQHostDto Dto, DatacenterRecord? Record)> Hosts)>
        ReadAsync(string targetId, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(targetId, ct);
        var nodes = (await inventory.GetNodesAsync(datacenter, ct)).Where(n => n.Online).Select(n => n.Name).Order(StringComparer.Ordinal).ToList();
        var joined = (await ssh.GetStatusAsync(ct)).Hosts.Where(h => h.Kind == EndpointKind.Pbs).ToDictionary(h => h.DatacenterId, StringComparer.Ordinal);
        var hosts = new List<(HealthFixQHostDto, DatacenterRecord?)>();
        foreach (var pbs in (await pbsServers.GetAllAsync(ct)).OrderBy(p => p.Name, StringComparer.Ordinal))
        {
            var address = joined.TryGetValue(pbs.Id, out var host) ? host.Address : "";
            var blocker = host is null ? Messages.Sante_Fix_TwoNodes_NoKey
                : NodeSshRules.QDeviceSetupArgument(address) is null ? Messages.Sante_Fix_TwoNodes_NoIpv4 : null;
            hosts.Add((new HealthFixQHostDto(pbs.Id, pbs.Name, "PBS", address, blocker), blocker is null ? pbs : null));
        }

        return (datacenter, nodes, hosts);
    }

    public async Task<HealthFixDiagnosis> DiagnoseAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var (_, nodes, hosts) = await ReadAsync(context.TargetId, ct);
        var first = hosts.FirstOrDefault(h => h.Record is not null);
        return new HealthFixDiagnosis(Messages.Sante_Fix_TwoNodes_Cause, Messages.Sante_Fix_TwoNodes_Gesture, "bi-hdd-network", first.Dto?.Name,
            first.Record is null ? Messages.Sante_Fix_TwoNodes_Missing : null, Shown: first.Dto?.Id,
            QDevice: new HealthFixQDeviceDto([.. hosts.Select(h => h.Dto)], nodes));
    }

    public async Task<OperationResult> ApplyAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var (datacenter, nodes, hosts) = await ReadAsync(context.TargetId, ct);
        // The host comes from the dialog (Shown): only an offered and reachable host, never a free address.
        var chosen = hosts.FirstOrDefault(h => h.Record is not null && string.Equals(h.Dto.Id, context.Shown, StringComparison.Ordinal));
        if (chosen.Record is not { } pbs)
            throw ApiException.Validation(Messages.Sante_Fix_TwoNodes_HostRefused);
        if (nodes.Count != 2)
            throw ApiException.Conflict(Messages.Sante_Fix_Changed);
        await clients.EnsureArmedAsync(datacenter, context.User, ct);
        await clients.EnsureArmedAsync(pbs, context.User, ct);
        var run = new QDeviceRun(datacenter, pbs, chosen.Dto.Name, chosen.Dto.Address, nodes, context.User);
        var steps = new List<JobStep>
        {
            new(F(Messages.Sante_Fix_TwoNodes_Step1, chosen.Dto.Name), async (_, token) => await run.GuardAsync(this, QnetdAsync, token)) { Guard = true },
            new(F(Messages.Sante_Fix_TwoNodes_Step2, string.Join(", ", nodes)), async (_, token) => await run.GuardAsync(this, QDeviceAsync, token)) { Guard = true },
            new(Messages.Sante_Fix_TwoNodes_Step3, async (_, token) => await run.GuardAsync(this, SetupAsync, token)) { Guard = true }
        };
        var job = await jobs.StartAsync(ToolIds.QDeviceAdd, F(Messages.Sante_Fix_TwoNodes_Job, chosen.Dto.Name), datacenter, context.User, steps, 1, "/health");
        return new OperationResult { Job = job, OperationNumber = job.OperationNumber };
    }

    /// <summary>Step 1: root key of each node read, qnetd installed on the host and these keys authorized for root.</summary>
    private async Task<string?> QnetdAsync(QDeviceRun run, CancellationToken ct)
    {
        var keys = new List<string>();
        foreach (var node in run.Nodes)
        {
            var read = await HealthFixScript.RunAsync(ssh, run.Datacenter, node, NodeSshCommand.RootPubkey, run.User, ct);
            keys.Add(NodeSshRules.RootPublicKey(read.Output) ?? throw ApiException.InvalidState(F(Messages.Sante_Fix_TwoNodes_KeyUnreadable, node)));
        }

        var argument = NodeSshRules.QnetdInstallArgument(keys) ?? throw ApiException.InvalidState(F(Messages.Sante_Fix_TwoNodes_KeyUnreadable, run.HostName));
        run.KeysPosted = true;
        var installed = await HealthFixScript.RunAsync(ssh, run.Host, NodeSshRules.PbsNode, NodeSshCommand.QnetdInstall, run.User, ct, argument);
        run.QnetdInstalled = installed.Output.Contains("qnetd=installed", StringComparison.Ordinal);
        return null;
    }

    /// <summary>Step 2: corosync-qdevice on each node, one by one; the nodes where it was installed are noted for the rollback.</summary>
    private async Task<string?> QDeviceAsync(QDeviceRun run, CancellationToken ct)
    {
        foreach (var node in run.Nodes)
        {
            var done = await HealthFixScript.RunAsync(ssh, run.Datacenter, node, NodeSshCommand.QDeviceInstall, run.User, ct);
            if (done.Output.Contains("qdevice=installed", StringComparison.Ordinal))
                run.Installed.Add(node);
        }

        return null;
    }

    /// <summary>Step 3: pvecm qdevice setup from the first node, then the node keys removed from the host.</summary>
    private async Task<string?> SetupAsync(QDeviceRun run, CancellationToken ct)
    {
        var address = NodeSshRules.QDeviceSetupArgument(run.Address) ?? throw ApiException.InvalidState(Messages.Sante_Fix_TwoNodes_NoIpv4);
        await HealthFixScript.RunAsync(ssh, run.Datacenter, run.Nodes[0], NodeSshCommand.QDeviceSetup, run.User, ct, address);
        run.Done = true;
        await HealthFixScript.RunAsync(ssh, run.Host, NodeSshRules.PbsNode, NodeSshCommand.QnetdRemove, run.User, ct, "keys");
        return null;
    }

    /// <summary>Rollback: corosync-qdevice removed where it was installed, then qnetd (if it was installed) or only the keys removed from the host;
    /// returns what could not be.</summary>
    private async Task<IReadOnlyList<string>> RollbackAsync(QDeviceRun run)
    {
        var steps = new List<(string, Func<Task>)>();
        foreach (var node in run.Installed)
            steps.Add((node, async () => await ssh.RunAsync(run.Datacenter, node, NodeSshCommand.QDeviceUninstall, run.User, static _ => Task.CompletedTask, CancellationToken.None)));
        if (run.KeysPosted)
            steps.Add((run.HostName, async () => await ssh.RunAsync(run.Host, NodeSshRules.PbsNode, NodeSshCommand.QnetdRemove, run.User, static _ => Task.CompletedTask,
                CancellationToken.None, run.QnetdInstalled ? "purge" : "keys")));
        // Each restoration is attempted even if the previous one fails (arming expired, SSH cut); what remains is not passed over in silence.
        return await HealthFixRollback.RunAllAsync(steps, logger);
    }

    /// <summary>State shared by the three steps of one job.</summary>
    private sealed record QDeviceRun(DatacenterRecord Datacenter, DatacenterRecord Host, string HostName, string Address, IReadOnlyList<string> Nodes, AppUser User)
    {
        public bool KeysPosted { get; set; }
        public bool QnetdInstalled { get; set; }
        public bool Done { get; set; }
        public List<string> Installed { get; } = [];

        /// <summary>One step; failed before the end: rollback, then the error with what was restored.</summary>
        public async Task<string?> GuardAsync(TwoNodesQDeviceFix fix, Func<QDeviceRun, CancellationToken, Task<string?>> step, CancellationToken ct)
        {
            try
            {
                return await step(this, ct);
            }
            catch (Exception ex) when (!Done && ex is ApiException or OperationCanceledException)
            {
                var left = await fix.RollbackAsync(this);
                throw ApiException.InvalidState(left.Count == 0
                    ? F(Messages.Sante_Fix_TwoNodes_RolledBack, ex.Message, HostName)
                    : F(Messages.Sante_Fix_TwoNodes_RollbackIncomplete, ex.Message, ObjectList.Block(left)));
            }
        }
    }
}

/// <summary>Rollback of an action: each restoration is attempted, even when the previous one failed (arming expired, SSH cut).</summary>
internal static class HealthFixRollback
{
    /// <summary>Runs all the steps; returns the labels of those that failed (none: everything is restored as before).</summary>
    public static async Task<IReadOnlyList<string>> RunAllAsync(IEnumerable<(string Label, Func<Task> Step)> steps, ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(steps);
        var left = new List<string>();
        foreach (var (label, step) in steps)
        {
            try
            {
                await step();
            }
            catch (Exception ex)
            {
                // No cancellation token is passed to the steps: even an exceeded SSH timeout (TaskCanceledException) lets the following ones run.
                logger?.LogWarning(ex, "Retour arrière : {Step} non remis comme avant", label);
                left.Add(label);
            }
        }

        return left;
    }
}
