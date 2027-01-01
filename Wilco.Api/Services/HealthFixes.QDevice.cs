using Entities.Constants;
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
///     if it was installed, keys removed) and stop. Once the setup was sent, corosync.conf is read before saying that the cluster did not
///     change, and nothing is uninstalled as long as the device may be declared there. A host serves one cluster at a time, up to the end of the
///     rollback: qnetd and the keys of the other cluster would go with those of the run that fails. Only the PBS servers that the person may
///     operate are offered, and none that is a VM of this cluster (it would go down with its node, with the vote it brings). Never done on its
///     own. Docker hosts are not offered (qnetd would ask for root through sudo there): to be revisited.
/// </summary>
internal sealed class TwoNodesQDeviceFix(IInventoryService inventory, IPbsServerRepository pbsServers, NodeSshService ssh, IProxmoxClientFactory clients,
    IJobRunner jobs, IAccessContext access, INetworkService network, MaintenanceRegistry maintenances, ILogger<TwoNodesQDeviceFix>? logger = null) : IHealthFix
{
    public IReadOnlyCollection<string> Checks { get; } = [HealthCheckIds.TwoNodes];
    public bool IsSafeAuto => false;
    public bool IsDeletion => false;

    /// <summary>Host (PBS) taken by a job, until it is finished; null while it is being launched.</summary>
    private readonly Dictionary<string, string?> _Taken = new(StringComparer.Ordinal);

    /// <summary>What the dialog and the launch read: the offered hosts, and the running VMs whose address is unknown (none can be compared).</summary>
    private sealed record Reading(DatacenterRecord Datacenter, IReadOnlyList<string> Nodes, IReadOnlyList<(HealthFixQHostDto Dto, DatacenterRecord? Record)> Hosts,
        IReadOnlyList<string> WithoutAddress);

    /// <summary>
    ///     Offered hosts (PBS that the person may operate, like on its page): reached by the key with an IPv4 address that no VM of the cluster
    ///     carries, otherwise the reason that greys it.
    /// </summary>
    private async Task<Reading> ReadAsync(HealthFixContext context, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(context.TargetId, ct);
        var nodes = (await inventory.GetNodesAsync(datacenter, ct)).Where(n => n.Online).Select(n => n.Name).Order(StringComparer.Ordinal).ToList();
        var joined = (await ssh.GetStatusAsync(ct)).Hosts.Where(h => h.Kind == EndpointKind.Pbs).ToDictionary(h => h.DatacenterId, StringComparer.Ordinal);
        var right = PbsHealthReader.Right;
        var operate = access.Scope(right.Function);
        var operates = access.Scope(Capabilities.Pbs).IsEverything
                        && right.Roles.Split(',').Any(role => context.User.Roles.Contains(role, StringComparer.Ordinal));
        IReadOnlyList<DatacenterRecord> allowed = operates ? (await pbsServers.GetAllAsync(ct)).Where(p => operate.CoversPbs(p.Id)).OrderBy(p => p.Name, StringComparer.Ordinal).ToList() : [];
        IReadOnlyList<NetworkGuestFacts>? guests = allowed.Count == 0 ? [] : await GuestsAsync(datacenter, context.Light, ct);
        var hosts = new List<(HealthFixQHostDto, DatacenterRecord?)>();
        foreach (var pbs in allowed)
        {
            var address = joined.TryGetValue(pbs.Id, out var host) ? host.Address : "";
            var blocker = host is null ? Messages.Sante_Fix_TwoNodes_NoKey
                : NodeSshRules.QDeviceSetupArgument(address) is null ? Messages.Sante_Fix_TwoNodes_NoIpv4
                : guests is null ? Messages.Sante_Fix_TwoNodes_GuestsUnread
                : ClusterPowerRules.WilcoGuest(address, guests.Select(g => (g.VmId, g.Name, g.Ips))) is { } inside ? F(Messages.Sante_Fix_TwoNodes_InsideCluster, inside)
                : null;
            hosts.Add((new HealthFixQHostDto(pbs.Id, pbs.Name, "PBS", address, blocker), blocker is null ? pbs : null));
        }

        return new Reading(datacenter, nodes, hosts,
            [.. (guests ?? []).Where(g => g is { Running: true, Ips.Count: 0 }).OrderBy(g => g.VmId).Select(g => $"{g.Name} ({g.VmId})")]);
    }

    /// <summary>
    ///     VMs of the cluster with their addresses, from the last reading of the Network report (read again when it is not reliable, except for
    ///     the light line of the page). Null: addresses unreadable, nothing proves that a host is outside.
    /// </summary>
    private async Task<IReadOnlyList<NetworkGuestFacts>?> GuestsAsync(DatacenterRecord datacenter, bool light, CancellationToken ct)
    {
        if (light)
            return network.LatestFacts(datacenter.Id)?.Guests ?? [];
        try
        {
            return (await network.GetSureFactsAsync(datacenter, ct)).Guests;
        }
        catch (ApiException ex)
        {
            logger?.LogDebug("QDevice de {Datacenter} : adresses des VM illisibles ({Message})", datacenter.Name, ex.Message);
            return null;
        }
    }

    public async Task<HealthFixDiagnosis> DiagnoseAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var read = await ReadAsync(context, ct);
        var first = read.Hosts.FirstOrDefault(h => h.Record is not null);
        // A VM without a known address could be the host itself: said before the launch, next to the choice.
        var cause = first.Record is null || context.Light || read.WithoutAddress.Count == 0
            ? Messages.Sante_Fix_TwoNodes_Cause
            : ObjectList.Lines([Messages.Sante_Fix_TwoNodes_Cause, F(Messages.Sante_Fix_TwoNodes_GuestsNoAddress, ObjectList.Block(read.WithoutAddress))]);
        return new HealthFixDiagnosis(cause, Messages.Sante_Fix_TwoNodes_Gesture, "bi-hdd-network", first.Dto?.Name,
            first.Record is null ? Messages.Sante_Fix_TwoNodes_Missing : null, Shown: first.Dto?.Id,
            QDevice: new HealthFixQDeviceDto([.. read.Hosts.Select(h => h.Dto)], read.Nodes));
    }

    public async Task<OperationResult> ApplyAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var (datacenter, nodes, hosts, _) = await ReadAsync(context, ct);
        // The host comes from the dialog (Shown): only an offered and reachable host, never a free address.
        var chosen = hosts.FirstOrDefault(h => string.Equals(h.Dto.Id, context.Shown, StringComparison.Ordinal));
        if (chosen.Record is not { } pbs)
            throw ApiException.Validation(chosen.Dto?.Blocker is { } reason ? F(Messages.Sante_Fix_TwoNodes_HostBlocked, chosen.Dto.Name, reason)
                : Messages.Sante_Fix_TwoNodes_HostRefused);
        if (nodes.Count != 2)
            throw ApiException.Conflict(Messages.Sante_Fix_Changed);
        // The votes of the cluster change: never next to a maintenance, a full stop, a node added or removed.
        using var reserved = maintenances.Reserve(datacenter);
        if (jobs.GetRecent().FirstOrDefault(j => j.DatacenterId == datacenter.Id && !j.IsFinished && ClusterNodeOpsRules.Conflicts(j.Tool)) is { } running)
            throw ApiException.Conflict(F(Messages.ClusterPower_Busy, running.Title), JobRules.PagePath(running.Id));
        await clients.EnsureArmedAsync(datacenter, context.User, OperationCodes.ForTool(ToolIds.QDeviceAdd), ct);
        await clients.EnsureArmedAsync(pbs, context.User, OperationCodes.ForTool(ToolIds.QDeviceAdd), ct);
        var run = new QDeviceRun(datacenter, pbs, chosen.Dto.Name, chosen.Dto.Address, nodes, context.User);
        var steps = new List<JobStep>
        {
            new(F(Messages.Sante_Fix_TwoNodes_Step1, chosen.Dto.Name), async (_, token) => await run.GuardAsync(this, QnetdAsync, token)) { Guard = true },
            new(F(Messages.Sante_Fix_TwoNodes_Step2, string.Join(", ", nodes)), async (_, token) => await run.GuardAsync(this, QDeviceAsync, token)) { Guard = true },
            new(Messages.Sante_Fix_TwoNodes_Step3, async (_, token) => await run.GuardAsync(this, SetupAsync, token)) { Guard = true },
            // Job stopped between two steps: what is already in place does not stay behind.
            new(Messages.Sante_Fix_TwoNodes_Step4, async (step, _) => await run.CloseAsync(this, step)) { Closing = true, Always = true }
        };
        var title = F(Messages.Sante_Fix_TwoNodes_Job, chosen.Dto.Name);
        Take(pbs.Id, title);
        try
        {
            var job = await jobs.StartAsync(ToolIds.QDeviceAdd, title, datacenter, context.User, steps, 1, "/health");
            lock (_Taken)
                _Taken[pbs.Id] = job.Id;
            return new OperationResult { Job = job, OperationNumber = job.OperationNumber };
        }
        catch
        {
            lock (_Taken)
                _Taken.Remove(pbs.Id);
            throw;
        }
    }

    /// <summary>Takes the host for one job; refused while the one of another cluster (its rollback included) is not finished.</summary>
    private void Take(string pbsId, string title)
    {
        lock (_Taken)
        {
            if (_Taken.TryGetValue(pbsId, out var jobId) && (jobId is null || jobs.Get(jobId) is { IsFinished: false }))
                throw ApiException.Conflict(F(Messages.ClusterPower_Busy, title), jobId is null ? "" : JobRules.PagePath(jobId));
            _Taken[pbsId] = null;
        }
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
        run.SetupSent = true;
        await HealthFixScript.RunAsync(ssh, run.Datacenter, run.Nodes[0], NodeSshCommand.QDeviceSetup, run.User, ct, address);
        run.Done = true;
        await HealthFixScript.RunAsync(ssh, run.Host, NodeSshRules.PbsNode, NodeSshCommand.QnetdRemove, run.User, ct, "keys");
        return null;
    }

    /// <summary>
    ///     Does the cluster still declare the QDevice? Read in corosync.conf (shared by the nodes), on the first node that answers; null: read
    ///     nowhere.
    /// </summary>
    private async Task<bool?> DeclaredAsync(QDeviceRun run)
    {
        foreach (var node in run.Nodes)
        {
            try
            {
                var read = await ssh.RunAsync(run.Datacenter, node, NodeSshCommand.CorosyncConfRead, run.User, static _ => Task.CompletedTask, CancellationToken.None);
                if (read.Success && QuorumFixRules.DeclaresQDevice(read.Output) is { } declared)
                    return declared;
            }
            catch (Exception ex) when (ex is ApiException or OperationCanceledException)
            {
                logger?.LogWarning(ex, "Retour arrière du QDevice : corosync.conf illisible sur {Node}", node);
            }
        }

        return null;
    }

    /// <summary>Rollback: corosync-qdevice removed where it was installed, then qnetd (if it was installed) or only the keys removed from the host;
    /// returns what could not be, and the QDevice that the cluster still declares (or that nothing proves gone) once its setup was sent: the
    /// packages then stay, the vote it expects and "pvecm qdevice remove" need them.</summary>
    private async Task<IReadOnlyList<string>> RollbackAsync(QDeviceRun run)
    {
        run.RolledBack = true;
        var declared = run.SetupSent ? await DeclaredAsync(run) : false;
        var steps = new List<(string, Func<Task>)>();
        foreach (var node in declared == false ? run.Installed : [])
            steps.Add((node, () => ssh.RunAsync(run.Datacenter, node, NodeSshCommand.QDeviceUninstall, run.User, static _ => Task.CompletedTask, CancellationToken.None)));
        if (run.KeysPosted)
            steps.Add((run.HostName, () => ssh.RunAsync(run.Host, NodeSshRules.PbsNode, NodeSshCommand.QnetdRemove, run.User, static _ => Task.CompletedTask,
                CancellationToken.None, run.QnetdInstalled && declared == false ? "purge" : "keys")));
        // Each restoration is attempted even if the previous one fails (arming expired, SSH cut); what remains is not passed over in silence.
        var left = await HealthFixRollback.RunAllAsync(steps, logger);
        return declared == false ? left
            : [F(declared is null ? Messages.Sante_Fix_TwoNodes_MaybeDeclared : Messages.Sante_Fix_TwoNodes_StillDeclared, run.Nodes[0]), .. left];
    }

    /// <summary>State shared by the three steps of one job.</summary>
    private sealed record QDeviceRun(DatacenterRecord Datacenter, DatacenterRecord Host, string HostName, string Address, IReadOnlyList<string> Nodes, AppUser User)
    {
        public bool KeysPosted { get; set; }
        public bool QnetdInstalled { get; set; }

        /// <summary>"pvecm qdevice setup" was sent: whatever its answer, it may have written the QDevice in the cluster.</summary>
        public bool SetupSent { get; set; }

        public bool Done { get; set; }
        public bool RolledBack { get; set; }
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
                throw ApiException.InvalidState(Outcome(ex.Message, left));
            }
        }

        /// <summary>End of the job: not finished and not undone yet (stopped between two steps), undone now.</summary>
        public async Task<string?> CloseAsync(TwoNodesQDeviceFix fix, JobStepContext step)
        {
            if (Done || RolledBack || (!KeysPosted && Installed.Count == 0))
                return null;
            var left = await fix.RollbackAsync(this);
            var outcome = Outcome("", left);
            if (left.Count > 0)
                throw ApiException.InvalidState(outcome);
            await step.ReportAsync(outcome);
            return null;
        }

        private string Outcome(string reason, IReadOnlyList<string> left) => (left.Count == 0
            ? F(Messages.Sante_Fix_TwoNodes_RolledBack, reason, HostName)
            : F(Messages.Sante_Fix_TwoNodes_RollbackIncomplete, reason, ObjectList.Block(left))).TrimStart();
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
                var task = step();
                await task;
                // A command that the node refuses throws nothing: its answer says it.
                if (task is Task<NodeSshRun> { Result: { Success: false } refused })
                {
                    logger?.LogWarning("Retour arrière : {Step} non remis comme avant ({Reason})", label, refused.Error);
                    left.Add(label);
                }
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
