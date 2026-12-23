using Entities.Models;
using Entities.Resources;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>
///     Assembly of the "The whole cluster" simulation (pure core, tested): one row for the datacenter (operation in progress,
///     quorum, Ceph, arming), one per server (offline, skipped, checks of its maintenance, step of the migration plan), and the
///     verdict "It passes" or "Blocked: reason".
/// </summary>
public static class ClusterSimulationRules
{
    /// <summary>
    ///     Datacenter row: blocked by the reason from the preview (operation in progress, quorum, Ceph); otherwise a warning from its checks
    ///     in warning or from a datacenter that is not armed (arming will be requested at launch); otherwise "armed", with the guards read named
    ///     when the preview has any.
    /// </summary>
    public static ClusterSimulationLineDto Datacenter(bool armed, string? blocked, IReadOnlyList<MaintenanceCheckDto> checks)
    {
        ArgumentNullException.ThrowIfNull(checks);
        if (blocked is not null)
            return Line(Messages.ClusterSimulation_Datacenter, null, MaintenanceCheckStatus.Blocking, blocked);
        var warnings = checks.Where(c => c.Status == MaintenanceCheckStatus.Warning).Select(c => c.Message).ToList();
        if (!armed)
            warnings.Add(Messages.ClusterSimulation_NotArmed);
        return warnings.Count > 0
            ? Line(Messages.ClusterSimulation_Datacenter, null, MaintenanceCheckStatus.Warning, warnings[0])
            : Line(Messages.ClusterSimulation_Datacenter, null, MaintenanceCheckStatus.Ok, checks.Count > 0 ? Messages.ClusterSimulation_ArmedChecked : Messages.ClusterSimulation_Armed);
    }

    /// <summary>
    ///     Row of a server: offline, blocked; skipped (up to date for "Update", already restarted for "Restart"); unreadable
    ///     (<paramref name="error" />), blocked; otherwise the reason that would block its maintenance (VMs that cannot leave: the question
    ///     asked at launch, as a warning), its impossible plan step, its warnings; otherwise the number of VMs to move.
    /// </summary>
    public static ClusterSimulationLineDto Server(ClusterMaintenanceAction action, ClusterUpdateNodeDto node, MaintenancePreviewDto? preview,
        ClusterPlanStepDto? step, string? error = null)
    {
        ArgumentNullException.ThrowIfNull(node);
        var name = node.Node;
        if (!node.Online)
            return Line(name, name, MaintenanceCheckStatus.Blocking, Messages.ClusterSimulation_Offline);
        if (!ClusterMaintenanceActions.ToDo(action, node))
        {
            var reason = action == ClusterMaintenanceAction.Reboot ? Messages.ClusterSimulation_Rebooted : Messages.ClusterSimulation_UpToDate;
            return Line(name, name, MaintenanceCheckStatus.Ok, reason) with { Passed = true };
        }

        if (error is not null)
            return Line(name, name, MaintenanceCheckStatus.Blocking, F(Messages.ClusterSimulation_Unreadable, error));
        return Verdict(name, preview, step, stuckAsks: true);
    }

    /// <summary>
    ///     Outcome of a server's maintenance from its preview, shared by the cluster and the single node: the refusal of the launch (VMs that
    ///     cannot leave: question asked at the cluster launch, <paramref name="stuckAsks" />; refusal for a single node, like
    ///     "Launch"), its impossible plan step, its warnings; otherwise the number of VMs to move.
    /// </summary>
    private static ClusterSimulationLineDto Verdict(string name, MaintenancePreviewDto? preview, ClusterPlanStepDto? step, bool stuckAsks)
    {
        // An impossible plan step grays out "Launch" and the launch refuses it (ClusterPlan_Refused); the
        // question about stuck VMs is no longer asked at this stage, the test says so just like the plan.
        var impossible = step is { Verdict: ClusterPlanVerdict.Impossible };
        if (preview?.Blocked is { } blocked)
        {
            var asked = stuckAsks && MaintenancePlanner.BlockedByStuckGuests(preview.Checks, blocked);
            if (!asked)
                return Line(name, name, MaintenanceCheckStatus.Blocking, blocked);
            if (!impossible)
                return Line(name, name, MaintenanceCheckStatus.Warning, F(Messages.ClusterSimulation_GuestsAsked, blocked)) with { Asks = true };
        }

        if (step is { Verdict: ClusterPlanVerdict.Impossible })
            return Line(name, name, MaintenanceCheckStatus.Blocking, ClusterPlanQuestionRules.Question(step) ?? step.Reason ?? Messages.ClusterPlan_Unreadable);
        var warnings = (preview?.Checks ?? []).Where(c => c.Status == MaintenanceCheckStatus.Warning).Select(c => c.Message).ToList();
        if (step is { Verdict: ClusterPlanVerdict.Reserve, Reason: { } reserve })
            warnings.Insert(0, reserve);
        if (warnings.Count > 0)
            return Line(name, name, MaintenanceCheckStatus.Warning, warnings[0]);
        var leaving = step?.Leaving ?? preview?.Guests.Count(g => g.Migratable) ?? 0;
        return Line(name, name, MaintenanceCheckStatus.Ok, leaving > 0 ? F(Messages.ClusterSimulation_Leaving, leaving) : Messages.ClusterSimulation_NothingToMove);
    }

    /// <summary>
    ///     "Validate" for a single node: the same checks as "Launch", without writing anything. Verdict drawn from the datacenter
    ///     (arming, other maintenance in progress: <paramref name="refusal" />) and from the outcome of the node (<see cref="Verdict" />, the very
    ///     refusal of the launch); below, each check and each VM that cannot leave with its reason and what will happen to it.
    /// </summary>
    /// <remarks>
    ///     The node is named only once ("Blocked: reason", the reason already names it); the rows without
    ///     a problem are only the checks (neither "Datacenter: armed" nor "N VMs to move"), so that "N checks without a problem"
    ///     counts like the plan's verdict. Node that stays on (<paramref name="nodeGoesDown" /> false): a VM without a choice stays, it does not block.
    ///     The reason for a refusal is given only by the title, a warning under the name of its check, and the title
    ///     "It passes, with warnings" like the plan's verdict.
    /// </remarks>
    public static ClusterSimulationDto Node(string node, bool armed, string? refusal, MaintenancePreviewDto preview, bool shutdownAll, bool nodeGoesDown = true,
        ClusterSimulationLineDto? arrival = null)
    {
        ArgumentNullException.ThrowIfNull(preview);
        var datacenter = Datacenter(armed, refusal, []);
        var verdict = Verdict(node, preview, null, stuckAsks: false);
        var blocking = verdict.Status == MaintenanceCheckStatus.Blocking;
        // "Update only", no VM leaves: no row per VM, the test gives the plan's verdict. Likewise
        // for "Reintegrate" (without "Evacuate"): nothing leaves, no VM "will not be evacuated".
        var evacuates = preview.Operations == MaintenanceOperations.None || preview.Operations.HasFlag(MaintenanceOperations.Evacuate);
        var listed = !preview.UpdateInPlace && evacuates
            ? preview.Guests.Where(g => g is { Status: "running", HaMoved: false } && (g.Blocker != MaintenanceBlocker.None || g.EjectCd)).ToList()
            : [];
        // "VMs that cannot migrate" and one row per VM would name the same VMs twice; the row per VM, more precise, stays.
        var names = GuestNames(listed);
        // A warning stays under its own name ("Virtualization"), never under that of the node; only the refusal, given by the
        // title, is not repeated further down.
        var checks = preview.Checks.Where(c => !(blocking && c.Message == verdict.Reason) && c.Message.Length > 0 && !RepeatsGuestLines(c, names))
            .Select(c => Line(c.Label, null, c.Status, c.Message) with { Guests = c.Guests, Details = c.Details });
        var guests = listed.Select(g => GuestLine(g, shutdownAll, nodeGoesDown));
        var head = Assemble([datacenter, .. arrival is null ? [] : (ClusterSimulationLineDto[])[arrival], verdict with { Node = null }]);
        // The reason in the title ("Blocked: reason") is given only once: its row goes away; the node keeps a row only if it blocks behind the datacenter.
        var datacenterSaysIt = datacenter.Status == MaintenanceCheckStatus.Blocking;
        var own = new List<ClusterSimulationLineDto>();
        if (datacenter.Status != MaintenanceCheckStatus.Ok && !datacenterSaysIt)
            own.Add(datacenter);
        if (blocking && datacenterSaysIt)
            own.Add(verdict);
        List<ClusterSimulationLineDto> lines = [.. own, .. arrival is null ? [] : (ClusterSimulationLineDto[])[arrival], .. checks, .. guests];
        if (head.Status == MaintenanceCheckStatus.Blocking)
            return head with { Lines = lines };
        // Same title as the plan's verdict: "It passes, with warnings" as soon as one row has a warning.
        var warned = lines.Any(l => l.Status == MaintenanceCheckStatus.Warning);
        return head with
        {
            Lines = lines, Status = warned ? MaintenanceCheckStatus.Warning : MaintenanceCheckStatus.Ok,
            Summary = warned && !lines.Any(l => l.Asks) && !verdict.Asks ? Messages.ClusterSimulation_PassWarnings : head.Summary
        };
    }

    /// <summary>
    ///     "VMs that cannot migrate" check (when it is not the refusal) whose named VMs (badges, or names written in the message for
    ///     "Evacuate") all have their own row already.
    /// </summary>
    /// <summary>
    ///     Does this check merely repeat the VMs of the test result? (The "Check details", collapsed under
    ///     the result, do not name them a 2nd time.)
    /// </summary>
    public static bool RepeatsResultLines(MaintenancePreviewDto preview, MaintenanceCheckDto check)
    {
        ArgumentNullException.ThrowIfNull(preview);
        return RepeatsGuestLines(check, GuestNames(preview.Guests.Where(g => g is { Status: "running", HaMoved: false } && (g.Blocker != MaintenanceBlocker.None || g.EjectCd))));
    }

    /// <summary>Names of the VMs that have their own row, alone and as "name (number)" (as "Shut down during the maintenance" names them).</summary>
    private static HashSet<string> GuestNames(IEnumerable<MaintenanceGuestDto> guests) =>
        guests.SelectMany(g => new[] { g.Name, $"{g.Name} ({g.VmId})" }).ToHashSet(StringComparer.Ordinal);

    private static bool RepeatsGuestLines(MaintenanceCheckDto check, HashSet<string> names)
    {
        var named = check.Guests.Count > 0 ? check.Guests : check.Mentions;
        return check.Code is MaintenancePlanner.NonMigratableCode or "move-tried" or "shutdown-chosen" && check.Status != MaintenanceCheckStatus.Blocking
            && named.Count > 0 && named.All(names.Contains);
    }

    /// <summary>A VM that cannot leave: why, and what will happen to it (blocked: the maintenance does not start).</summary>
    private static ClusterSimulationLineDto GuestLine(MaintenanceGuestDto guest, bool shutdownAll, bool nodeGoesDown)
    {
        var outcome = MaintenanceBlockerRules.Outcome(guest, shutdownAll, nodeGoesDown: nodeGoesDown);
        var why = MaintenanceBlockerRules.Label(guest.EjectCd ? MaintenanceBlocker.LocalCd : guest.Blocker);
        if (guest.BlockerDetail is { Length: > 0 } detail)
            why = Words.Labeled(why, detail);
        // A VM is never "a check without a problem": the fate chosen for it is given for information.
        var status = outcome switch
        {
            MaintenanceBlockerOutcome.Blocks => MaintenanceCheckStatus.Blocking,
            // Shut down by choice: "for information", like the "Shut down during the maintenance" check of the verdict.
            MaintenanceBlockerOutcome.Asked or MaintenanceBlockerOutcome.Tried or MaintenanceBlockerOutcome.StaysPartial => MaintenanceCheckStatus.Warning,
            _ => MaintenanceCheckStatus.Info
        };
        return Line($"{guest.Name} ({guest.VmId})", null, status, $"{why} → {MaintenanceBlockerRules.OutcomeText(outcome)}");
    }

    /// <summary>
    ///     Row of a "Zone by zone" group: its servers restart together, or one after the other with the reason (for
    ///     information: the fallback is safe, it just takes longer).
    /// </summary>
    public static ClusterSimulationLineDto Zone(ClusterZoneDto zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        return new ClusterSimulationLineDto
        {
            Label = F(Messages.Zone_Group, zone.Name, ObjectList.Values(zone.Nodes)),
            Status = zone.Together ? MaintenanceCheckStatus.Ok : MaintenanceCheckStatus.Info,
            Reason = zone.Together ? Messages.Zone_Together
                : zone.Reason is { } reason ? F(Messages.Zone_OneByOneReason, reason) : Messages.Zone_OneByOne
        };
    }

    /// <summary>
    ///     Destination storage of the local disks not chosen for <paramref name="node" />: "Launch" refuses it, the test says so (blocking)
    ///     instead of "It passes".
    /// </summary>
    public static ClusterSimulationLineDto ArrivalMissing(string node, string? chosen = null) =>
        Line(Messages.ClusterSimulation_Arrival, null, MaintenanceCheckStatus.Blocking,
            string.IsNullOrWhiteSpace(chosen) ? F(Messages.ClusterUpdate_ArrivalMissing, node) : F(Messages.ClusterUpdate_ArrivalUnknown, node, chosen.Trim()));

    /// <summary>
    ///     Verdict: the first blocking row ("Blocked: reason (server)"), otherwise "It passes" (warnings included), "All clear, 1 question at launch"
    ///     if the launch will ask any.
    /// </summary>
    public static ClusterSimulationDto Assemble(IReadOnlyList<ClusterSimulationLineDto> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        if (lines.FirstOrDefault(l => l.Status == MaintenanceCheckStatus.Blocking) is { } first)
        {
            return new ClusterSimulationDto
            {
                Status = MaintenanceCheckStatus.Blocking, Lines = lines,
                Summary = first.Node is null ? F(Messages.ClusterSimulation_Blocked, first.Reason) : F(Messages.ClusterSimulation_BlockedOn, first.Node, first.Reason)
            };
        }

        // "It passes" did not say that a step would ask a question at launch.
        var questions = lines.Count(l => l.Asks);
        return new ClusterSimulationDto
        {
            Status = lines.Any(l => l.Status == MaintenanceCheckStatus.Warning) ? MaintenanceCheckStatus.Warning : MaintenanceCheckStatus.Ok,
            Summary = questions > 0 ? Words.Format(questions, Messages.ClusterSimulation_PassAsks_One, Messages.ClusterSimulation_PassAsks_Many) : Messages.ClusterSimulation_Pass,
            Lines = lines
        };
    }

    private static ClusterSimulationLineDto Line(string label, string? node, MaintenanceCheckStatus status, string reason) =>
        new() { Label = label, Node = node, Status = status, Reason = reason };
}
