using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     Reading for "Relaunch by migration" and for the Health item "VMs on an old QEMU": running QEMU VMs, their status/current
///     (running-qemu, uptime) and the pve-qemu-kvm version installed on each online node (unreadable: null).
/// </summary>
internal sealed record QemuReading(
    IReadOnlyList<GuestSummary> Running,
    IReadOnlyDictionary<int, PveGuestStatus> Status,
    IReadOnlyDictionary<string, string?> Installed,
    IReadOnlyList<string> Unreadable)
{
    /// <summary>
    ///     Instant taken just before requesting each VM's status/current: its uptime is counted at the earliest from it (cautious reference for
    ///     <see cref="QemuRefreshRules.DoneSince" />, without losing the duration of the rest of the reading).
    /// </summary>
    public IReadOnlyDictionary<int, DateTimeOffset> AskedAt { get; init; } = new Dictionary<int, DateTimeOffset>();

    public string? InstalledOn(string node) => Installed.GetValueOrDefault(node);

    /// <summary>Running VMs on a QEMU older than the one installed on their node (readable versions).</summary>
    public IReadOnlyList<GuestSummary> Outdated => Running
        .Where(g => Status.TryGetValue(g.VmId, out var s) && QemuRefreshRules.Outdated(s.RunningQemu, InstalledOn(g.Node))).ToList();
}

/// <summary>
///     "Relaunch VMs by live migration": VMs on an old QEMU, or all VMs on Ceph after
///     a key change; one step per VM, one at a time per node, RAM checked again and Ceph awaited healthy before each migration; the VMs
///     stay on their new host. VM that cannot be live migrated (Ceph mode): its small Ceph disks moved to a temporary storage then put back.
/// </summary>
internal sealed partial class ToolsService
{
    private const string QemuDisksPrefix = "disks:";

    /// <summary>Argument of a VM with disks left on the temporary storage: "Put back in place".</summary>
    private const string QemuPutBack = "back";
    private const long Gib = 1L << 30;

    /// <summary>Reading kept for "sante.qemu.cache" minutes (one status/current per running VM: expensive).</summary>
    private readonly AsyncTtlCache<QemuReading> _QemuReads = new(TimeProvider.System);

    /// <summary>Reading of the QEMU versions; <paramref name="fresh" />: read again now (preview, launch), otherwise the kept one (Health).</summary>
    internal Task<QemuReading> ReadQemuAsync(DatacenterRecord datacenter, bool fresh, CancellationToken ct)
    {
        if (fresh)
            _QemuReads.Invalidate(datacenter.Id);
        var keep = TimeSpan.FromMinutes(settings.GetInteger(QemuRefreshSettings.HealthCache));
        return _QemuReads.GetOrAddAsync(datacenter.Id, keep, token => ReadQemuCoreAsync(datacenter, token), ct);
    }

    private async Task<QemuReading> ReadQemuCoreAsync(DatacenterRecord datacenter, CancellationToken ct)
    {
        var reader = clients.CreateReader(datacenter);
        var installed = new Dictionary<string, string?>(StringComparer.Ordinal);
        var unreadable = new List<string>();
        foreach (var node in (await inventory.GetNodesAsync(datacenter, ct)).Where(n => n.Online).Select(n => n.Name).Order(StringComparer.Ordinal))
        {
            string? version = null;
            try
            {
                var packages = await reader.GetAsync<List<PveAptVersion>>($"nodes/{node}/apt/versions", ct: ct);
                version = packages.FirstOrDefault(p => p.Package == "pve-qemu-kvm") is { } package ? HostRules.Installed(package) : null;
            }
            catch (ApiException ex)
            {
                logger.LogDebug("Paquets de {Node} illisibles pour la version de QEMU : {Message}", node, ex.Message);
            }

            installed[node] = version;
            if (QemuRefreshRules.Upstream(version) is null)
                unreadable.Add(node);
        }

        var running = (await inventory.GetGuestsAsync(datacenter, ct))
            .Where(g => g is { IsRunning: true, IsTemplate: false, Type: GuestType.Qemu }).OrderBy(g => g.VmId).ToList();
        using var gate = new SemaphoreSlim(Math.Max(1, (int)settings.GetInteger(HealthSettings.SnapshotReads)));
        var statuses = await Task.WhenAll(running.Select(async g =>
        {
            await gate.WaitAsync(ct);
            var asked = DateTimeOffset.UtcNow;
            try
            {
                return (g.VmId, Asked: asked, Status: (PveGuestStatus?)await reader.GetAsync<PveGuestStatus>($"nodes/{g.Node}/qemu/{g.VmId}/status/current", ct: ct));
            }
            catch (ApiException ex)
            {
                logger.LogDebug("État de {Guest} ({VmId}) illisible pour sa version de QEMU : {Message}", g.Name, g.VmId, ex.Message);
                return (g.VmId, Asked: asked, Status: (PveGuestStatus?)null);
            }
            finally
            {
                gate.Release();
            }
        }));
        var read = statuses.Where(s => s.Status is not null).ToList();
        return new QemuReading(running, read.ToDictionary(s => s.VmId, s => s.Status!), installed, unreadable) { AskedAt = read.ToDictionary(s => s.VmId, s => s.Asked) };
    }

    /// <param name="datacenter">Datacenter.</param>
    /// <param name="ceph">All VMs on Ceph (after a key change); otherwise the VMs on an old QEMU.</param>
    /// <param name="choice">Temporary storage wanted for the small disks (Ceph mode); otherwise the one with the most free space.</param>
    /// <param name="ct">Cancellation.</param>
    private async Task<ToolPreviewDto> PreviewQemuRefreshAsync(DatacenterRecord datacenter, bool ceph, string? choice, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var reading = await ReadQemuAsync(datacenter, fresh: true, ct);
        var nodes = await inventory.GetNodesAsync(datacenter, ct);
        var storages = await inventory.GetStoragesAsync(datacenter, ct);
        var rbd = RbdStorages(storages);
        var notes = new List<string> { Messages.Qemu_Note_Stay };
        if (reading.Unreadable.Count > 0)
            notes.Add(F(Messages.Qemu_Note_Unreadable, ObjectList.Block(reading.Unreadable)));

        // Disks left on the temporary storage (failed return, API restarted in the middle of the round trip): put back first, in both modes.
        var stranded = await StrandedAsync(datacenter, await inventory.GetGuestsAsync(datacenter, ct), ct);
        var back = stranded.Values.Select(s => Item(s.Guest, F(Messages.Qemu_Item_Away, ObjectList.Values(s.Disks.Select(d => d.Disk)), s.Disks[0].Temporary),
            F(Messages.Qemu_Item_PutBack, ObjectList.Values(s.Disks.Select(d => d.Storage).Distinct(StringComparer.Ordinal))), argument: QemuPutBack)).ToList();

        IReadOnlyList<GuestSummary> chosen;
        var disks = new Dictionary<int, IReadOnlyList<GuestDisk>>();
        // Ceph mode: a VM whose configuration cannot be read is neither migrated nor silently skipped; it stays listed, not applicable.
        IReadOnlyList<ToolItemDto> unread = [];
        if (ceph)
        {
            var configs = await ReadConfigsAsync(datacenter, g => g is { IsRunning: true, IsTemplate: false, Type: GuestType.Qemu }, ct);
            foreach (var c in configs.Where(c => c.Parsed?.Disks.Any(d => !d.IsUnused && d.Storage is { } s && rbd.Contains(s)) == true))
                disks[c.Guest.VmId] = c.Parsed!.Disks;
            chosen = configs.Where(c => disks.ContainsKey(c.Guest.VmId) && !stranded.ContainsKey(c.Guest.VmId)).Select(c => c.Guest).ToList();
            unread = configs.Where(c => c.Error is not null && !stranded.ContainsKey(c.Guest.VmId)).Select(c => Unreadable(c.Guest, c.Error)).ToList();
            // Rerun of a job that did not finish (failure, stop, API restarted): VMs relaunched since it started do not go again.
            if (QemuCephReference(datacenter, now) is { } since)
            {
                // Uptime judged at the instant it was requested, not at the start of the preview: a slow read does not relaunch an already relaunched VM.
                var done = chosen.Where(g => QemuRefreshRules.DoneSince(reading.Status.GetValueOrDefault(g.VmId)?.Uptime,
                    reading.AskedAt.GetValueOrDefault(g.VmId, now), since)).ToList();
                if (done.Count > 0)
                    notes.Add(F(Messages.Qemu_Note_AlreadyDone, done.Count, DisplayFormat.Uptime((long)(now - since).TotalSeconds)));
                chosen = chosen.Except(done).ToList();
            }
        }
        else
            chosen = reading.Outdated.Where(g => !stranded.ContainsKey(g.VmId)).ToList();

        if (chosen.Count == 0)
        {
            notes.Add(ceph ? Messages.Qemu_Note_NothingCeph : Messages.Qemu_Note_Nothing);
            return Empty() with { Items = [.. back, .. unread], Notes = notes, Blocked = await CephErrorAsync(datacenter, nodes, ct) };
        }

        var unavailable = await maintenances.UnavailableTargetsAsync(datacenter, "", ct);
        var candidates = (await CandidatesAsync(datacenter, chosen, ct)).Select(c => Refuse(c, unavailable)).Select(c => WithoutArrival(c, nodes, storages))
            .ToDictionary(c => c.VmId);
        var byId = chosen.ToDictionary(g => g.VmId);
        var targets = QemuRefreshRules.Targets("", reading.Installed);
        var names = nodes.Select(n => n.Name).ToList();
        // Local disk, local ISO, PCI/USB: never copied again or migrated by this tool (script: "blk"); lock: to be retried later.
        var migratable = chosen.Where(g => candidates[g.VmId] is { Locked: null } c && Local(c).Count == 0).ToList();
        var plan = QemuRefreshRules.Plan(nodes.Select(n => new QemuRefreshNode(n.Name, n.Online, n.MemUsed, n.MemTotal)).ToList(),
            migratable.Select(g => new QemuRefreshGuest(g.VmId, g.Node, MemoryBudget.Need(g.MemUsed, g.MemTotal),
                names.Where(n => Allows(candidates[g.VmId], n)).ToHashSet(StringComparer.Ordinal))).ToList(),
            targets, settings.PlacementReserve(datacenter));

        string Current(GuestSummary g) => ceph
            ? F(Messages.Qemu_Item_OnCeph, DisplayFormat.Uptime(reading.Status.GetValueOrDefault(g.VmId)?.Uptime ?? g.UptimeSeconds))
            : F(Messages.Qemu_Item_Running, reading.Status[g.VmId].RunningQemu, g.Node);

        var items = plan.Select(m => m.To is { } to
                ? Item(byId[m.VmId], Current(byId[m.VmId]), ceph ? $"→ {to}" : F(Messages.Qemu_Item_Target, to, reading.InstalledOn(to)), argument: to)
                : Item(byId[m.VmId], Current(byId[m.VmId]), "—", applicable: false,
                    reason: m.Block == QemuRefreshBlock.NoRoom ? Messages.Tool_Rebalance_BlockNoRoom : Messages.Qemu_NoTarget))
            .ToList();

        // Cannot be live migrated: to be restarted; in Ceph mode, small disks moved to a temporary storage then put back.
        var maxBytes = settings.GetInteger(QemuRefreshSettings.SmallDisks) * Gib;
        var stuck = chosen.Where(g => !migratable.Contains(g)).Select(g => (Guest: g, Set: ceph && candidates[g.VmId].Locked is null
            ? QemuRefreshRules.SmallCephDisks(disks[g.VmId], rbd, maxBytes)
            : new QemuCephDisks([], 0, []))).ToList();
        var need = stuck.Select(s => s.Set.TotalBytes).DefaultIfEmpty(0).Max();
        var temporaries = ceph && need > 0
            ? QemuRefreshRules.TemporaryStorages(storages, rbd, nodes.Where(n => n.Online).Select(n => n.Name).ToList(), need)
            : [];
        var temporary = temporaries.Contains(choice ?? "", StringComparer.Ordinal) ? choice : temporaries.Count > 0 ? temporaries[0] : null;
        foreach (var (g, set) in stuck)
        {
            var candidate = candidates[g.VmId];
            // Lock (backup…): temporary, neither restart nor disk move (Proxmox would refuse it); the next preview picks it up again.
            if (candidate.Locked is { } lockName)
            {
                items.Add(Item(g, Current(g), "—", applicable: false, reason: F(Messages.Tool_Rebalance_BlockLocked, lockName)));
                continue;
            }

            var why = F(Messages.Tool_Rebalance_BlockLocal, ObjectList.Values(Local(candidate)));
            var tpm = set.NeedsRestart.Count > 0 ? Messages.Qemu_TpmRestart : null;
            if (set.Disks.Count == 0)
                items.Add(Item(g, Current(g), "—", applicable: false, reason: $"{why} : {tpm ?? Messages.Qemu_ToRestart}"));
            else if (temporary is null)
                items.Add(Item(g, Current(g), "—", applicable: false, reason: Messages.Qemu_NoTemporaryStorage));
            else
            {
                items.Add(Item(g, Current(g), F(Messages.Qemu_Item_Disks, temporary, set.Disks.Count, DisplayFormat.Bytes(set.TotalBytes)), reason: tpm,
                    argument: QemuDisksPrefix + temporary));
            }
        }

        if (temporary is not null && stuck.Any(s => s.Set.Disks.Count > 0))
            notes.Add(F(Messages.Qemu_Note_Temporary, temporary));
        items.AddRange(unread);
        items.InsertRange(0, back);
        return Empty() with { Items = items, Notes = notes, Choices = temporaries, Blocked = await CephErrorAsync(datacenter, nodes, ct) };
    }

    private async Task<ToolJob> ApplyQemuRefreshAsync(DatacenterRecord datacenter, ToolApplyRequest request, AppUser user, ToolGate gate, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        // Ceph mode: reference inherited from a job that did not finish, kept in the new one's origin (one more rerun takes it up again).
        var launched = request.Option ? QemuCephReference(datacenter, now) ?? now : now;
        var nodes = await inventory.GetNodesAsync(datacenter, ct);
        // Refusal checked again here: a blocked preview must not be bypassable by a direct call.
        if (await CephErrorAsync(datacenter, nodes, ct) is { } refusal)
            throw ApiException.InvalidState(refusal);
        var cephInstalled = (await CephReader.ReadAsync(clients.CreateReader(datacenter), nodes, CephParts.Status, ct)).Installed;
        var reading = await ReadQemuAsync(datacenter, fresh: true, ct);
        var online = nodes.Where(n => n.Online).Select(n => n.Name).ToHashSet(StringComparer.Ordinal);
        var targets = QemuRefreshRules.Targets("", reading.Installed).ToHashSet(StringComparer.Ordinal);
        var known = (await inventory.GetGuestsAsync(datacenter, ct)).ToDictionary(g => g.VmId);
        // Only the VMs the preview would list: on an old QEMU, or (Ceph mode) with a disk on Ceph.
        var listed = request.Option
            ? await OnCephAsync(datacenter, request.Items.Select(i => i.VmId).ToHashSet(), ct)
            : reading.Outdated.Select(g => g.VmId).ToHashSet();
        var away = (await DisksAwayAsync(datacenter, ct)).Select(r => r.VmId).ToHashSet();
        var steps = new List<JobStep>();
        foreach (var item in request.Items)
        {
            if (item.Argument == QemuPutBack)
            {
                if (away.Contains(item.VmId) && known.TryGetValue(item.VmId, out var vm) && vm.Type == GuestType.Qemu)
                    steps.Add(QemuPutBackStep(datacenter, user, vm, cephInstalled));
                continue;
            }

            if (!listed.Contains(item.VmId) || !known.TryGetValue(item.VmId, out var g) || g is not { IsRunning: true, IsTemplate: false, Type: GuestType.Qemu })
                continue;
            if (item.Argument is { } disks && disks.StartsWith(QemuDisksPrefix, StringComparison.Ordinal))
            {
                var temporary = disks[QemuDisksPrefix.Length..];
                if (request.Option && ProxmoxValidator.StorageId(temporary) is null)
                    steps.Add(QemuDisksStep(datacenter, user, g, temporary, cephInstalled, launched, gate));
            }
            else if (item.Argument is { } target && ProxmoxValidator.NodeName(target) is null && online.Contains(target) && targets.Contains(target)
                     && g.Node != target)
                steps.Add(QemuMigrateStep(datacenter, user, g, target, cephInstalled, launched, gate));
        }

        return new ToolJob(Messages.Qemu_Job_Title, steps,
            Origin: request.Option ? QemuRefreshRules.CephOrigin(Origin(datacenter.Id, ToolIds.QemuRefresh, request.Choice), launched) : null);
    }

    private JobStep QemuMigrateStep(DatacenterRecord datacenter, AppUser user, GuestSummary guest, string target, bool cephInstalled, DateTimeOffset launched,
        ToolGate gate)
    {
        var label = $"{guest.Name} ({guest.VmId}) {guest.Node} → {target}";
        return new JobStep(label, async (context, token) =>
        {
            if (await SkipAsync(context, datacenter, guest, launched, target, token) is not { } current)
                return null;
            if (cephInstalled)
                await WaitCephAsync(context, datacenter, token);
            // RAM read again just before: the target keeps its reserve after the VM arrives.
            inventory.Invalidate(datacenter.Id);
            var node = (await inventory.GetNodesAsync(datacenter, token)).FirstOrDefault(n => n.Name == target);
            if (node is not { Online: true }
                || !QemuRefreshRules.Fits(node.MemUsed, node.MemTotal, MemoryBudget.Need(current.MemUsed, current.MemTotal), settings.PlacementReserve(datacenter)))
                throw ApiException.InvalidState(F(Messages.Qemu_NoRoom, target));
            await gate.PassAsync(guest.VmId, token);
            return (await guests.MigrateAsync(datacenter.Id, guest.VmId, new MigrateRequest { TargetNode = target, Online = true }, user, token)).Upid;
        }, _ =>
        {
            _QemuReads.Invalidate(datacenter.Id);
            return Task.CompletedTask;
        }) { Pass = moves.GuestPass(datacenter, guest.VmId, label) };
    }

    /// <summary>
    ///     Small Ceph disks of a VM that cannot be migrated: each moved to the temporary storage (source deleted), then put back on its
    ///     storage (source deleted). A failed return is never retried or erased: the step says where the disk stayed.
    /// </summary>
    private JobStep QemuDisksStep(DatacenterRecord datacenter, AppUser user, GuestSummary guest, string temporary, bool cephInstalled, DateTimeOffset launched,
        ToolGate gate) =>
        new(F(Messages.Qemu_Step_Disks, guest.Name, guest.VmId, temporary), async (context, token) =>
        {
            if (await SkipAsync(context, datacenter, guest, launched, null, token) is not { } current)
                return null;
            var storages = await inventory.GetStoragesAsync(datacenter, token);
            var rbd = RbdStorages(storages);
            if (rbd.Contains(temporary) || !storages.Any(s => s.Node == current.Node && s.Storage == temporary && s.Shared && DiskMoveRules.AcceptsDisks(s)))
                throw ApiException.InvalidState(Messages.Qemu_NoTemporaryStorage);
            var set = QemuRefreshRules.SmallCephDisks(await GuestDisksAsync(datacenter, current, token), rbd,
                settings.GetInteger(QemuRefreshSettings.SmallDisks) * Gib);
            if (set.Disks.Count == 0)
            {
                context.Warn(F(Messages.Qemu_NoSmallDisks, guest.Name));
                return null;
            }

            foreach (var disk in set.Disks)
            {
                if (cephInstalled)
                    await WaitCephAsync(context, datacenter, token);
                // Recorded before leaving, erased on return: a disk left there (even after an API restart) is offered "Put back in place".
                await disksAway.SaveAsync(datacenter.Id, guest.VmId, disk.Key, disk.Storage!, temporary, token);
                // Identity gate: the VM chosen in the tool, checked again just before each move (source deleted).
                await gate.PassAsync(guest.VmId, token);
                if (!await MoveDiskAndWaitAsync(context, datacenter, guest.VmId, disk.Key, temporary, user, token))
                {
                    await disksAway.RemoveAsync(datacenter.Id, guest.VmId, disk.Key, token);
                    throw ApiException.InvalidState(F(Messages.Qemu_DiskFailed, disk.Key, temporary));
                }

                try
                {
                    if (cephInstalled)
                        await WaitCephAsync(context, datacenter, token);
                    await gate.PassAsync(guest.VmId, token);
                    if (!await MoveDiskAndWaitAsync(context, datacenter, guest.VmId, disk.Key, disk.Storage!, user, token))
                        throw ApiException.InvalidState(F(Messages.Qemu_DiskLeft, disk.Key, temporary));
                }
                catch (Exception ex) when (ex is ApiException or OperationCanceledException)
                {
                    throw ApiException.InvalidState(F(Messages.Qemu_DiskLeft, disk.Key, temporary));
                }

                await disksAway.RemoveAsync(datacenter.Id, guest.VmId, disk.Key, token);
            }

            _QemuReads.Invalidate(datacenter.Id);
            return null;
        });

    /// <summary>
    ///     "Put back in place": each disk of the VM recorded as gone and still on its temporary storage is sent back to its original
    ///     storage (Ceph awaited healthy), then forgotten; a record whose disk is no longer there (put back by hand, removed) is forgotten.
    /// </summary>
    private JobStep QemuPutBackStep(DatacenterRecord datacenter, AppUser user, GuestSummary guest, bool cephInstalled) =>
        new(F(Messages.Qemu_Step_PutBack, guest.Name, guest.VmId), async (context, token) =>
        {
            inventory.Invalidate(datacenter.Id);
            var current = (await inventory.FindGuestAsync(datacenter.Id, guest.VmId, token)).Guest;
            var disks = await GuestDisksAsync(datacenter, current, token);
            foreach (var row in (await DisksAwayAsync(datacenter, token)).Where(r => r.VmId == guest.VmId))
            {
                if (disks.Any(d => d.Key == row.Disk && d.Storage == row.Temporary))
                {
                    if (cephInstalled)
                        await WaitCephAsync(context, datacenter, token);
                    if (!await MoveDiskAndWaitAsync(context, datacenter, guest.VmId, row.Disk, row.Storage, user, token))
                        throw ApiException.InvalidState(F(Messages.Qemu_DiskLeft, row.Disk, row.Temporary));
                }

                await disksAway.RemoveAsync(datacenter.Id, row.VmId, row.Disk, token);
            }

            _QemuReads.Invalidate(datacenter.Id);
            return null;
        });

    /// <summary>
    ///     Disks recorded as gone, without those of an earlier VM of the number (<see cref="GuestLifeRules.Replaced" />: the current one was created
    ///     after the record): forgotten, the disk of the new VM is never moved. Creation unreadable: kept, nothing proves it.
    /// </summary>
    private async Task<IReadOnlyList<QemuDiskAway>> DisksAwayAsync(DatacenterRecord datacenter, CancellationToken ct)
    {
        var margin = TimeSpan.FromSeconds(settings.GetInteger(InventaireSettings.ReusedNumberMarginSeconds));
        var kept = new List<QemuDiskAway>();
        foreach (var rows in (await disksAway.ListAsync(datacenter.Id, ct)).GroupBy(r => r.VmId))
        {
            DateTimeOffset? born = null;
            try
            {
                born = await guests.GetCreatedAtAsync(datacenter.Id, rows.Key, ct);
            }
            catch (ApiException ex)
            {
                logger.LogDebug("Création de la VM {VmId} illisible pour ses disques restés ailleurs : {Message}", rows.Key, ex.Message);
            }

            foreach (var row in rows)
            {
                if (!GuestLifeRules.Replaced(row.CreatedAt, born, margin))
                    kept.Add(row);
                else
                    await disksAway.RemoveAsync(datacenter.Id, row.VmId, row.Disk, ct);
            }
        }

        return kept;
    }

    /// <summary>Disks recorded as gone and still on their temporary storage (configuration read again), per VM; a vanished or unreadable VM is left
    /// out.</summary>
    private async Task<Dictionary<int, (GuestSummary Guest, IReadOnlyList<QemuDiskAway> Disks)>> StrandedAsync(DatacenterRecord datacenter,
        IReadOnlyList<GuestSummary> all, CancellationToken ct)
    {
        var result = new Dictionary<int, (GuestSummary, IReadOnlyList<QemuDiskAway>)>();
        foreach (var rows in (await DisksAwayAsync(datacenter, ct)).GroupBy(r => r.VmId))
        {
            if (all.FirstOrDefault(g => g.VmId == rows.Key && g.Type == GuestType.Qemu) is not { } guest)
                continue;
            IReadOnlyList<GuestDisk> disks;
            try
            {
                disks = await GuestDisksAsync(datacenter, guest, ct);
            }
            catch (ApiException ex)
            {
                logger.LogDebug("Configuration de {Guest} ({VmId}) illisible pour ses disques restés ailleurs : {Message}", guest.Name, guest.VmId, ex.Message);
                continue;
            }

            var left = rows.Where(r => disks.Any(d => d.Key == r.Disk && d.Storage == r.Temporary)).ToList();
            if (left.Count > 0)
                result[rows.Key] = (guest, left);
        }

        return result;
    }

    /// <summary>Ceph mode reference inherited from a job that did not finish (<see cref="QemuRefreshRules.CephReference" />), within the lifetime
    /// of an armed job.</summary>
    private DateTimeOffset? QemuCephReference(DatacenterRecord datacenter, DateTimeOffset now) =>
        QemuRefreshRules.CephReference(jobs.GetRecent(), datacenter.Id, now,
            TimeSpan.FromHours(Math.Max(1, settings.GetInteger(SecuritySettings.JobArmingMaxHours))));

    /// <summary>VM read again: null (step reported and done) if it no longer runs, is already on the target, or if its QEMU was relaunched since
    /// the launch.</summary>
    private async Task<GuestSummary?> SkipAsync(JobStepContext context, DatacenterRecord datacenter, GuestSummary guest, DateTimeOffset launched, string? target,
        CancellationToken ct)
    {
        inventory.Invalidate(datacenter.Id);
        var current = (await inventory.FindGuestAsync(datacenter.Id, guest.VmId, ct)).Guest;
        if (!current.IsRunning || current.Node == target)
        {
            await context.ReportAsync(F(Messages.Qemu_Gone, guest.Name));
            return null;
        }

        var status = await clients.CreateReader(datacenter).GetAsync<PveGuestStatus>($"nodes/{current.Node}/qemu/{current.VmId}/status/current", ct: ct);
        if (QemuRefreshRules.DoneSince(status.Uptime, DateTimeOffset.UtcNow, launched))
        {
            await context.ReportAsync(F(Messages.Qemu_Done, guest.Name));
            return null;
        }

        return current;
    }

    /// <summary>Waits for a healthy Ceph (no HEALTH_ERR, no inactive PG), at most "outils.qemu.attente-ceph" seconds, otherwise the step
    /// fails.</summary>
    private Task WaitCephAsync(JobStepContext context, DatacenterRecord datacenter, CancellationToken ct)
    {
        var seconds = settings.GetInteger(QemuRefreshSettings.CephWait);
        return waiter.WaitAsync(context, TimeSpan.FromSeconds(seconds), F(Messages.Qemu_CephNotHealthy, DisplayFormat.Uptime(seconds)), async token =>
        {
            var ceph = await CephReader.ReadAsync(clients.CreateReader(datacenter), await inventory.GetNodesAsync(datacenter, token), CephParts.Status, token);
            if (!ceph.Installed)
                return (true, "");
            var health = CephStatusParser.Health(ceph.Status);
            return QemuRefreshRules.CephReady(health, CephStatusParser.Pgs(ceph.Status).States)
                ? (true, "")
                : (false, F(Messages.Qemu_CephWaiting, health ?? "?"));
        }, ct, reportDone: false);
    }

    private async Task<bool> MoveDiskAndWaitAsync(JobStepContext context, DatacenterRecord datacenter, int vmId, string disk, string storage, AppUser user,
        CancellationToken ct)
    {
        var moved = await guests.MoveDiskAsync(datacenter.Id, vmId, new MoveDiskRequest { Disk = disk, TargetStorage = storage, DeleteSource = true }, user, ct);
        // Source kept (VM with snapshots): the warning goes to the step, the leftover copy is not left unmentioned.
        if (context.Moved(moved) is not { } upid)
            return false;
        await context.KeepTaskLogAsync(upid);
        return (await tracker.WaitAsync(upid, ct)).State is TaskState.Ok or TaskState.Warning;
    }

    /// <summary>Refusal of the preview and of the launch: Ceph installed and in HEALTH_ERR.</summary>
    private async Task<string?> CephErrorAsync(DatacenterRecord datacenter, IReadOnlyList<NodeSummary> nodes, CancellationToken ct)
    {
        var ceph = await CephReader.ReadAsync(clients.CreateReader(datacenter), nodes, CephParts.Status, ct);
        return ceph.Installed && CephStatusParser.Health(ceph.Status) == "HEALTH_ERR" ? Messages.Qemu_Blocked_CephError : null;
    }

    /// <summary>VMs among <paramref name="ids" /> that have at least one disk on an RBD storage.</summary>
    private async Task<HashSet<int>> OnCephAsync(DatacenterRecord datacenter, IReadOnlySet<int> ids, CancellationToken ct)
    {
        var rbd = RbdStorages(await inventory.GetStoragesAsync(datacenter, ct));
        var configs = await ReadConfigsAsync(datacenter, g => ids.Contains(g.VmId) && g.Type == GuestType.Qemu, ct);
        return configs.Where(c => c.Parsed?.Disks.Any(d => !d.IsUnused && d.Storage is { } s && rbd.Contains(s)) == true).Select(c => c.Guest.VmId).ToHashSet();
    }

    private async Task<IReadOnlyList<GuestDisk>> GuestDisksAsync(DatacenterRecord datacenter, GuestSummary guest, CancellationToken ct)
    {
        var config = PveJson.TextMap(await clients.CreateReader(datacenter).GetAsync<JsonElement>($"nodes/{guest.Node}/qemu/{guest.VmId}/config", ct: ct));
        return GuestConfigParser.Parse(GuestType.Qemu, config).Disks;
    }

    private static HashSet<string> RbdStorages(IEnumerable<StorageSummary> storages) =>
        storages.Where(s => s.Type == "rbd").Select(s => s.Storage).ToHashSet(StringComparer.Ordinal);

    private static IReadOnlyList<string> Local(EvacuationCandidate candidate) =>
        QemuRefreshRules.LocalBlockers(candidate.LocalResources, candidate.LocalStorages, candidate.LocalCds);

    private static bool Allows(EvacuationCandidate candidate, string node) =>
        (candidate.AllowedNodes is null || candidate.AllowedNodes.Contains(node)) && !(candidate.Refusals.TryGetValue(node, out var refusal) && refusal.Count > 0);
}
