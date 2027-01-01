using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     "Zone by zone" of the maintenance of the whole cluster: the servers of the same
///     CRUSH location restart together. Only the restart is simultaneous (sending returns control at once): check, prepare,
///     empty, update, verify and bring back stay one server at a time, interleaved. A single "{zone}: Restart" subtask
///     per group: each server empty, ONE guard for the whole group (<see cref="ClusterZoneRules.Guard" />), the MDS, the restarts
///     sent one after the other, then the stop and the return of each one awaited. No restart of the group is sent without the guard passed
///     in the same subtask (precondition: on failure, the rest is not run, "continue anyway" moves to the next subtask).
/// </summary>
internal sealed partial class MaintenanceService
{
    /// <summary>
    ///     Steps of "{zone}: Restart", computed on its turn. First a decision specific to each server (not requested, not required, nothing
    ///     installed; resume: restart already sent, only its return is awaited), as for a single server; then, for those that
    ///     restart: empty node for each, the group guard, the MDS, the restart of each, its stop, its return. A skipped server
    ///     (up to date), without maintenance (checks failed) or set aside does not appear in it: fewer servers stopped than planned.
    /// </summary>
    private async Task<IReadOnlyList<JobStep>> PlanZoneRebootAsync(ClusterZoneGroup zone, IReadOnlyList<ClusterServer> servers, CancellationToken ct)
    {
        var steps = new List<JobStep>();
        var going = new List<MaintenanceRun>();
        foreach (var server in servers)
        {
            if (server.Passed || server.Run is not { } run || !run.Operations.HasFlag(MaintenanceOperations.Reboot) || LeftAloneSkips(run, MaintenanceOperations.Reboot))
                continue;
            // A decision without a server name ("Restart") gets it in front: the subtask carries several.
            if (await RebootInsteadAsync(run, ct) is { } instead)
                steps.AddRange(instead.Select(s => s.Label.Contains(run.Node, StringComparison.Ordinal) ? s : s with { Label = F(Messages.ClusterUpdate_Phase, run.Node, s.Label) }));
            else
                going.Add(run);
        }

        if (going.Count == 0)
            return steps;
        var together = new ClusterZoneGroup(zone.Name, [.. going.Select(r => r.Node)]);
        var state = new ZoneGuardState();
        steps.AddRange(going.Select(ZoneEmptyStep));
        steps.Add(ZoneGuardStep(together, going, state));
        steps.AddRange(MdsFailSteps(going[0], together.Name, together.Nodes, () => state.Stop));
        steps.AddRange(going.Select(run => ZoneRebootStep(together, going, run, state)));
        steps.AddRange(going.Select(run => WithScreen(run, WaitStoppedStep(run))));
        steps.AddRange(going.SelectMany(ReturnSteps));
        return steps;
    }

    /// <summary>
    ///     "Empty node" of a server of the group (<see cref="EmptyNodeStep" />). "Do not touch this node, go to the next one" becomes there a
    ///     failure of the precondition: passed without failure, it would stop the subtask silently, leaving the other servers of the group
    ///     updated but not restarted; there, the rest is suspended and the person decides (retry, continue without restarting the
    ///     group, interrupt). The server stays "set aside" for its next actions.
    /// </summary>
    private JobStep ZoneEmptyStep(MaintenanceRun run)
    {
        var empty = EmptyNodeStep(run);
        return new JobStep(empty.Label, async (context, token) =>
        {
            try
            {
                return await empty.Run!(context, token);
            }
            catch (JobStepSkippedException)
            {
                throw ApiException.InvalidState(F(Messages.Zone_LeftAlone, run.Node));
            }
        }) { Guard = true };
    }

    /// <summary>
    ///     Restart of a server of the group (<see cref="RebootStep" />). A failed send in the group expires the guard: replayed ("Fixed,
    ///     try again", sometimes much later, a server of the group already gone or back), no restart is sent again without the guard
    ///     read again right then for the servers not yet gone, with the same wait; if it does not pass, it is not sent.
    /// </summary>
    private JobStep ZoneRebootStep(ClusterZoneGroup zone, IReadOnlyList<MaintenanceRun> runs, MaintenanceRun run, ZoneGuardState state)
    {
        var reboot = RebootStep(run);
        return new JobStep(reboot.Label, async (context, token) =>
        {
            if (state.Stale)
            {
                List<MaintenanceRun> left = [.. runs.Where(r => !state.Sent.Contains(r.Node))];
                var group = new ClusterZoneGroup(zone.Name, [.. left.Select(r => r.Node)]);
                await GuardLoopAsync(run, zone.Name, ct => ReadZoneGuardAsync(group, left, state, ct), context, token);
                state.Stale = false;
            }

            try
            {
                var result = await reboot.Run!(context, token);
                state.Sent.Add(run.Node);
                return result;
            }
            catch (JobManualActionRequiredException)
            {
                // Restart refused (403) then done by hand: the server has gone, the guard of the next ones remains valid.
                state.Sent.Add(run.Node);
                throw;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                state.Stale = true;
                throw;
            }
        }) { Guard = true };
    }

    /// <summary>Guard of the whole group, just before the restarts: the same wait as the guard of a node (<see cref="GuardLoopAsync" />).</summary>
    private JobStep ZoneGuardStep(ClusterZoneGroup zone, IReadOnlyList<MaintenanceRun> runs, ZoneGuardState state) =>
        new(F(Messages.Zone_Step_Guard, zone.Name), (context, token) => GuardLoopAsync(runs[0], zone.Name, ct => ReadZoneGuardAsync(zone, runs, state, ct), context, token))
        {
            Guard = true
        };

    /// <summary>
    ///     Reading of the guard of a group: quorum without all its servers (votes read again), Ceph readable and healthy, then its answer for their
    ///     OSDs and monitors together (always asked: for a group, not read means no, and "Continue without the Ceph guards" does not
    ///     apply), each server empty. A failed read does not pass.
    /// </summary>
    private async Task<GuardCheck> ReadZoneGuardAsync(ClusterZoneGroup zone, IReadOnlyList<MaintenanceRun> runs, ZoneGuardState state, CancellationToken ct)
    {
        var datacenter = runs[0].Datacenter;
        try
        {
            state.Stop = null;
            inventory.Invalidate(datacenter.Id);
            var nodes = await inventory.GetNodesAsync(datacenter, ct);
            var reader = clients.CreateReader(datacenter);
            var (quorum, votes) = await ClusterFacts.ReadQuorumVotesAsync(reader, maintenances.ForQuorum(datacenter.Id, nodes, zone.Nodes), ct);
            var breaks = QuorumRules.GroupLossBreaksQuorum(votes, zone.Nodes, quorum.QDevice);
            // Ceph still required: a group only exists through its CRUSH locations. A maintenance that never read it (checks
            // refused then "continue anyway") or an "absent" reading does not set it aside: not read, the guard does not pass.
            (MaintenanceCheckStatus Status, string Message)? ceph = null;
            string? cephError = null;
            ClusterSeverity? severity = null;
            CephStopReading? stop = null;
            var snapshot = await CephReader.ReadAsync(reader, nodes, CephParts.Status, ct);
            foreach (var run in runs)
                run.SeeCeph(snapshot);
            if (snapshot.Installed)
            {
                var (health, osds, pgs) = (CephStatusParser.Health(snapshot.Status), CephStatusParser.Osds(snapshot.Status), CephStatusParser.Pgs(snapshot.Status));
                ceph = MaintenancePlanner.CephPrecheck(health, CephStatusParser.Checks(snapshot.Status), pgs, osds, nodeGoesDown: true);
                severity = GuardWatch.Measure(breaks == true, health, osds, pgs);
                if (breaks == false && ceph.Value.Status != MaintenanceCheckStatus.Blocking)
                    state.Stop = stop = await CephStopAsync(datacenter, zone.Nodes, ct, always: true);
            }
            else
                cephError = snapshot.Error;

            var running = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var run in runs)
                running[run.Node] = (await RunningOnNodeAsync(run, ct)).Count;
            var (status, message) = ClusterZoneRules.Guard(zone, quorum, breaks, cephPresent: true, ceph, cephError, stop, running);
            return new GuardCheck(status, message, new GuardReading(status != MaintenanceCheckStatus.Blocking, breaks == true, severity));
        }
        catch (ApiException ex)
        {
            // Cluster unreadable for a moment: no measure, the wait continues (only the deadline applies).
            return new GuardCheck(MaintenanceCheckStatus.Blocking, F(Messages.Maintenance_Check_CephUnreadable, ex.Message), new GuardReading(false, false, null));
        }
    }

    /// <summary>
    ///     State of the guard of a group, shared by its steps: the last answer from Ceph (the MDS failover uses it), the servers
    ///     whose restart has been sent, and the guard expired by a failed send (to be read again before any new send).
    /// </summary>
    private sealed class ZoneGuardState
    {
        public CephStopReading? Stop { get; set; }
        public HashSet<string> Sent { get; } = new(StringComparer.Ordinal);
        public bool Stale { get; set; }
    }
}
