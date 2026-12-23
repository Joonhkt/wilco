using System.Globalization;
using System.Text;
using Entities.Models;
using Entities.Resources;
using Entities.Validation;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>Refusals of "New pool", field by field (the window states them below each field, as the person types; the API takes the first one).</summary>
public sealed record CephPoolCreateErrors(string? Name, string? Size, string? MinSize, string? PgNum, string? TargetSize, string? Other)
{
    public string? First => Name ?? Size ?? MinSize ?? PgNum ?? TargetSize ?? Other;
}

/// <summary>Refusals of "New CephFS", field by field.</summary>
public sealed record CephFsCreateErrors(string? Name, string? Mds, string? PgNum)
{
    public string? First => Name ?? Mds ?? PgNum;
}

/// <summary>
///     Metadata servers (MDS) for a new CephFS: <see cref="Free" /> the standby MDSs ("up:standby") that will serve it (the
///     first one becomes active), <see cref="Candidates" /> the nodes with Ceph and no MDS, <see cref="Proposed" /> those ticked by default (up
///     to one active and one standby).
/// </summary>
public sealed record CephMdsPlan(IReadOnlyList<string> Free, IReadOnlyList<string> Candidates, IReadOnlyList<string> Proposed)
{
    /// <summary>No free MDS: creating at least one is mandatory.</summary>
    public bool Required => Free.Count == 0;

    /// <summary>One active and one standby are already there: nothing to create.</summary>
    public bool Ready => Free.Count >= CephCreateRules.WantedMds;
}

/// <summary>
///     Pure core of "New pool" and "New CephFS" (Ceph page, numbers 32·57 to 32·59): refusals against a fresh reading of Ceph (name taken,
///     more copies than nodes with OSDs, unknown rule, node without Ceph), MDSs to create, parameters sent to the Proxmox API and command shown.
/// </summary>
public static class CephCreateRules
{
    /// <summary>One active MDS and one standby per CephFS.</summary>
    public const int WantedMds = 2;

    /// <summary>State of a standby MDS, ready to serve a CephFS.</summary>
    public const string StandbyState = "up:standby";

    /// <summary>Default CRUSH rule of Proxmox.</summary>
    public const string DefaultRule = "replicated_rule";

    /// <summary>Nodes that carry OSDs (one copy of each piece of data per node).</summary>
    public static IReadOnlyList<string> OsdHosts(CephCreatePlanDto plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return [.. plan.Nodes.Where(n => n.HasOsds).Select(n => n.Name).Order(StringComparer.Ordinal)];
    }

    /// <summary>Copies and minimum suggested by default: 3 / 2, fewer on a cluster with one or two nodes with OSDs.</summary>
    public static (int Size, int MinSize) DefaultCopies(CephCreatePlanDto plan)
    {
        var size = Math.Clamp(OsdHosts(plan).Count, 1, 3);
        return (size, size == 1 ? 1 : 2);
    }

    /// <summary>
    ///     Warning (never a refusal) for a pool with a single copy: size 1, or a minimum of one copy with at most 2 copies (one lost disk
    ///     is enough to lose data). Null: enough copies.
    /// </summary>
    public static string? SingleCopyWarning(int size, int minSize) => size == 1 || (minSize == 1 && size <= 2) ? Messages.CephPool_SingleCopy : null;

    /// <summary>The Proxmox storage is added only for an RBD pool (VM disks and containers).</summary>
    public static bool AddsStorage(CephPoolCreateRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return request.AddStorage && request.Application == "rbd";
    }

    /// <summary>Refusals of "New pool": the format (<see cref="ProxmoxValidator" />), then a fresh reading of Ceph (plan null: the format only).</summary>
    public static CephPoolCreateErrors PoolErrors(CephPoolCreateRequest request, CephCreatePlanDto? plan)
    {
        ArgumentNullException.ThrowIfNull(request);
        var name = ProxmoxValidator.CephNewPoolName(request.Name);
        var size = ProxmoxValidator.CephCopies(request.Size);
        var other = ProxmoxValidator.CephApplications.Contains(request.Application, StringComparer.Ordinal) ? null : Messages.CephCreate_Application;
        other ??= request.Autoscale is "on" or "warn" or "off" ? null : Messages.CephCreate_Autoscale;
        if (plan is not null)
        {
            if (name is null && plan.Pools.Contains(request.Name, StringComparer.Ordinal))
                name = F(Messages.CephCreate_PoolUsed, request.Name);
            else if (name is null && AddsStorage(request) && plan.Storages.Contains(request.Name, StringComparer.OrdinalIgnoreCase))
                name = F(Messages.CephCreate_StorageUsed, request.Name);
            size ??= HostsRefusal(request.Size, plan);
            if (request.CrushRule is { } rule && rule != DefaultRule && plan.CrushRules.Count > 0 && !plan.CrushRules.Contains(rule, StringComparer.Ordinal))
                other ??= F(Messages.CephCreate_UnknownRule, rule);
        }

        return new CephPoolCreateErrors(name, size, ProxmoxValidator.CephMinCopies(request.MinSize, request.Size), ProxmoxValidator.CephPgNum(request.PgNum),
            ProxmoxValidator.CephTargetGib(request.TargetGib), other);
    }

    /// <summary>More copies than nodes with OSDs: refusal that says how many there are and which ones carry none; otherwise null.</summary>
    public static string? HostsRefusal(int size, CephCreatePlanDto plan)
    {
        var hosts = OsdHosts(plan).Count;
        if (hosts == 0)
            return Messages.CephCreate_NoOsd;
        if (size <= hosts)
            return null;
        var without = plan.Nodes.Where(n => !n.HasOsds && n.State == CephNodeState.Ready).Select(n => n.Name).Order(StringComparer.Ordinal).ToList();
        return without.Count == 0
            ? F(Messages.CephCreate_NotEnoughHosts, size, hosts)
            : F(Messages.CephCreate_NotEnoughHostsWith, size, hosts, ObjectList.Block(without));
    }

    /// <summary>Parameters of POST /nodes/{node}/ceph/pool; the PG count, the rule and the target size only if given.</summary>
    public static IReadOnlyList<KeyValuePair<string, string?>> PoolForm(CephPoolCreateRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var form = new List<KeyValuePair<string, string?>>
        {
            new("name", request.Name), new("size", Num(request.Size)), new("min_size", Num(request.MinSize)), new("application", request.Application),
            new("pg_autoscale_mode", request.Autoscale)
        };
        if (request.PgNum is { } pg)
            form.Add(new("pg_num", Num(pg)));
        if (request.CrushRule is { } rule && rule != DefaultRule)
            form.Add(new("crush_rule", rule));
        if (request.TargetGib is { } gib)
            form.Add(new("target_size", Num(gib) + "G"));
        form.Add(new("add_storages", AddsStorage(request) ? "1" : "0"));
        return form;
    }

    /// <summary>Exact command shown below the fields ("pveceph pool create …"), in the order of the parameters sent.</summary>
    public static string PoolCommand(CephPoolCreateRequest request)
    {
        var builder = new StringBuilder("pveceph pool create ").Append(request.Name);
        foreach (var (key, value) in PoolForm(request).Skip(1))
            builder.Append(" --").Append(key).Append(' ').Append(value);
        return builder.ToString();
    }

    /// <summary>Free MDSs, nodes where one can be created, and those ticked by default (up to <see cref="WantedMds" /> in all, by name).</summary>
    public static CephMdsPlan MdsPlan(CephCreatePlanDto plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var free = plan.Mds.Where(m => m.State == StandbyState).Select(m => m.Host ?? m.Name).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var candidates = plan.Nodes.Where(n => n.State == CephNodeState.Ready && !HasMds(plan, n.Name)).Select(n => n.Name).Order(StringComparer.Ordinal).ToList();
        return new CephMdsPlan(free, candidates, [.. candidates.Take(Math.Max(0, WantedMds - free.Count))]);
    }

    /// <summary>An MDS already uses this node (by its node or its name, which is the node's name in Proxmox).</summary>
    public static bool HasMds(CephCreatePlanDto plan, string node)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return plan.Mds.Any(m => m.Host == node || m.Name == node);
    }

    /// <summary>Pools created by Proxmox for a CephFS: data and metadata.</summary>
    public static (string Data, string Metadata) FsPools(string name) => ($"{name}_data", $"{name}_metadata");

    /// <summary>
    ///     Refusals of "New CephFS" against a fresh reading of Ceph: name, CephFS, pools or storage already there, no MDS free or ticked, ticked
    ///     node without Ceph or that already has an MDS. A second CephFS is allowed (Ceph Pacific and later accept it).
    /// </summary>
    public static CephFsCreateErrors FsErrors(CephFsCreateRequest request, CephCreatePlanDto? plan)
    {
        ArgumentNullException.ThrowIfNull(request);
        var name = ProxmoxValidator.CephFsName(request.Name);
        string? mds = null;
        if (plan is not null)
        {
            var (data, metadata) = FsPools(request.Name);
            if (name is null && plan.FileSystems.Contains(request.Name, StringComparer.Ordinal))
                name = F(Messages.CephCreate_FsUsed, request.Name);
            else if (name is null && plan.Pools.FirstOrDefault(p => p == data || p == metadata) is { } pool)
                name = F(Messages.CephCreate_FsPoolUsed, pool);
            else if (name is null && request.AddStorage && plan.Storages.Contains(request.Name, StringComparer.OrdinalIgnoreCase))
                name = F(Messages.CephCreate_StorageUsed, request.Name);
            mds = MdsRefusal(request.MdsNodes, plan);
        }

        return new CephFsCreateErrors(name, mds, ProxmoxValidator.CephPgNum(request.PgNum, ProxmoxValidator.MinCephFsPgNum));
    }

    /// <summary>Nodes ticked for an MDS: refusal of the first unsuitable one, or no MDS at all; otherwise null.</summary>
    public static string? MdsRefusal(IReadOnlyList<string> nodes, CephCreatePlanDto plan)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        foreach (var node in nodes)
        {
            if (HasMds(plan, node))
                return F(Messages.CephCreate_MdsTaken, node);
            if (plan.Nodes.FirstOrDefault(n => n.Name == node) is not { State: CephNodeState.Ready })
                return F(Messages.CephCreate_MdsNoCeph, node);
        }

        if (nodes.Count == 0 && MdsPlan(plan).Required)
            return MdsPlan(plan).Candidates.Count == 0 ? Messages.CephCreate_MdsNoNode : Messages.CephCreate_MdsNone;
        return null;
    }

    /// <summary>Parameters of POST /nodes/{node}/ceph/fs/{name} (the name is in the path).</summary>
    public static IReadOnlyList<KeyValuePair<string, string?>> FsForm(CephFsCreateRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return [new("pg_num", Num(request.PgNum)), new("add-storage", request.AddStorage ? "1" : "0")];
    }

    /// <summary>Exact command shown when no MDS is to be created ("pveceph fs create …").</summary>
    public static string FsCommand(CephFsCreateRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return $"pveceph fs create --name {request.Name} --add-storage {(request.AddStorage ? 1 : 0)} --pg_num {Num(request.PgNum)}";
    }

    /// <summary>Created MDSs not ready yet according to the re-read list (missing or not "up:"); empty: all ready.</summary>
    public static IReadOnlyList<string> MdsNotReady(IReadOnlyList<string> created, IReadOnlyList<CephMdsDto> listed)
    {
        ArgumentNullException.ThrowIfNull(created);
        ArgumentNullException.ThrowIfNull(listed);
        return [.. created.Where(node => !listed.Any(m => (m.Host == node || m.Name == node) && m.State?.StartsWith("up:", StringComparison.Ordinal) == true))];
    }

    /// <summary>Name suggested by default: <paramref name="wanted" /> if it is free, otherwise followed by 2, 3… (after <paramref name="separator" />).</summary>
    public static string FreeName(string wanted, string separator, Func<string, bool> isFree)
    {
        ArgumentNullException.ThrowIfNull(isFree);
        if (isFree(wanted))
            return wanted;
        for (var i = 2; i < 100; i++)
        {
            var name = string.Create(CultureInfo.InvariantCulture, $"{wanted}{separator}{i}");
            if (isFree(name))
                return name;
        }

        return wanted;
    }

    private static string Num(long value) => value.ToString(CultureInfo.InvariantCulture);
}
