using System.Collections.Concurrent;
using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Services;

/// <summary>
///     Health items "No more room for a new kernel" and "Installed kernels" ("No space
///     left" when installing a kernel): one per online node, read by "boot-facts" (SSH key, 4 nodes at a time). Without a key:
///     no item and no "check not done"; an unreadable node: nothing (Debug log).
/// </summary>
internal sealed class NodeBootHealthContribution(
    INodeBootService boot,
    NodeSshService ssh,
    IInventoryService inventory,
    ISettingsService settings,
    ILogger<NodeBootHealthContribution> logger) : IHealthContribution
{
    public string Name => Messages.Sante_Check_Boot;

    public async Task CheckDatacenterAsync(DatacenterRecord dc, HealthService.AddFinding add, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dc);
        ArgumentNullException.ThrowIfNull(add);
        // A single "boot-facts" reading per node (kept) serves the kernels and the ZFS ARC.
        var bootOn = settings.GetBoolean(BootSettings.Enabled);
        var arcOn = settings.GetBoolean(ZfsArcSettings.Enabled);
        if (!(bootOn || arcOn) || !await ssh.IsReadyAsync(ct))
            return;
        var nodes = (await inventory.GetNodesAsync(dc, ct)).Where(n => n.Online).Select(n => n.Name).ToList();
        var read = new ConcurrentBag<NodeBootFacts>();
        // Script version of each node: a kept reading made by another script (updated since) is read again, the ARC arrives right away.
        var scripts = await ssh.JoinedAsync(dc.Id, ct);
        await Parallel.ForEachAsync(nodes, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct }, async (node, token) =>
        {
            var (facts, error) = await boot.NodeAsync(dc, node, token, script: scripts.GetValueOrDefault(node));
            if (facts is not null)
                read.Add(facts);
            else
                logger.LogDebug("Démarrage de {Node} ({Datacenter}) non lu : {Error}", node, dc.Name, error?.ToString());
        });

        var minMb = settings.GetInteger(BootSettings.MinFreeMb);
        var maxKernels = (int)settings.GetInteger(BootSettings.MaxKernels);
        var policy = ZfsArcSettings.Policy(settings.GetInteger);
        foreach (var facts in read.OrderBy(f => f.Node, StringComparer.Ordinal))
        {
            var node = facts.Node;
            var link = AppLinks.Node(dc.Id, node);
            if (arcOn && facts.Zfs is { } arc && ZfsArcRules.Alert(arc, policy))
                add(new HealthService.AlertId(HealthCheckIds.NodeZfsArc, node), HealthSeverity.Warning, () => Messages.Sante_Category_Hosts,
                    () => ZfsArcFix.Title(node, arc), () => string.Format(CultureInfo.CurrentCulture, Messages.Health_ZfsArc_Detail, ZfsArcRules.ProposedGib(arc, policy)), link);
            if (!bootOn)
                continue;
            Func<IReadOnlyList<HealthItemDto>> items = () => [.. KernelPurgeFix.Labels(facts).Select(k => new HealthItemDto { Label = k, Link = link })];
            if (NodeBootRules.Short(facts, minMb).Count > 0)
                add(new HealthService.AlertId(HealthCheckIds.NodeBootSpace, node), NodeBootRules.IsCritical(facts, minMb) ? HealthSeverity.Critical : HealthSeverity.Warning,
                    () => Messages.Sante_Category_Hosts, () => string.Format(CultureInfo.CurrentCulture, Messages.Health_Boot_Space, node),
                    () => NodeBootRules.SpaceDetail(facts, minMb), link, items);
            else if (NodeBootRules.TooMany(facts, maxKernels))
                add(new HealthService.AlertId(HealthCheckIds.NodeKernels, node), HealthSeverity.Info, () => Messages.Sante_Category_Hosts,
                    () => string.Format(CultureInfo.CurrentCulture, Messages.Health_Boot_Kernels, node, NodeBootRules.KernelCount(facts)),
                    () => string.Format(CultureInfo.CurrentCulture, Messages.Health_Boot_KernelsDetail, facts.Running), link, items);
        }
    }
}

/// <summary>
///     node-boot-space and node-kernels: "Purge old kernels" runs "kernel-purge" (never the running kernel nor the most
///     recent one, then proxmox-boot-tool refresh; arming and audit 2360 by the key). Nothing to purge: the dialog says so (enlarge the
///     partition by hand). Removes packages: never done on its own.
/// </summary>
internal sealed class KernelPurgeFix(IInventoryService inventory, NodeSshService ssh, INodeBootService boot, ISettingsService settings) : IHealthFix
{
    public IReadOnlyCollection<string> Checks { get; } = [HealthCheckIds.NodeBootSpace, HealthCheckIds.NodeKernels];
    public bool IsSafeAuto => false;
    public bool IsDeletion => true;
    public bool IsHeavyRead => true;

    /// <summary>Versions of the kernels to purge ("6.8.12-4-pve"), one per kernel even if signed and unsigned packages are there.</summary>
    internal static IReadOnlyList<string> Labels(NodeBootFacts facts) => [.. NodeBootRules.Purgeable(facts).Select(NodeBootRules.Version).Distinct(StringComparer.Ordinal)];

    /// <summary>Kernels announced by the dialog, sent back with the action.</summary>
    internal static string Shown(IEnumerable<string> labels) => string.Join(',', labels);

    public async Task<HealthFixDiagnosis> DiagnoseAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var node = context.Subject ?? "";
        var cause = HealthFixService.CauseOf(context.Finding);
        var datacenter = await inventory.GetDatacenterAsync(context.TargetId, ct);
        // Script too old for the reading ("boot-facts"): it would fail and the action would stay greyed; the script update comes first.
        // Script that can read but not yet purge the series (0.25.x): the kernels are announced right away, and the purge itself updates
        // the script before running (NodeSshService.RunAsync, modifying command): a single action, never a "done" without a purge.
        if (await HealthFixScript.OutdatedAsync(ssh, datacenter.Id, [node], NodeSshRules.MinVersion(NodeSshCommand.BootFacts), ct) is { Count: > 0 } outdated)
            return HealthFixScript.UpdateDiagnosis(outdated);
        var (facts, error) = await boot.NodeAsync(datacenter, node, ct, fresh: true);
        if (facts is null)
            return new HealthFixDiagnosis(cause, Messages.Sante_Fix_Kernels_Gesture, "bi-trash", node,
                string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_Ssh_Failed, node, error?.ToString()));
        var labels = Labels(facts);
        if (labels.Count == 0)
            return new HealthFixDiagnosis(cause, Messages.Sante_Fix_Kernels_Gesture, "bi-trash", node, Messages.Sante_Fix_Kernels_None);
        return new HealthFixDiagnosis(string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_Kernels_Cause, node, NodeBootRules.KernelCount(facts), labels.Count,
            ObjectList.Block(labels)), Messages.Sante_Fix_Kernels_Gesture, "bi-trash", node, Shown: Shown(labels));
    }

    public async Task<OperationResult> ApplyAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var node = context.Subject ?? throw ApiException.InvalidState(Messages.Sante_Fix_Kernels_Gesture);
        var datacenter = await inventory.GetDatacenterAsync(context.TargetId, ct);
        if (await HealthFixScript.OutdatedAsync(ssh, datacenter.Id, [node], NodeSshRules.MinVersion(NodeSshCommand.BootFacts), ct) is { Count: > 0 } outdated)
        {
            await HealthFixScript.UpdateAsync(ssh, datacenter.Id, outdated, context.User, ct);
            return new OperationResult();
        }

        var (facts, error) = await boot.NodeAsync(datacenter, node, ct, fresh: true);
        if (facts is null)
            throw ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_Ssh_Failed, node, error?.ToString()));
        var labels = Labels(facts);
        if (labels.Count == 0)
            throw ApiException.InvalidState(Messages.Sante_Fix_Kernels_None);
        HealthFixShown.Ensure(context, new HealthFixDiagnosis(Messages.Sante_Fix_Kernels_Gesture, Shown: Shown(labels)));
        var run = await HealthFixScript.RunAsync(ssh, datacenter, node, NodeSshCommand.KernelPurge, context.User, ct, null,
            string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_Kernels_Audit, node, ObjectList.Lines(labels)));
        boot.Forget(datacenter.Id, node);
        // Still tight after the purge: the report becomes a reservation (enlarge the partition by hand, help page).
        var (after, _) = await boot.NodeAsync(datacenter, node, ct, fresh: true);
        var purged = NodeSshRules.OutputNumber(run.Output, "purged") ?? 0;
        var free = InventoryFigures.Size((NodeSshRules.OutputNumber(run.Output, "boot-free") ?? 0) * 1024);
        // The dialog announced versions; apt keeps those of which a package is still required: the report says so, without a misleading "done" toast.
        var outcome = NodeBootRules.PurgeOutcome([.. NodeBootRules.Purgeable(facts)], run.Output);
        if (outcome.Kept.Count > 0)
            return new OperationResult
            {
                Warning = string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_Kernels_Partial, outcome.Purged.Count, labels.Count, node, outcome.Kept.Count,
                    ObjectList.Block(outcome.Kept), free)
            };
        // The toast says what went away; still tight: reservation as a warning.
        if (after is null || NodeBootRules.Short(after, settings.GetInteger(BootSettings.MinFreeMb)).Count == 0)
            return new OperationResult { Done = string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_Kernels_Purged, purged, node, free) };
        return new OperationResult { Warning = string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_Kernels_Done, purged, free) };
    }
}

/// <summary>
///     node-zfs-arc: "Reduce the ZFS ARC" runs "zfs-arc-max" (maximum set on the module right away, kept in
///     /etc/modprobe.d/zfs.conf, initramfs rebuilt if the root is on ZFS; arming and audit 2364 by the key). The proposed maximum can be changed
///     in the dialog (whole GB, sent back in "Shown", checked again here against a fresh reading: never above the maximum in force). The item
///     only comes from a script that reads the ARC; script become older again in the meantime: the dialog offers "Update the script"
///     (the bounds are read with the new script, hence never a write in the same action). Root on ZFS and no more room for a
///     kernel: blocked (kernel purge first).
/// </summary>
internal sealed class ZfsArcFix(IInventoryService inventory, NodeSshService ssh, INodeBootService boot, ISettingsService settings) : IHealthFix
{
    public IReadOnlyCollection<string> Checks { get; } = [HealthCheckIds.NodeZfsArc];
    public bool IsSafeAuto => false;
    public bool IsDeletion => false;
    public bool IsHeavyRead => true;

    /// <summary>Title of the item: size, share of the RAM, maximum allowed.</summary>
    internal static string Title(string node, NodeZfsArc arc) =>
        string.Format(CultureInfo.CurrentCulture, Messages.Health_ZfsArc_Title, node, ZfsArcRules.GibText(arc.Size ?? 0), ZfsArcRules.Percent(arc.Size ?? 0, arc.MemTotal),
            ZfsArcRules.GibText(arc.CMax ?? 0));

    /// <summary>
    ///     Dialog of the action (pure core): unreadable ARC (root or pool sizes included), nothing to reduce (maximum already at most the proposed
    ///     one), ARC minimum too high, or root on ZFS and no more room for a kernel (<paramref name="bootShort" />: rebuilding the initramfs
    ///     on a full partition would leave a truncated initrd): the reason, without an action; otherwise the cause and the figures, proposed
    ///     maximum in "Shown".
    /// </summary>
    internal static HealthFixDiagnosis Diagnosis(string node, NodeZfsArc? arc, ZfsArcPolicy policy, bool bootShort = false)
    {
        const string icon = "bi-memory";
        if (arc is not { Size: { } size, CMax: { } cMax, MemTotal: { } ram, RootFs: not null, PoolsUnread: false } || ZfsArcRules.Bounds(arc, policy) is not { } bounds
            || ZfsArcRules.ProposedGib(arc, policy) is not { } proposed)
            return new HealthFixDiagnosis(string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_ZfsArc_Unread, node), Messages.Sante_Fix_ZfsArc_Gesture, icon, node,
                string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_ZfsArc_Unread, node));
        var cause = string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_ZfsArc_Cause, node, ZfsArcRules.GibText(size), ZfsArcRules.GibText(ram), ZfsArcRules.GibText(cMax));
        string? blocker = null;
        if (bounds.Min > bounds.Max || proposed * ZfsArcRules.Gib >= cMax)
            blocker = ZfsArcRules.TargetGib(arc, policy) is { } target && target * ZfsArcRules.Gib < cMax
                ? string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_ZfsArc_MinTooHigh, node, ZfsArcRules.GibText(Math.Max(arc.CMin ?? 0, arc.ParamMin ?? 0)))
                : string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_ZfsArc_None, node, ZfsArcRules.GibText(cMax));
        else if (arc.RootOnZfs && bootShort)
            blocker = string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_ZfsArc_BootShort, node);
        return new HealthFixDiagnosis(cause, Messages.Sante_Fix_ZfsArc_Gesture, icon, node, blocker,
            Shown: proposed.ToString(CultureInfo.InvariantCulture),
            ZfsArc: new HealthFixZfsArcDto(node, size, cMax, ram, bounds.Min, bounds.Max, proposed, arc.RootOnZfs));
    }

    public async Task<HealthFixDiagnosis> DiagnoseAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var node = context.Subject ?? "";
        var datacenter = await inventory.GetDatacenterAsync(context.TargetId, ct);
        // Script too old to read the ARC: the script update comes first (the item only comes from a script that reads it).
        if (await HealthFixScript.OutdatedAsync(ssh, datacenter.Id, [node], NodeSshRules.MinVersion(NodeSshCommand.ZfsArcMax), ct) is { Count: > 0 } outdated)
            return HealthFixScript.UpdateDiagnosis(outdated);
        var (facts, error) = await boot.NodeAsync(datacenter, node, ct, fresh: true);
        if (facts is null)
            return new HealthFixDiagnosis(HealthFixService.CauseOf(context.Finding), Messages.Sante_Fix_ZfsArc_Gesture, "bi-memory", node,
                string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_Ssh_Failed, node, error?.ToString()));
        return Diagnosis(node, facts.Zfs, ZfsArcSettings.Policy(settings.GetInteger), BootShort(facts));
    }

    /// <summary>No more room for a kernel on /boot or an EFI partition (same rule as the "node-boot-space" item).</summary>
    private bool BootShort(NodeBootFacts facts) => NodeBootRules.Short(facts, settings.GetInteger(BootSettings.MinFreeMb)).Count > 0;

    public async Task<OperationResult> ApplyAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var node = context.Subject ?? throw ApiException.InvalidState(Messages.Sante_Fix_ZfsArc_Gesture);
        var datacenter = await inventory.GetDatacenterAsync(context.TargetId, ct);
        if (await HealthFixScript.OutdatedAsync(ssh, datacenter.Id, [node], NodeSshRules.MinVersion(NodeSshCommand.ZfsArcMax), ct) is { Count: > 0 } outdated)
        {
            await HealthFixScript.UpdateAsync(ssh, datacenter.Id, outdated, context.User, ct);
            return new OperationResult();
        }

        // Read again right before writing: bounds of the node as it is, never those of a dialog opened long ago.
        var (facts, error) = await boot.NodeAsync(datacenter, node, ct, fresh: true);
        if (facts is null)
            throw ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_Ssh_Failed, node, error?.ToString()));
        var diagnosis = Diagnosis(node, facts.Zfs, ZfsArcSettings.Policy(settings.GetInteger), BootShort(facts));
        if (diagnosis.ZfsArc is not { } arc || diagnosis.Blocker is not null)
            throw ApiException.InvalidState(diagnosis.Blocker ?? diagnosis.Cause);
        // Without a maximum sent back (the dialog offered the update of the script), nothing was chosen: never a write that was not shown.
        var chosen = context.Shown ?? throw ApiException.Conflict(Messages.Sante_Fix_Changed);
        if (ProxmoxValidator.ZfsArcMaxGib(chosen, arc.MinGib, arc.MaxGib) is { } invalid)
            throw ApiException.InvalidState(invalid);
        var gib = long.Parse(chosen!, NumberStyles.None, CultureInfo.InvariantCulture);
        var argument = ZfsArcRules.Argument(gib) ?? throw ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Validation_ZfsArcMax, arc.MinGib, arc.MaxGib));
        NodeSshRun run;
        try
        {
            run = await HealthFixScript.RunAsync(ssh, datacenter, node, NodeSshCommand.ZfsArcMax, context.User, ct, argument,
                string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_ZfsArc_Audit, node, ZfsArcRules.GibText(arc.CMax), gib));
        }
        finally
        {
            // Even on failure (initramfs, file): the maximum may have changed on the module, the kept reading is no longer valid.
            boot.Forget(datacenter.Id, node);
        }

        // Maximum in force read again in arcstats by the script (which stops on its own if ZFS ignores it): different, the report says so.
        var applied = NodeSshRules.OutputNumber(run.Output, "arc-max");
        if (applied != gib * ZfsArcRules.Gib)
            return new OperationResult
            {
                Warning = string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_ZfsArc_NotApplied, node,
                    applied is { } value ? ZfsArcRules.GibText(value) + " Go" : "?", gib)
            };
        var size = NodeSshRules.OutputNumber(run.Output, "arc-size") ?? arc.Size;
        return new OperationResult { Done = string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_ZfsArc_Done, node, gib, ZfsArcRules.GibText(size)) };
    }
}
