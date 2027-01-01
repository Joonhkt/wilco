using System.Globalization;
using System.Text.RegularExpressions;
using System.Text.Json;
using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

// Health, actions of the "storage and disks" family: full storage, inactive PBS storage, ZFS pool,
// SMART or worn disk, LVM-thin metadata. Read-only diagnosis first; none of these classes runs on its own (changing a fingerprint is
// a security decision, marking an OSD out moves data, freeing deletes). The SSH key verbs: zpool-*, lvthin-meta,
// smart-test, pbs-probe.

/// <summary>Role of a disk read in GET /nodes/{node}/disks/list: what decides how its replacement is prepared.</summary>
public enum StorageDiskRole
{
    Unused,
    Osd,
    Zfs,
    Lvm,
    Other
}

/// <summary>Action on the fingerprint of a PBS storage (<see cref="StorageFixRules.PbsGesture" />).</summary>
public enum PbsFingerprintGesture
{
    /// <summary>Fingerprint of the storage already the one presented: the cause is elsewhere (datastore, rights).</summary>
    None,
    /// <summary>Unrecognised certificate (self-signed), fingerprint changed: write the new one.</summary>
    Replace,
    /// <summary>Recognised certificate (Let's Encrypt or equivalent): remove the fingerprint, the node verifies with its authorities.</summary>
    Remove,
    /// <summary>Recognised certificate and storage without a fingerprint: the cause is elsewhere.</summary>
    NothingStored
}

/// <summary>What "pbs-probe" read from the node: ping, port 8007, presented fingerprint (null: none).</summary>
public sealed record PbsProbeResult(bool Reach, bool Port, string? Fingerprint);

/// <summary>Pure core of the storage actions: subject of the item, fingerprints, role of a disk, metadata growth.</summary>
public static partial class StorageFixRules
{
    /// <summary>TLS fingerprint in the Proxmox format (SHA-256, 32 bytes in hexadecimal separated by ":").</summary>
    [GeneratedRegex("^([0-9A-Fa-f]{2}:){31}[0-9A-Fa-f]{2}$")]
    private static partial Regex FingerprintPattern();

    public static bool IsFingerprint(string? value) => value is not null && FingerprintPattern().IsMatch(value.Trim());

    /// <summary>Two equal fingerprints, case and spaces ignored; a missing one equals nothing.</summary>
    public static bool SameFingerprint(string? a, string? b) =>
        !string.IsNullOrWhiteSpace(a) && !string.IsNullOrWhiteSpace(b) && string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    ///     Action on the fingerprint of a PBS storage: same fingerprint → nothing; recognised certificate (Let's Encrypt or equivalent, renewed every
    ///     1 to 3 months) → remove the fingerprint (nothing to remove: nothing); otherwise → write the new one (self-signed, unchanged).
    /// </summary>
    public static PbsFingerprintGesture PbsGesture(string? stored, string? presented, bool trusted) =>
        SameFingerprint(stored, presented) ? PbsFingerprintGesture.None
        : trusted ? string.IsNullOrWhiteSpace(stored) ? PbsFingerprintGesture.NothingStored : PbsFingerprintGesture.Remove
        : PbsFingerprintGesture.Replace;

    /// <summary>"node/name" → (node, name); without a node (shared storage): (null, name). The name may contain a "/" ("vg/lv", "/dev/sda").</summary>
    public static (string? Node, string Name) SplitSubject(string? subject)
    {
        var text = subject ?? "";
        var slash = text.IndexOf('/', StringComparison.Ordinal);
        return slash <= 0 ? (null, text) : (text[..slash], text[(slash + 1)..]);
    }

    /// <summary>Output of "pbs-probe" (reach=0|1, port=0|1, fingerprint=…): PBS reachable, port 8007 open, fingerprint presented to the node.</summary>
    public static PbsProbeResult ProbeOf(string? output)
    {
        string? fingerprint = null;
        foreach (var line in (output ?? "").Split('\n'))
        {
            var text = line.Trim();
            if (text.StartsWith("fingerprint=", StringComparison.Ordinal) && IsFingerprint(text["fingerprint=".Length..]))
                fingerprint = text["fingerprint=".Length..];
        }

        return new PbsProbeResult(NodeSshRules.OutputNumber(output, "reach") == 1, NodeSshRules.OutputNumber(output, "port") == 1, fingerprint);
    }

    /// <summary>
    ///     Node that probes the PBS: online, where the storage exists (<paramref name="storageNodes" /> "pve1,pve2", empty: all), reached by the SSH
    ///     key with an up-to-date script; otherwise <c>Outdated</c> names a reached node with an older script (fallback to the reading from {app}).
    /// </summary>
    public static (string? Node, string? Outdated) ProbeNode(IEnumerable<string> onlineNodes, string? storageNodes, IReadOnlyDictionary<string, int?> joined)
    {
        ArgumentNullException.ThrowIfNull(joined);
        var allowed = (storageNodes ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var candidates = onlineNodes.Where(n => allowed.Length == 0 || allowed.Contains(n, StringComparer.Ordinal))
            .Where(joined.ContainsKey).Order(StringComparer.Ordinal).ToList();
        var ready = candidates.FirstOrDefault(n => joined[n] >= NodeSshRules.HealthGesturesSince);
        return ready is not null ? (ready, null) : (null, candidates.FirstOrDefault());
    }

    /// <summary>Role of a disk: an OSD first (Ceph puts it on an LVM group), then the usage Proxmox displays.</summary>
    public static StorageDiskRole RoleOf(string? used, int? osdId, IReadOnlyList<int>? osdIds)
    {
        if (osdId is >= 0 || osdIds is { Count: > 0 })
            return StorageDiskRole.Osd;
        var text = (used ?? "").Trim();
        if (text.Length == 0)
            return StorageDiskRole.Unused;
        if (text.Contains("ZFS", StringComparison.OrdinalIgnoreCase))
            return StorageDiskRole.Zfs;
        return text.Contains("LVM", StringComparison.OrdinalIgnoreCase) ? StorageDiskRole.Lvm : StorageDiskRole.Other;
    }

    /// <summary>First OSD of the disk, null if it carries none.</summary>
    public static int? OsdOf(int? osdId, IReadOnlyList<int>? osdIds) => osdId is >= 0 ? osdId : osdIds is { Count: > 0 } list ? list.Min() : null;

    /// <summary>Free space (bytes) of a volume group in GET /nodes/{node}/disks/lvm ({ children: [ { name, size, free } ] }); null: absent.</summary>
    public static long? VgFree(JsonElement root, string vg)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("children", out var groups) || groups.ValueKind != JsonValueKind.Array)
            return null;
        foreach (var group in groups.EnumerateArray())
        {
            if (group.ValueKind == JsonValueKind.Object && group.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String
                && name.GetString() == vg && group.TryGetProperty("free", out var free) && free.ValueKind == JsonValueKind.Number && free.TryGetInt64(out var bytes))
                return bytes;
        }

        return null;
    }

    /// <summary>
    ///     Proposed growth of the metadata of an LVM-thin pool: its current size (doubled), bounded by the free space of the group;
    ///     null: group full (nothing to take) or unknown size.
    /// </summary>
    public static long? MetadataGrowth(long? metadataSize, long? vgFree) =>
        metadataSize is not > 0 || vgFree is not > 0 ? null : Math.Min(metadataSize.Value, vgFree.Value);
}

/// <summary>
///     pbs-storage-inactive: storage configuration, then the PBS probed from a node by "pbs-probe" (Ping, port 8007,
///     fingerprint presented to the node); node without it or probe impossible: fallback to the reading from {app} (fingerprint presented on
///     8007, or the one pinned for this PBS), said in the dialog. Fingerprint changed: "Update the fingerprint" writes the new one
///     (PUT /storage/{id}, arming veto), both displayed side by side; recognised certificate (Let's Encrypt or equivalent):
///     "Remove the fingerprint (recognised certificate)" erases it (delete=fingerprint) instead of writing one that would break at renewal;
///     only the one the person has seen is written. Silent PBS or unchanged
///     fingerprint: diagnosis only. Audited under 3375, success and failure.
/// </summary>
internal sealed class PbsStorageFingerprintFix(
    IInventoryService inventory,
    IProxmoxClientFactory clients,
    IStorageAddService storages,
    IAuditService audit,
    TimeProvider time,
    NodeSshService? ssh = null) : IHealthFix
{
    private static readonly OperationCode Code = new(OperationObjects.Storage, 75);

    /// <summary>Right to add a storage to the cluster: the fingerprint of a storage only changes with it.</summary>
    public HealthFixRight Right { get; } = new(UserRoles.AddClusterStorage, Capabilities.NodesMaintenance);

    public IReadOnlyCollection<string> Checks { get; } = [HealthCheckIds.PbsStorageInactive];
    public bool IsSafeAuto => false;
    public bool IsDeletion => false;
    public bool IsHeavyRead => true;

    private sealed record Plan(string Storage, string Server, string Stored, string Presented, bool FromWilco, string? Node = null, string? Note = null,
        bool Remove = false);

    /// <summary>
    ///     Recognised PBS certificate, seen from {app} (Let's Encrypt or equivalent, or PBS declared as "Verify"); an impossible reading
    ///     counts as unrecognised (previous action: write the fingerprint).
    /// </summary>
    private async Task<bool> TrustedAsync(HealthFixContext context, string server, CancellationToken ct)
    {
        try
        {
            return (await storages.PbsFingerprintAsync(context.TargetId, server, ct)).Trusted;
        }
        catch (ApiException)
        {
            return false;
        }
    }

    /// <summary>Plan of the action (<see cref="StorageFixRules.PbsGesture" />), or what blocks.</summary>
    private static (Plan? Plan, string? Blocker) Decide(string id, string server, string? stored, string presented, bool trusted, bool fromWilco,
        string? node, string? note) =>
        StorageFixRules.PbsGesture(stored, presented, trusted) switch
        {
            PbsFingerprintGesture.None => (null, F(Messages.Sante_Fix_Pbs_SameFingerprint, server) + (note is null ? "" : " " + note)),
            PbsFingerprintGesture.NothingStored => (null, F(Messages.Sante_Fix_Pbs_TrustedNoFingerprint, server) + (note is null ? "" : " " + note)),
            var gesture => (new Plan(id, server, stored ?? "", presented.Trim(), fromWilco, node, note, gesture == PbsFingerprintGesture.Remove), null)
        };

    /// <summary>Probe from a node; Result null: fallback to the reading from {app}, Note says why (null: no probe possible, tests).</summary>
    private async Task<(string? Node, PbsProbeResult? Result, string? Note)> ProbeAsync(HealthFixContext context, DatacenterRecord datacenter, string server,
        string? storageNodes, CancellationToken ct)
    {
        if (ssh is null)
            return (null, null, null);
        var online = (await inventory.GetNodesAsync(datacenter, ct)).Where(n => n.Online).Select(n => n.Name);
        var (node, outdated) = StorageFixRules.ProbeNode(online, storageNodes, await ssh.JoinedAsync(datacenter.Id, ct));
        if (node is null)
            return (null, null, outdated is null ? Messages.Sante_Fix_Pbs_NoNode : F(Messages.Sante_Fix_Pbs_Outdated, outdated, NodeSshRules.HealthGesturesSince));
        if (NodeSshRules.PbsProbeArgument(server) is not { } argument)
            return (node, null, F(Messages.Sante_Fix_Pbs_ProbeFailed, node, server));
        var run = await ssh.RunAsync(datacenter, node, NodeSshCommand.PbsProbe, context.User, static _ => Task.CompletedTask, ct, argument);
        return run.Success ? (node, StorageFixRules.ProbeOf(run.Output), null) : (node, null, F(Messages.Sante_Fix_Pbs_ProbeFailed, node, run.Error));
    }

    private async Task<(Plan? Plan, string? Blocker)> PlanAsync(HealthFixContext context, CancellationToken ct)
    {
        var id = context.Subject ?? "";
        var datacenter = await inventory.GetDatacenterAsync(context.TargetId, ct);
        PveStorageConfig config;
        try
        {
            config = await clients.CreateReader(datacenter).GetAsync<PveStorageConfig>($"storage/{Uri.EscapeDataString(id)}", ct: ct);
        }
        catch (ApiException ex)
        {
            return (null, F(Messages.Sante_Fix_Storage_Unread, ex.Message));
        }

        if (config is not { Type: "pbs", Server: { Length: > 0 } server })
            return (null, F(Messages.Sante_Fix_Pbs_Gone, id));
        if (config.Port is { } port && port != StorageAddRules.PbsPort)
            return (null, F(Messages.Sante_Fix_Pbs_Port, server, port));
        var probe = await ProbeAsync(context, datacenter, server, config.Nodes, ct);
        if (probe is { Node: { } node, Result: { } result })
        {
            if (result.Fingerprint is not { } shown)
                return (null, F(result.Reach ? Messages.Sante_Fix_Pbs_NoPort : Messages.Sante_Fix_Pbs_NoPing, server, node));
            return Decide(id, server, config.Fingerprint, shown, await TrustedAsync(context, server, ct), false, node, null);
        }

        var note = probe.Note is { } text ? " " + text : "";
        var seen = await storages.PbsFingerprintAsync(context.TargetId, server, ct);
        if (seen.Fingerprint is not { } presented || !StorageFixRules.IsFingerprint(presented))
            return (null, F(Messages.Sante_Fix_Pbs_Unreachable, server, seen.Error ?? "?") + note);
        return Decide(id, server, config.Fingerprint, presented, seen.Trusted, seen.FromWilco, null, probe.Note);
    }

    public async Task<HealthFixDiagnosis> DiagnoseAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var (plan, blocker) = await PlanAsync(context, ct);
        if (plan is null)
            return new HealthFixDiagnosis(HealthFixService.CauseOf(context.Finding), Blocker: blocker);
        HealthFixComparisonDto[] comparisons =
        [
            new(Messages.Sante_Fix_Pbs_Stored, plan.Stored, plan.Presented, null, false),
            new(plan.Node is { } node ? F(Messages.Sante_Fix_Pbs_FromNode, node) : plan.FromWilco ? Messages.Sante_Fix_Pbs_Pinned : Messages.Sante_Fix_Pbs_Presented,
                plan.Presented, plan.Stored, null, true)
        ];
        var cause = F(plan.Remove ? Messages.Sante_Fix_Pbs_CauseTrusted : Messages.Sante_Fix_Pbs_Cause, plan.Server, plan.Storage)
                    + (plan.Note is { } note ? " " + note : "");
        return new HealthFixDiagnosis(cause, plan.Remove ? Messages.Sante_Fix_Pbs_GestureRemove : Messages.Sante_Fix_Pbs_Gesture, "bi-shield-check",
            plan.Storage, Comparisons: comparisons, Shown: Shown(plan));
    }

    /// <summary>Fingerprint seen by the person, and whether it would be removed: a confirmed update never becomes a removal.</summary>
    private static string Shown(Plan plan) => plan.Remove ? $"remove:{plan.Presented}" : plan.Presented;

    public async Task<OperationResult> ApplyAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var (plan, blocker) = await PlanAsync(context, ct);
        if (plan is null)
            throw ApiException.InvalidState(blocker ?? HealthFixService.CauseOf(context.Finding));
        // Only the fingerprint the person has seen is written: another one read since the dialog was opened is refused.
        if (!string.Equals(context.Shown?.Trim(), Shown(plan), StringComparison.OrdinalIgnoreCase))
            throw ApiException.Conflict(Messages.Sante_Fix_Changed);
        var datacenter = await inventory.GetDatacenterAsync(context.TargetId, ct);
        var started = time.GetUtcNow();
        var entry = new AuditContext
        {
            EntityName = plan.Storage, Datacenter = datacenter, Code = Code,
            Detail = AuditDetail.Of(plan.Remove ? nameof(Messages.Sante_Fix_Pbs_AuditRemove) : nameof(Messages.Sante_Fix_Pbs_Audit), plan.Storage, plan.Server)
        };
        try
        {
            // Recognised certificate: "delete=fingerprint", the node verifies with its authorities and follows the renewals; otherwise the new fingerprint.
            await clients.CreateWriter(datacenter, context.User)
                .PutAsync($"storage/{Uri.EscapeDataString(plan.Storage)}", [plan.Remove ? new("delete", "fingerprint") : new("fingerprint", plan.Presented)], ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await audit.LogAsync(context.User, AuditActions.Update, AuditEntityTypes.Datacenter, datacenter.Id,
                entry.Failed(ex.Message, time.GetUtcNow() - started));
            throw;
        }

        await audit.LogAsync(context.User, AuditActions.Update, AuditEntityTypes.Datacenter, datacenter.Id, entry with { Duration = time.GetUtcNow() - started });
        inventory.Invalidate(datacenter.Id);
        return new OperationResult();
    }
}

/// <summary>
///     disk-smart and disk-wearout: depending on the role of the disk (GET /nodes/{n}/disks/list). OSD: "Prepare the replacement", mark it out
///     (its data copied again, <c>ICephSetupService.TakeOutOsdAsync</c>: veto, audit, job), refused if the redundancy of the pools does not
///     allow it. Not an OSD: the attributes at fault (GET …/disks/smart), the estimated end of life, then "Prepare the
///     replacement" which takes offline each redundant ZFS pool of the disk ("zpool-offline", arming, ZfsDiskReplace audit; nothing is
///     erased nor stopped), or "Run a long test" ("smart-test", audit 2395). An LVM volume on the disk blocks "Prepare" (pvmove:
///     script verb to come). The choice goes into "shown".
/// </summary>
internal sealed class DiskReplacementFix(IInventoryService inventory, IProxmoxClientFactory clients, ICephService ceph, ICephSetupService setup, NodeSshService ssh)
    : IHealthFix
{
    public IReadOnlyCollection<string> Checks { get; } = [HealthCheckIds.Smart, HealthCheckIds.Wearout];
    public bool IsSafeAuto => false;
    public bool IsDeletion => false;

    /// <summary>
    ///     What the diagnosis chose: the OSD to mark out, or the disk to test (argument of "smart-test") on its node; other than an OSD, the ZFS
    ///     pools to take offline (pool, name of the disk in the pool) and the sheet shown.
    /// </summary>
    private sealed record Plan(string Cause, string? Blocker, int? Osd = null, string? Node = null, string? SmartArgument = null,
        IReadOnlyList<(string Pool, string Device)>? Offline = null, HealthFixWearDto? Wear = null);

    private async Task<Plan> PlanAsync(HealthFixContext context, CancellationToken ct)
    {
        var (node, dev) = StorageFixRules.SplitSubject(context.Subject);
        if (node is null)
            return new Plan(HealthFixService.CauseOf(context.Finding), F(Messages.Sante_Fix_Disk_Gone, dev, "?"));
        var datacenter = await inventory.GetDatacenterAsync(context.TargetId, ct);
        var reader = clients.CreateReader(datacenter);
        var at = $"nodes/{Uri.EscapeDataString(node)}/disks";
        List<PveDisk> disks;
        try
        {
            disks = await reader.GetAsync<List<PveDisk>>($"{at}/list", ct: ct);
        }
        catch (ApiException ex)
        {
            return new Plan(HealthFixService.CauseOf(context.Finding), F(Messages.Sante_Fix_Storage_Unread, ex.Message));
        }

        if (disks.FirstOrDefault(d => string.Equals(d.DevPath, dev, StringComparison.Ordinal)) is not { } disk)
            return new Plan(HealthFixService.CauseOf(context.Finding), F(Messages.Sante_Fix_Disk_Gone, dev, node));
        var role = StorageFixRules.RoleOf(disk.Used, disk.OsdId, disk.OsdIds);
        if (role == StorageDiskRole.Osd)
        {
            var osd = StorageFixRules.OsdOf(disk.OsdId, disk.OsdIds)!.Value;
            var overview = await ceph.GetOverviewAsync(context.TargetId, true, ct);
            var refusal = CephHealthFixRules.OutRefusal(overview.Pools, overview.Hosts.SelectMany(h => h.Osds), osd);
            return new Plan(F(Messages.Sante_Fix_Disk_Osd, dev, $"osd.{osd.ToString(CultureInfo.InvariantCulture)}"), refusal, osd);
        }

        var cause = role switch
        {
            StorageDiskRole.Zfs => F(Messages.Sante_Fix_Disk_Zfs, dev),
            StorageDiskRole.Lvm => F(Messages.Sante_Fix_Disk_Lvm, dev),
            StorageDiskRole.Unused => F(Messages.Sante_Fix_Disk_Unused, dev),
            _ => F(Messages.Sante_Fix_Disk_Other, dev, disk.Used)
        };
        var argument = NodeSshRules.SmartTestArgument(dev);
        var (offline, steps) = await PrepareStepsAsync(reader, at, disk, role, ct);
        (long? Reallocated, long? Written, long? Hours) figures = (null, null, null);
        try
        {
            var smart = await reader.GetAsync<PveDiskSmart>($"{at}/smart?disk={Uri.EscapeDataString(dev)}", ct: ct);
            figures = DiskFixRules.SmartFigures(smart.Attributes.Select(a => (a.Name, a.Raw)), smart.Text);
        }
        catch (ApiException)
        {
            // Unreadable SMART: the sheet shows the remaining life only.
        }

        var life = NodeHealthRules.Wearout(disk.Wearout);
        var wear = new HealthFixWearDto(dev, life, figures.Reallocated, figures.Written, figures.Hours,
            DiskFixRules.EndOfLife(life, figures.Hours, DateOnly.FromDateTime(DateTime.Today)), steps);
        return new Plan($"{cause} {Messages.Sante_Fix_Disk_SmartNext}", argument is null ? F(Messages.Sante_Fix_Disk_SmartPath, dev) : null, Node: node,
            SmartArgument: argument, Offline: offline, Wear: wear);
    }

    /// <summary>
    ///     Steps of "Prepare": each ZFS pool of which the disk is a leaf, refused if the pool is not healthy or if the disk has no
    ///     twin in it (leaf placed directly under the pool); an LVM disk, refused (pvmove to come). Empty list: nothing to prepare.
    /// </summary>
    private static async Task<(IReadOnlyList<(string Pool, string Device)> Offline, IReadOnlyList<DiskPrepDto> Steps)> PrepareStepsAsync(ProxmoxClient reader,
        string at, PveDisk disk, StorageDiskRole role, CancellationToken ct)
    {
        var offline = new List<(string, string)>();
        var steps = new List<DiskPrepDto>();
        if (role == StorageDiskRole.Lvm)
            steps.Add(new DiskPrepDto(DiskFixRules.KindLvm, disk.DevPath, Messages.Sante_Fix_Wear_LvmLater));
        if (role != StorageDiskRole.Zfs)
            return (offline, steps);
        try
        {
            foreach (var pool in await reader.GetAsync<List<PveZfsPool>>($"{at}/zfs", ct: ct))
            {
                var detail = await reader.GetAsync<PveZfsDetail>($"{at}/zfs/{Uri.EscapeDataString(pool.Name)}", ct: ct);
                if (Leaf(detail.Children, 0) is not { } found)
                    continue;
                var refusal = !string.Equals(pool.Health, "ONLINE", StringComparison.Ordinal) ? F(Messages.Sante_Fix_Wear_PoolNotHealthy, pool.Name, pool.Health)
                    : found.Depth <= 1 ? F(Messages.Sante_Fix_Wear_NoRedundancy, pool.Name)
                    : NodeSshRules.ZpoolOfflineArgument(pool.Name, found.Name) is null ? Messages.Sante_Fix_Zfs_Blocked
                    : null;
                steps.Add(new DiskPrepDto(DiskFixRules.KindZfs, pool.Name, refusal));
                if (refusal is null)
                    offline.Add((pool.Name, found.Name));
            }
        }
        catch (ApiException ex)
        {
            steps.Add(new DiskPrepDto(DiskFixRules.KindZfs, "?", F(Messages.Sante_Fix_Storage_Unread, ex.Message)));
        }

        return (offline, steps);

        (string Name, int Depth)? Leaf(IEnumerable<PveZfsVdev> children, int depth)
        {
            foreach (var child in children)
            {
                if (child.Children.Count == 0 && child.Name is { } name && DiskFixRules.Names(name, disk.DevPath, disk.ByIdLink))
                    return (name, depth);
                if (Leaf(child.Children, depth + 1) is { } inner)
                    return inner;
            }

            return null;
        }
    }

    private static string OsdShown(int osd) => $"osd.{osd.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>"Prepare" possible: at least one step, none refused.</summary>
    private static bool CanPrepare(Plan plan) => plan.Wear is { Steps.Count: > 0 } wear && wear.Steps.All(s => s.Refusal is null);

    public async Task<HealthFixDiagnosis> DiagnoseAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var plan = await PlanAsync(context, ct);
        if (plan.Osd is { } osd)
            return new HealthFixDiagnosis(plan.Cause, Messages.Sante_Fix_Disk_Gesture, "bi-box-arrow-right", OsdShown(osd), plan.Blocker, Shown: OsdShown(osd));
        if (plan.Node is not { } node)
            return new HealthFixDiagnosis(plan.Cause, Blocker: plan.Blocker);
        var label = $"{StorageFixRules.SplitSubject(context.Subject).Name} ({node})";
        return CanPrepare(plan) && context.Shown != DiskFixRules.Smart
            ? new HealthFixDiagnosis(plan.Cause, Messages.Sante_Fix_Wear_Prepare, "bi-wrench-adjustable", label, Shown: DiskFixRules.Prepare, Wear: plan.Wear)
            : new HealthFixDiagnosis(plan.Cause, Messages.Sante_Fix_Disk_SmartGesture, "bi-clipboard-pulse", label, plan.Blocker, Shown: DiskFixRules.Smart,
                Wear: plan.Wear);
    }

    public async Task<OperationResult> ApplyAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var plan = await PlanAsync(context, ct);
        if (plan.Osd is { } osd)
        {
            if (plan.Blocker is not null)
                throw ApiException.InvalidState(plan.Blocker);
            // The disk of a test became an OSD: never marked out without having been shown.
            HealthFixShown.Ensure(context, new HealthFixDiagnosis(plan.Cause, Shown: OsdShown(osd)));
            var job = await setup.TakeOutOsdAsync(context.TargetId, osd, context.User, ct);
            return new OperationResult { Job = job, OperationNumber = job.OperationNumber };
        }

        if (plan.Node is not { } node)
            throw ApiException.InvalidState(plan.Blocker ?? plan.Cause);
        var datacenter = await inventory.GetDatacenterAsync(context.TargetId, ct);
        if (context.Shown == DiskFixRules.Prepare)
        {
            if (!CanPrepare(plan) || plan.Offline is not { Count: > 0 } offline)
                throw ApiException.InvalidState(plan.Wear?.Steps.FirstOrDefault(s => s.Refusal is not null)?.Refusal ?? Messages.Sante_Fix_Zfs_Changed);
            foreach (var (pool, device) in offline)
                await HealthFixScript.RunAsync(ssh, datacenter, node, NodeSshCommand.ZpoolOffline, context.User, ct, NodeSshRules.ZpoolOfflineArgument(pool, device));
            return new OperationResult();
        }

        if (plan.Blocker is not null || plan.SmartArgument is not { } argument)
            throw ApiException.InvalidState(plan.Blocker ?? plan.Cause);
        HealthFixShown.Ensure(context, new HealthFixDiagnosis(plan.Cause, Shown: DiskFixRules.Smart));
        await HealthFixScript.RunAsync(ssh, datacenter, node, NodeSshCommand.SmartTest, context.User, ct, argument);
        return new OperationResult();
    }
}

/// <summary>
///     disk-zfs: diagnosis of the pool (GET /nodes/{n}/disks/zfs). Online pool (past errors): "Clear the errors and check",
///     "zpool-clear" then "zpool-scrub" (arming, audits 3336 and 3334). Degraded pool: the faulty disk
///     named (GET …/disks/zfs/{pool}), then "Bring back online" (zpool-clear, a disk faulted by its errors) or "Replace the
///     disk" with a free disk of the node that is large enough, by its stable name ("zpool-replace", ZfsDiskReplace audit), name retyped in the
///     dialog. The choice goes into "shown" and is checked again against the ground state read again.
/// </summary>
internal sealed class ZfsPoolFix(IInventoryService inventory, IProxmoxClientFactory clients, NodeSshService ssh) : IHealthFix
{
    public IReadOnlyCollection<string> Checks { get; } = [HealthCheckIds.ZfsPool];
    public bool IsSafeAuto => false;
    public bool IsDeletion => false;

    public async Task<HealthFixDiagnosis> DiagnoseAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        return (await PlanAsync(context, ct)).Diagnosis;
    }

    /// <summary>Diagnosis, and for a degraded pool the faulty disk (<paramref name="Faulted" />) and the retained choice.</summary>
    private sealed record Plan(HealthFixDiagnosis Diagnosis, string? Faulted = null);

    private async Task<Plan> PlanAsync(HealthFixContext context, CancellationToken ct)
    {
        var (node, pool) = StorageFixRules.SplitSubject(context.Subject);
        var cause = HealthFixService.CauseOf(context.Finding);
        if (node is null)
            return new Plan(new HealthFixDiagnosis(cause, Blocker: Messages.Sante_Fix_Zfs_Blocked));
        try
        {
            var datacenter = await inventory.GetDatacenterAsync(context.TargetId, ct);
            var reader = clients.CreateReader(datacenter);
            var pools = await reader.GetAsync<List<PveZfsPool>>($"nodes/{Uri.EscapeDataString(node)}/disks/zfs", ct: ct);
            if (pools.FirstOrDefault(p => string.Equals(p.Name, pool, StringComparison.Ordinal)) is not { Health: { Length: > 0 } health })
                return new Plan(new HealthFixDiagnosis(cause, Blocker: Messages.Sante_Fix_Zfs_Blocked));
            cause = F(Messages.Sante_Fix_Zfs_Cause, pool, node, health);
            if (NodeSshRules.ZpoolArgument(pool) is null)
                return new Plan(new HealthFixDiagnosis(cause, Blocker: Messages.Sante_Fix_Zfs_Blocked));
            if (string.Equals(health, "ONLINE", StringComparison.Ordinal))
                return new Plan(new HealthFixDiagnosis(cause, Messages.Sante_Fix_Zfs_Clear, "bi-eraser", $"{pool} ({node})"));

            var detail = await reader.GetAsync<PveZfsDetail>($"nodes/{Uri.EscapeDataString(node)}/disks/zfs/{Uri.EscapeDataString(pool)}", ct: ct);
            var tree = new List<(PveZfsVdev Vdev, int Depth)>();
            Flatten(detail.Children, 0);
            var faulted = DiskFixRules.Faulted(tree.Select(t => (t.Vdev.Name ?? "", t.Vdev.State ?? "", t.Vdev.Children.Count == 0)));
            var devices = tree.Select(t => new ZfsDeviceDto(t.Vdev.Name ?? "", t.Vdev.State ?? "", t.Depth,
                (t.Vdev.Read ?? 0) + (t.Vdev.Write ?? 0) + (t.Vdev.Cksum ?? 0), t.Vdev.Msg is { Length: > 0 } msg ? msg : null)).ToList();
            if (faulted is null || NodeSshRules.ZpoolOfflineArgument(pool, faulted) is null)
                return new Plan(new HealthFixDiagnosis(cause, Blocker: Messages.Sante_Fix_Zfs_NoFaulted,
                    Zfs: new HealthFixZfsDto(pool, devices, null, false, [])));
            cause = $"{cause} {F(Messages.Sante_Fix_Zfs_Faulted, faulted)}";

            var disks = await reader.GetAsync<List<PveDisk>>($"nodes/{Uri.EscapeDataString(node)}/disks/list", ct: ct);
            var leaves = devices.Where((d, i) => tree[i].Vdev.Children.Count == 0).Select(d => d.Name).ToList();
            var needed = disks.Where(d => leaves.Any(l => DiskFixRules.Names(l, d.DevPath, d.ByIdLink))).Select(d => d.Size).Max();
            var spares = disks
                .Where(d => (string.IsNullOrEmpty(d.Used) || d.Used == "unused") && d.OsdId is null or < 0 && d.OsdIds is null)
                .Select(d => new ZfsSpareDto(d.DevPath.Replace("/dev/", "", StringComparison.Ordinal), d.ByIdLink, d.Size, d.Model,
                    DiskFixRules.SpareRefusal(d.ByIdLink, d.Size, needed)))
                .ToList();
            var canOnline = DiskFixRules.CanOnline(devices.First(d => d.Name == faulted).State);
            var free = spares.Where(s => s.Refusal is null).Select(s => DiskFixRules.Replace(s.Path!)).ToList();
            var choice = context.Shown == DiskFixRules.Online && canOnline || context.Shown is not null && free.Contains(context.Shown)
                ? context.Shown
                : free.FirstOrDefault() ?? (canOnline ? DiskFixRules.Online : null);
            var replace = DiskFixRules.ReplacePath(choice) is not null;
            var zfs = new HealthFixZfsDto(pool, devices, faulted, canOnline, spares);
            return new Plan(choice is null
                ? new HealthFixDiagnosis(cause, Blocker: Messages.Sante_Fix_Zfs_NoSpare, Zfs: zfs)
                : new HealthFixDiagnosis(cause, replace ? Messages.Sante_Fix_Zfs_Replace : Messages.Sante_Fix_Zfs_Online, replace ? "bi-arrow-left-right" : "bi-plug",
                    $"{pool} ({node})", Shown: choice, Deletion: replace, Zfs: zfs), faulted);

            void Flatten(IEnumerable<PveZfsVdev> children, int depth)
            {
                foreach (var child in children)
                {
                    tree.Add((child, depth));
                    Flatten(child.Children, depth + 1);
                }
            }
        }
        catch (ApiException ex)
        {
            return new Plan(new HealthFixDiagnosis(cause, Blocker: F(Messages.Sante_Fix_Storage_Unread, ex.Message)));
        }
    }

    public async Task<OperationResult> ApplyAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var (diagnosis, faulted) = await PlanAsync(context, ct);
        var (node, pool) = StorageFixRules.SplitSubject(context.Subject);
        if (diagnosis.Gesture is null || diagnosis.Blocker is not null || node is null || NodeSshRules.ZpoolArgument(pool) is not { } argument)
            throw ApiException.InvalidState(diagnosis.Blocker ?? Messages.Sante_Fix_Zfs_Blocked);
        var datacenter = await inventory.GetDatacenterAsync(context.TargetId, ct);
        if (diagnosis.Zfs is null)
        {
            // Pool back ONLINE: only what the dialog showed goes, never "clear + scrub" after another choice was shown.
            if (context.Shown != diagnosis.Shown)
                throw ApiException.InvalidState(Messages.Sante_Fix_Zfs_Changed);
            await HealthFixScript.RunAsync(ssh, datacenter, node, NodeSshCommand.ZpoolClear, context.User, ct, argument);
            await HealthFixScript.RunAsync(ssh, datacenter, node, NodeSshCommand.ZpoolScrub, context.User, ct, argument);
            return new OperationResult();
        }

        // Degraded pool: only the choice shown by the dialog, checked again against the ground state read again (never a default choice).
        if (context.Shown is null || context.Shown != diagnosis.Shown)
            throw ApiException.InvalidState(Messages.Sante_Fix_Zfs_Changed);
        if (diagnosis.Shown == DiskFixRules.Online)
            await HealthFixScript.RunAsync(ssh, datacenter, node, NodeSshCommand.ZpoolClear, context.User, ct, argument);
        else if (NodeSshRules.ZpoolReplaceArgument(pool, faulted, DiskFixRules.ReplacePath(diagnosis.Shown)) is { } replace)
            await HealthFixScript.RunAsync(ssh, datacenter, node, NodeSshCommand.ZpoolReplace, context.User, ct, replace);
        else
            throw ApiException.InvalidState(Messages.Sante_Fix_Zfs_Changed);
        return new OperationResult();
    }
}

/// <summary>
///     disk-lvmthin-metadata: free space of the group (GET /nodes/{n}/disks/lvm) and proposed growth; group full: "free some space first".
///     "Grow the metadata": <c>lvextend --poolmetadatasize</c> through the "lvthin-meta" verb (arming, audit 3362).
/// </summary>
internal sealed class LvmThinMetadataFix(IInventoryService inventory, IProxmoxClientFactory clients, NodeSshService ssh) : IHealthFix
{
    public IReadOnlyCollection<string> Checks { get; } = [HealthCheckIds.LvmThinMetadata];
    public bool IsSafeAuto => false;
    public bool IsDeletion => false;

    public async Task<HealthFixDiagnosis> DiagnoseAsync(HealthFixContext context, CancellationToken ct) => (await PlanAsync(context, ct)).Diagnosis;

    private async Task<(HealthFixDiagnosis Diagnosis, string? Argument)> PlanAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var (node, name) = StorageFixRules.SplitSubject(context.Subject);
        var (vg, lv) = StorageFixRules.SplitSubject(name);
        var cause = HealthFixService.CauseOf(context.Finding);
        if (node is null || vg is null)
            return (new HealthFixDiagnosis(cause, Blocker: Messages.Sante_Fix_Lvm_Blocked), null);
        try
        {
            var datacenter = await inventory.GetDatacenterAsync(context.TargetId, ct);
            var reader = clients.CreateReader(datacenter);
            var path = $"nodes/{Uri.EscapeDataString(node)}/disks";
            var groups = await reader.GetAsync<JsonElement>($"{path}/lvm", ct: ct);
            var pool = (await reader.GetAsync<List<PveLvmThinPool>>($"{path}/lvmthin", ct: ct))
                .FirstOrDefault(p => p.Vg == vg && p.Lv == lv);
            var free = StorageFixRules.VgFree(groups, vg);
            if (pool?.MetadataSize is not > 0 || free is null)
                return (new HealthFixDiagnosis(cause, Blocker: Messages.Sante_Fix_Lvm_Blocked), null);
            if (StorageFixRules.MetadataGrowth(pool?.MetadataSize, free) is not { } growth)
                return (new HealthFixDiagnosis(cause, Blocker: string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_Lvm_Full, vg)), null);
            var line = string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_Lvm_Cause, vg, node, DisplayFormat.Bytes(free!.Value), DisplayFormat.Bytes(growth));
            return NodeSshRules.LvThinMetaArgument(vg, lv, growth) is { } argument
                ? (new HealthFixDiagnosis(line, Messages.Sante_Fix_Lvm_Gesture, "bi-arrows-angle-expand", $"{vg}/{lv} ({node})", Shown: argument), argument)
                : (new HealthFixDiagnosis(line, Blocker: Messages.Sante_Fix_Lvm_Blocked), null);
        }
        catch (ApiException ex)
        {
            return (new HealthFixDiagnosis(cause, Blocker: string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_Storage_Unread, ex.Message)), null);
        }
    }

    public async Task<OperationResult> ApplyAsync(HealthFixContext context, CancellationToken ct)
    {
        var (diagnosis, argument) = await PlanAsync(context, ct);
        var (node, _) = StorageFixRules.SplitSubject(context.Subject);
        if (argument is null || node is null)
            throw ApiException.InvalidState(diagnosis.Blocker ?? Messages.Sante_Fix_Lvm_Blocked);
        HealthFixShown.Ensure(context, diagnosis);
        var datacenter = await inventory.GetDatacenterAsync(context.TargetId, ct);
        await HealthFixScript.RunAsync(ssh, datacenter, node, NodeSshCommand.LvThinMeta, context.User, ct, argument);
        return new OperationResult();
    }
}

/// <summary>
///     storage-full: "Free up". Diagnosis: occupancy, space to free to go back below the warning threshold,
///     old backups of the storage (never the most recent one of a VM, never a protected one: kept, counted apart) and the preselection
///     (the oldest ones, just enough). Action: the ticked list (<c>Shown</c>) is checked again against a list read again at the time of the
///     action (409 refusal if a ticked backup has disappeared, has become the most recent or protected), then a job deletes only those volumes
///     (one step each, DELETE …/content/{volid} under the arming veto), audited under 3337 on success as well as failure. Never done on its own
///     (deletion), refused on a storage that another datacenter writes on, or may write on.
/// </summary>
internal sealed class StorageFullFix(IInventoryService inventory, IProxmoxClientFactory clients, ISettingsService settings, IJobRunner jobs, IAuditService audit,
    IPbsWriterService writers, BackupListCache? backupLists = null)
    : IHealthFix
{
    public IReadOnlyCollection<string> Checks { get; } = [HealthCheckIds.StorageFull];
    public bool IsSafeAuto => false;
    public bool IsDeletion => true;

    // "Free up" erases backups: same right as deleting them elsewhere (otherwise, a back door).
    public HealthFixRight Right { get; } = new(UserRoles.BackupVm, Capabilities.VmBackups);

    private sealed record Plan(DatacenterRecord Datacenter, string Node, string Storage, HealthFixReclaimDto Reclaim);

    public async Task<HealthFixDiagnosis> DiagnoseAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var cause = HealthFixService.CauseOf(context.Finding);
        try
        {
            if (await ReadAsync(context, ct) is not { } plan)
                return new HealthFixDiagnosis(cause, Blocker: string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_Full_NoNode, StorageFixRules.SplitSubject(context.Subject).Name));
            var reclaim = plan.Reclaim;
            if (reclaim.Items.Count == 0)
                return new HealthFixDiagnosis(string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_Full_Nothing, plan.Storage), Reclaim: reclaim);
            if (await SharedAsync(plan, ct) is { } shared)
                return new HealthFixDiagnosis(cause, Blocker: shared);
            var line = string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_Full_Cause, plan.Storage, reclaim.Items.Count, DisplayFormat.Bytes(reclaim.Items.Sum(b => b.Size)));
            return new HealthFixDiagnosis(line, Messages.Sante_Fix_Full_Gesture, "bi-trash",
                string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_Full_Target, plan.Storage, plan.Node),
                Shown: StorageReclaimRules.Format(StorageReclaimRules.Preselect(reclaim.Items, reclaim.Need)), Deletion: true, Reclaim: reclaim);
        }
        catch (ApiException ex)
        {
            return new HealthFixDiagnosis(cause, Blocker: string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_Storage_Unread, ex.Message));
        }
    }

    public async Task<OperationResult> ApplyAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var chosen = StorageReclaimRules.Parse(context.Shown);
        if (chosen.Count == 0)
            throw ApiException.Validation(Messages.Sante_Fix_Full_NoneChecked);
        // List read again at the time of the action: only the backups ticked AND still deletable go; otherwise nothing goes.
        var plan = await ReadAsync(context, ct) ?? throw ApiException.Conflict(Messages.Sante_Fix_Full_Changed);
        if (await SharedAsync(plan, ct) is { } shared)
            throw ApiException.InvalidState(shared);
        if (!StorageReclaimRules.StillValid(chosen, plan.Reclaim.Items))
            throw ApiException.Conflict(Messages.Sante_Fix_Full_Changed);
        var picked = chosen.ToHashSet(StringComparer.Ordinal);
        var backups = plan.Reclaim.Items.Where(b => picked.Contains(b.VolId)).ToList();
        var steps = backups.Select(b => new JobStep(string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_Full_Step, b.VolId),
            token => DeleteAsync(plan, b, context.User, token))).ToList();
        var title = string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_Full_Job, backups.Count, plan.Storage);
        return new OperationResult { Job = await jobs.StartAsync(ToolIds.StorageReclaim, title, plan.Datacenter, context.User, steps, 1, "/health") };
    }

    private async Task<string?> SharedAsync(Plan plan, CancellationToken ct) =>
        (await writers.BackupStorageSharingAsync(plan.Datacenter, plan.Storage, ct)).Refusal(plan.Storage);

    /// <summary>Deletes a backup (write under the arming veto), audited under 3337 on success as well as failure.</summary>
    private async Task<string?> DeleteAsync(Plan plan, ReclaimBackupDto backup, AppUser user, CancellationToken ct)
    {
        var entityType = StorageReclaimRules.IsContainer(backup.VolId) ? AuditEntityTypes.Container : AuditEntityTypes.VirtualMachine;
        var entityId = (backup.VmId ?? 0).ToString(CultureInfo.InvariantCulture);
        var details = new AuditContext { EntityName = backup.Name ?? plan.Storage, Datacenter = plan.Datacenter, Detail = backup.VolId };
        try
        {
            if (await SharedAsync(plan, ct) is { } shared)
                throw ApiException.InvalidState(shared);
            var upid = await clients.CreateWriter(plan.Datacenter, user).DeleteAsync(
                $"nodes/{Uri.EscapeDataString(plan.Node)}/storage/{Uri.EscapeDataString(plan.Storage)}/content/{Uri.EscapeDataString(backup.VolId)}", ct: ct);
            backupLists?.Invalidate(plan.Datacenter.Id);
            await audit.LogAsync(user, AuditActions.StorageBackupDelete, entityType, entityId, details with { Upid = upid });
            return upid is not null && upid.StartsWith("UPID:", StringComparison.Ordinal) ? upid : null;
        }
        catch (ApiException ex)
        {
            await audit.LogAsync(user, AuditActions.StorageBackupDelete, entityType, entityId, details.Failed(ex.Message));
            throw;
        }
    }

    /// <summary>Storage of the item read: node (online, the first that sees it if shared), occupancy, shared backups; null: no node.</summary>
    private async Task<Plan?> ReadAsync(HealthFixContext context, CancellationToken ct)
    {
        var (node, storage) = StorageFixRules.SplitSubject(context.Subject);
        var datacenter = await inventory.GetDatacenterAsync(context.TargetId, ct);
        var storages = await inventory.GetStoragesAsync(datacenter, ct);
        if (node is null)
        {
            var online = (await inventory.GetNodesAsync(datacenter, ct)).Where(n => n.Online).Select(n => n.Name).ToHashSet(StringComparer.Ordinal);
            node = storages.Where(s => s.Storage == storage && s.Active && online.Contains(s.Node)).Select(s => s.Node).Order(StringComparer.Ordinal).FirstOrDefault();
        }

        if (node is null)
            return null;
        var summary = storages.FirstOrDefault(s => s.Storage == storage && s.Node == node);
        var content = await clients.CreateReader(datacenter).GetAsync<List<PveStorageContent>>(
            $"nodes/{Uri.EscapeDataString(node)}/storage/{Uri.EscapeDataString(storage)}/content", new Dictionary<string, string?> { ["content"] = "backup" }, ct);
        var names = (await inventory.GetGuestsAsync(datacenter, ct)).GroupBy(g => g.VmId).ToDictionary(g => g.Key, g => g.First().Name);
        var foreign = StorageReclaimRules.Foreign(content.Select(c => (c.VolId, c.VmId, c.Notes)), names);
        var (items, kept) = StorageReclaimRules.Split(content.Select(c => new ReclaimBackupDto(c.VolId, foreign.Contains(c.VolId) ? null : c.VmId,
            c.VmId is { } id && !foreign.Contains(c.VolId) ? names.GetValueOrDefault(id) : null, c.CTime ?? 0, c.Size ?? 0, c.Protected == 1)), names.Keys.ToHashSet());
        var (used, total) = (summary?.Used ?? 0, summary?.Total ?? 0);
        var warning = (int)Math.Clamp(settings.GetInteger(HealthSettings.StorageWarningPercent), 1, 100);
        var backups = summary is null || summary.Content.Split(',').Contains("backup", StringComparer.Ordinal) || items.Count + kept.Count > 0;
        return new Plan(datacenter, node, storage,
            new HealthFixReclaimDto(storage, node, backups, used, total, warning, StorageReclaimRules.Need(used, total, warning), items, kept));
    }
}
