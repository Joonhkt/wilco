using System.Globalization;
using System.Text.Json;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>
///     Resilience checks: 2-node cluster without QDevice, VMs that cannot be relocated, pvesr
///     replication, ZFS pools, SMART and disk wear, LVM-thin metadata, reboot required. Rules in <see cref="NodeHealthRules" />,
///     thresholds in the settings (<see cref="HealthSettings" />) and docs/sante.md. Tolerant reading: a missing right or an absent API
///     endpoint ends up in "Checks not done".
/// </summary>
internal sealed partial class HealthService
{
    // capacity: capacity report (quorum, VMs that cannot be relocated), null if its computation failed (already reported).
    private async Task CheckResilienceAsync(DatacenterRecord dc, IReadOnlyList<NodeSummary> nodes, IReadOnlyList<GuestSummary> guests,
        CapacityReportDto? capacity, AddFinding add, List<LocalText> skipped, CheckGuard guard, CancellationToken ct)
    {
        if (capacity is not null)
        {
            guard.Run(() => Messages.Sante_Check_Quorum, () => CheckQuorum(dc, capacity.Quorum, add, skipped));
            guard.Run(() => Messages.Sante_Check_Capacity, () => CheckNotRelocatable(dc, capacity, add));
        }

        var reader = clients.CreateReader(dc);
        await guard.RunAsync(() => Messages.Sante_Check_Replication, () => CheckReplicationAsync(reader, dc, nodes, guests, add, skipped, ct));
        await guard.RunAsync(() => Messages.Sante_Check_Disks, () => CheckNodeDisksAsync(reader, dc, nodes, add, skipped, ct));
        await guard.RunAsync(() => Messages.Sante_Check_Reboot, () => CheckRebootAsync(dc, add, skipped, ct));
        await guard.RunAsync(() => Messages.Sante_Check_Corosync, () => CheckCorosyncAsync(reader, dc, nodes, add, skipped, ct));
    }

    /// <summary>
    ///     A single corosync link (GET /cluster/config/nodes, <see cref="CorosyncRules" />): warning. Unreadable list on a cluster (Sys.Audit right
    ///     on / missing…): said in "Checks not done"; a node outside a cluster has no link, nothing is said.
    /// </summary>
    private async Task CheckCorosyncAsync(ProxmoxClient reader, DatacenterRecord dc, IReadOnlyList<NodeSummary> summaries, AddFinding add,
        List<LocalText> skipped, CancellationToken ct)
    {
        JsonElement nodes;
        try
        {
            nodes = await reader.GetAsync<JsonElement>("cluster/config/nodes", ct: ct);
        }
        catch (ApiException ex)
        {
            logger.LogInformation("Santé de {Datacenter} : liens corosync illisibles ({Message})", dc.Name, ex.Message);
            if (summaries.Count > 1)
                skipped.Add(LocalText.Format(() => Messages.Sante_CheckFailed, dc.Name, new LocalText(() => Messages.Sante_Check_Corosync), ex.Text));
            return;
        }

        if (CorosyncRules.SingleLink(nodes))
            add(new(HealthCheckIds.CorosyncSingleLink), HealthSeverity.Warning, () => Messages.Sante_Category_Datacenter, () => Messages.Health_CorosyncSingleLink,
                () => Messages.Health_CorosyncSingleLinkDetail);
        // Link missing on a node while the others declare it (HealthService.Hotes.cs).
        AddAll(add, () => CorosyncMissingLinkFindings(dc, nodes));
        if (CorosyncRules.NodeCount(nodes) < 2)
            return;
        var outputs = await tuning.CorosyncLinkOutputsAsync(dc, summaries, ct);
        AddAll(add, () => CorosyncLinkDownFindings(dc, outputs, CorosyncRules.NodeNames(nodes), summaries.Where(n => n.Online).Select(n => n.Name).ToHashSet(StringComparer.Ordinal)));
    }

    /// <summary>Two nodes without QDevice (or QDevice unreachable): losing one node loses the quorum.</summary>
    private static void CheckQuorum(DatacenterRecord dc, QuorumDto quorum, AddFinding add, List<LocalText> skipped)
    {
        if (quorum.Nodes != 2)
            return;
        switch (quorum.QDevice)
        {
            case QDeviceState.Absent:
                add(new(HealthCheckIds.TwoNodes), HealthSeverity.Warning, () => Messages.Sante_Category_Datacenter,
                    () => string.Format(CultureInfo.CurrentCulture, Messages.N3_Health_TwoNodes, dc.Name),
                    () => Messages.N3_Health_TwoNodesDetail);
                break;
            case QDeviceState.Disconnected:
                add(new(HealthCheckIds.QDeviceDown), HealthSeverity.Warning, () => Messages.Sante_Category_Datacenter,
                    () => string.Format(CultureInfo.CurrentCulture, Messages.N3_Health_QDeviceDown, dc.Name, quorum.QDeviceHost),
                    () => Messages.N3_Health_QDeviceDownDetail);
                break;
            case QDeviceState.Unknown:
                skipped.Add(LocalText.Format(() => Messages.N3_Health_SkippedQDevice, dc.Name, quorum.QDeviceError));
                break;
        }
    }

    /// <summary>Running VMs that would not start again if their node went down (local disk, host device): information.</summary>
    private void CheckNotRelocatable(DatacenterRecord dc, CapacityReportDto capacity, AddFinding add)
    {
        var pinned = capacity.Nodes.Where(n => n.Online).SelectMany(n => n.NotRelocatable.Select(g => (n.Node, Guest: g))).ToList();
        if (pinned.Count == 0)
            return;
        var max = MaxItems;
        add(new(HealthCheckIds.CapacityNotRelocatable), HealthSeverity.Info, () => Messages.Sante_Category_Capacity,
            () => string.Format(CultureInfo.CurrentCulture, pinned.Count == 1 ? Messages.N3_Health_NotRelocatableOne : Messages.N3_Health_NotRelocatable, pinned.Count), null,
            AppLinks.Pra(dc.Id),
            () => pinned.OrderBy(p => p.Guest.VmId).Take(max).Select(p => new HealthItemDto
            {
                Label = $"{p.Guest.Name} ({p.Guest.VmId})", Link = AppLinks.Guest(dc.Id, p.Guest.VmId),
                Note = Words.Labeled(p.Node, p.Guest.ReasonTexts?.GetValueOrDefault(HealthTexts.Current) ?? p.Guest.Reason)
            }).ToList());
    }

    /// <summary>pvesr replications failing, or without a successful synchronisation for more than 24 h (setting).</summary>
    private async Task CheckReplicationAsync(ProxmoxClient reader, DatacenterRecord dc, IReadOnlyList<NodeSummary> nodes, IReadOnlyList<GuestSummary> guests,
        AddFinding add, List<LocalText> skipped, CancellationToken ct)
    {
        var snapshot = await ClusterFacts.ReadReplicationAsync(reader, nodes, ct);
        if (snapshot.Error is { } error)
            skipped.Add(LocalText.Format(() => Messages.N3_Health_SkippedReplication, dc.Name, error));

        var lateHours = (int)settings.GetInteger(HealthSettings.ReplicationLateHours);
        var (failed, late) = NodeHealthRules.Replication(snapshot.Jobs, time.GetUtcNow(), lateHours);
        var names = guests.ToDictionary(g => g.VmId, g => g.Name);
        var max = MaxItems;
        HealthItemDto Item(PveReplicationJob job, string note) => new()
        {
            Label = job.Guest is { } vmId ? $"{names.GetValueOrDefault(vmId, $"VM {vmId}")} ({vmId}) → {job.Target}" : $"{job.Id} → {job.Target}",
            Link = job.Guest is { } id ? AppLinks.Guest(dc.Id, id) : null,
            Note = note
        };

        if (failed.Count > 0)
        {
            add(new(HealthCheckIds.ReplicationFailed), HealthSeverity.Warning, () => Messages.Sante_Category_Replication,
                () => string.Format(CultureInfo.CurrentCulture, Messages.N3_Health_ReplicationFailed, failed.Count), null, null,
                () => failed.Take(max).Select(j => Item(j, string.Format(CultureInfo.CurrentCulture, Messages.N3_Health_ReplicationFailNote, j.FailCount ?? 0,
                    j.Error ?? "?", LastSync(j)))).ToList());
        }

        if (late.Count > 0)
        {
            add(new(HealthCheckIds.ReplicationLate), HealthSeverity.Warning, () => Messages.Sante_Category_Replication,
                () => string.Format(CultureInfo.CurrentCulture, Messages.N3_Health_ReplicationLate, late.Count, lateHours), null, null,
                () => late.Take(max).Select(j => Item(j, string.Format(CultureInfo.CurrentCulture, Messages.N3_Health_ReplicationLateNote, LastSync(j)))).ToList());
        }
    }

    private static string LastSync(PveReplicationJob job) =>
        job.LastSync is > 0 and var last ? DisplayFormat.DateTime(DateTimeOffset.FromUnixTimeSeconds(last)) : Messages.N3_Health_ReplicationNever;

    /// <summary>
    ///     Disks of each online node: ZFS pools, SMART and wear, LVM-thin metadata (three readings per node, in parallel). Wear
    ///     and metadata thresholds: settings (the critical one never less severe than the warning).
    /// </summary>
    private async Task CheckNodeDisksAsync(ProxmoxClient reader, DatacenterRecord dc, IReadOnlyList<NodeSummary> nodes, AddFinding add, List<LocalText> skipped,
        CancellationToken ct)
    {
        // Same thresholds as the Disks tab of a node's page.
        var thresholds = DiskHealthThresholds.From(settings.GetInteger);
        var perNode = await Task.WhenAll(nodes.Where(n => n.Online).Select(async node =>
        {
            var errors = new List<LocalText>();
            async Task<List<T>> ReadAsync<T>(string what)
            {
                try
                {
                    return await reader.GetAsync<List<T>>($"nodes/{node.Name}/disks/{what}", ct: ct);
                }
                catch (ApiException ex)
                {
                    lock (errors)
                        errors.Add(ex.Text);
                    return [];
                }
            }

            var zfs = await ReadAsync<PveZfsPool>("zfs");
            // Online pool: its past errors (read, write, checksum) are read in the pool detail; unreadable: nothing.
            var withErrors = new HashSet<string>(StringComparer.Ordinal);
            foreach (var pool in zfs.Where(p => NodeHealthRules.ZfsPool(p.Health) is null && !string.IsNullOrEmpty(p.Name)))
            {
                try
                {
                    var detail = await reader.GetAsync<PveZfsDetail>($"nodes/{Uri.EscapeDataString(node.Name)}/disks/zfs/{Uri.EscapeDataString(pool.Name)}", ct: ct);
                    if (NodeHealthRules.ZfsHasErrors(detail))
                        withErrors.Add(pool.Name);
                }
                catch (ApiException)
                {
                    // Unreadable detail: the online pool is not reported for all that.
                }
            }

            var disks = ReadAsync<PveDisk>("list");
            var thin = ReadAsync<PveLvmThinPool>("lvmthin");
            return (Node: node.Name, Zfs: zfs, Disks: await disks, Thin: await thin, Errors: errors, WithErrors: withErrors);
        }));

        foreach (var (node, zfs, disks, thin, errors, withErrors) in perNode)
        {
            if (errors.Count > 0)
                skipped.Add(LocalText.Format(() => Messages.N3_Health_SkippedDisks, dc.Name, node, new LocalText(() => string.Join(Words.Semicolon, errors.Select(e => e.ToString()).Distinct(StringComparer.Ordinal)))));

            foreach (var pool in zfs)
            {
                if (NodeHealthRules.ZfsPool(pool.Health) is { } severity)
                    add(new(HealthCheckIds.ZfsPool, $"{node}/{pool.Name}"), severity, () => Messages.Sante_Category_Disks,
                        () => string.Format(CultureInfo.CurrentCulture, Messages.N3_Health_ZfsPool, pool.Name, node, pool.Health));
                else if (withErrors.Contains(pool.Name))
                    add(new(HealthCheckIds.ZfsPool, $"{node}/{pool.Name}"), HealthSeverity.Warning, () => Messages.Sante_Category_Disks,
                        () => string.Format(CultureInfo.CurrentCulture, Messages.N3_Health_ZfsPoolErrors, pool.Name, node));
            }

            foreach (var disk in disks)
            {
                var detail = string.Join(" — ", new[] { disk.Model, disk.Serial }.Where(s => !string.IsNullOrWhiteSpace(s)));
                if (NodeHealthRules.Smart(disk.Health) is { } smart)
                    add(new(HealthCheckIds.Smart, $"{node}/{disk.DevPath}"), smart, () => Messages.Sante_Category_Disks,
                        () => string.Format(CultureInfo.CurrentCulture, Messages.N3_Health_Smart, disk.DevPath, node, disk.Health), () => detail);
                var remaining = NodeHealthRules.Wearout(disk.Wearout);
                if (thresholds.Wearout(remaining) is { } wear)
                    add(new(HealthCheckIds.Wearout, $"{node}/{disk.DevPath}"), wear, () => Messages.Sante_Category_Disks,
                        () => string.Format(CultureInfo.CurrentCulture, Messages.N3_Health_Wearout, disk.DevPath, node, remaining), () => detail);
            }

            foreach (var pool in thin)
            {
                var ratio = NodeHealthRules.MetadataRatio(pool);
                if (thresholds.Metadata(ratio) is not { } severity)
                    continue;
                var name = $"{pool.Vg}/{pool.Lv}";
                add(new(HealthCheckIds.LvmThinMetadata, $"{node}/{name}"), severity, () => Messages.Sante_Category_Disks,
                    () => string.Format(CultureInfo.CurrentCulture, Messages.N3_Health_LvmThinMetadata, name, node, DisplayFormat.Percent(ratio!.Value)),
                    () => string.Format(CultureInfo.CurrentCulture, Messages.N3_Health_LvmThinMetadataDetail, name));
            }
        }
    }

    /// <summary>Node on which a kernel newer than the running one is installed (updates report, node's Updates tab).</summary>
    private async Task CheckRebootAsync(DatacenterRecord dc, AddFinding add, List<LocalText> skipped, CancellationToken ct)
    {
        foreach (var node in (await tools.UpdatesAsync(dc.Id, ct)).Where(u => u.Online))
        {
            if ((node.Error ?? node.KernelError) is { } error)
            {
                // Reason in the language of the rendering ("Not done" written in each language), the text as is otherwise.
                var texts = node.Error is not null ? node.ErrorTexts : node.KernelErrorTexts;
                skipped.Add(LocalText.Format(() => Messages.N3_Health_SkippedKernel, dc.Name, node.Node,
                    new LocalText(() => texts?.GetValueOrDefault(HealthTexts.Current) ?? error)));
                // Unreadable package list: nothing to check. Only the kernel unreadable: the pending packages are still checked.
                if (node.Error is not null)
                    continue;
            }

            CheckNodeUpdates(dc, node, add);
            if (node.KernelError is null && node.RebootRequired)
            {
                // Updates tab of the node page (installed and running kernels); the node inventory, to evacuate it, as a badge.
                add(new(HealthCheckIds.NodeReboot, node.Node), HealthSeverity.Warning, () => Messages.Sante_Category_Node,
                    () => string.Format(CultureInfo.CurrentCulture, Messages.N3_Health_Reboot, node.Node, node.InstalledKernel, node.RunningKernel),
                    () => Messages.N3_Health_RebootDetail, NodeLink(dc.Id, node.Node, "updates"), () => [NodeInventoryItem(dc.Id, node.Node)]);
            }
        }
    }

    /// <summary>Pending packages: at least the "many" threshold of Updates, or a Proxmox / kernel package; to the node's Updates tab.</summary>
    private void CheckNodeUpdates(DatacenterRecord dc, NodeUpdatesDto node, AddFinding add)
    {
        var many = (int)settings.GetInteger(RapportsSettings.ManyUpdates);
        var reason = UpdateTriage.HealthReason(node, many);
        if (reason == UpdateHealthReason.None)
            return;
        var core = string.Join(", ", node.Packages.Where(p => UpdateTriage.IsCorePackage(p.Package)).Select(p => p.Package).Order(StringComparer.Ordinal).Take(3));
        add(new(HealthCheckIds.NodeUpdates, node.Node), HealthSeverity.Warning, () => Messages.Sante_Category_Node,
            () => string.Format(CultureInfo.CurrentCulture, Messages.Sante_NodeUpdates, node.Node, node.Packages.Count),
            () => reason == UpdateHealthReason.Core
                ? string.Format(CultureInfo.CurrentCulture, Messages.Sante_NodeUpdatesCore, core.Length > 0 ? core : node.InstalledKernel ?? "kernel")
                : string.Format(CultureInfo.CurrentCulture, Messages.Sante_NodeUpdatesMany, many),
            NodeLink(dc.Id, node.Node, "updates"));
    }
}
