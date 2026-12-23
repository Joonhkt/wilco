using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Exceptions;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     Active MDS handed over to a standby before a node stops ("ceph mds fail"): CephFS does not
///     pause while Ceph notices the loss of the MDS.
/// </summary>
internal sealed partial class MaintenanceService
{
    /// <summary>
    ///     Step placed just after the quorum / Ceph guard, in front of the node restart or shutdown: never started if the guard did not
    ///     pass (failed precondition, the rest of the subtask is not started). Nothing without Ceph, with the Ceph guards set aside or the setting
    ///     "maintenance.ceph.mds-bascule" off. It never fails: without a standby, without a key or with a refused command, it says so and the
    ///     node stops as before (Ceph then fails over on its own, after its delay).
    /// </summary>
    private IEnumerable<JobStep> MdsFailSteps(MaintenanceRun run) => MdsFailSteps(run, run.Node, [run.Node], () => run.CephStop);

    /// <summary>The same step for a "Zone by zone" group: the active MDSs of all its servers, after the group guard.</summary>
    /// <param name="run">Maintenance of the node (or of the first server of the group): its datacenter, its requester, its Ceph guards.</param>
    /// <param name="name">What is going to stop: the node, or the group.</param>
    /// <param name="nodes">Its nodes.</param>
    /// <param name="read">Last Ceph answer read by the guard (null: re-read).</param>
    private IEnumerable<JobStep> MdsFailSteps(MaintenanceRun run, string name, IReadOnlyList<string> nodes, Func<CephStopReading?> read)
    {
        if (cephStop is null || !run.CephGuarded || !settings.GetBoolean(MaintenanceCephStopSettings.MdsHandOver) || !MaintenancePlanner.MdsStepWanted(run.SurveyCephStop))
            yield break;
        yield return new JobStep(F(Messages.Maintenance_Mds_Step, name), (context, token) => MdsFailAsync(run, name, nodes, read, context, token));
    }

    private async Task<string?> MdsFailAsync(MaintenanceRun run, string name, IReadOnlyList<string> nodes, Func<CephStopReading?> read, JobStepContext context,
        CancellationToken ct)
    {
        // Active MDSs and standbys: the answer just read by the guard, otherwise re-read (guard without the question to Ceph).
        var reading = read() ?? await CephStopAsync(run.Datacenter, nodes, ct, always: true);
        var plan = MaintenancePlanner.MdsHandOver(name, reading);
        if (plan.Warning)
            context.Warn(plan.Message);
        else if (plan.Names.Count == 0)
            await context.ReportAsync(plan.Message);
        if (plan.Names.Count == 0)
            return null;

        // From a node that is going to stop if it is reached by the key (it carries Ceph), otherwise from another online node that is reached.
        var joined = await ssh.IsReadyAsync(ct) ? await ssh.JoinedAsync(run.Datacenter.Id, ct) : null;
        var online = (await inventory.GetNodesAsync(run.Datacenter, ct)).Where(n => n.Online).Select(n => n.Name).ToList();
        var from = joined is null ? null
            : online.Where(joined.ContainsKey).OrderBy(n => !nodes.Contains(n, StringComparer.Ordinal)).ThenBy(n => n, StringComparer.Ordinal).FirstOrDefault();
        // Names built by NodeSshRules.CephDaemonArgument (MaintenancePlanner.MdsHandOver): the only arguments sent.
        foreach (var mds in plan.Names)
        {
            if (from is null)
            {
                // Without the SSH key: as before, Ceph fails over on its own when the node stops (an information, not a warning).
                await context.ReportAsync(F(Messages.Maintenance_Mds_NotDone, mds, Messages.Maintenance_Mds_NoKey, name));
                continue;
            }

            try
            {
                var result = await ssh.RunAsync(run.Datacenter, from, NodeSshCommand.CephMdsFail, run.User, context.AppendOutputAsync, ct, mds);
                if (result.Success)
                    await context.ReportAsync(F(Messages.Maintenance_Mds_Done, mds, Messages.Maintenance_Mds_Standby));
                else
                    context.Warn(F(Messages.Maintenance_Mds_NotDone, mds, (result.Error ?? result.Tail ?? "?").TrimEnd('.', ' '), name));
            }
            catch (ApiException ex)
            {
                // Refusal from the veto or the connector, node address not found: the step never fails, Ceph will fail over on its own.
                logger.LogWarning(ex, "MDS {Mds} non passé à un secours avant l'arrêt de {Node}", mds, name);
                context.Warn(F(Messages.Maintenance_Mds_NotDone, mds, ex.Message.TrimEnd('.', ' '), name));
            }
        }

        return null;
    }

}
