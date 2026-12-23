using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>Kind of Ceph service restarted by "Align" and "Restart Ceph on a node" (MDS included).</summary>
public enum CephAlignKind
{
    Monitor,
    Manager,
    Osd,
    Mds
}

/// <summary>
///     Ceph service of a node (OSD: its number, MDS: its name), named as Proxmox asks for on restart: "mon.pve1", "mgr.pve1",
///     "osd.3", "mds.pve1".
/// </summary>
public sealed record CephAlignService(CephAlignKind Kind, string Node, int? OsdId = null, string? MdsName = null)
{
    /// <summary>Name of the service for POST /nodes/{node}/ceph/restart (monitor and manager bear the node name, the MDS its own).</summary>
    public string Name => Kind switch
    {
        CephAlignKind.Monitor => $"mon.{Node}",
        CephAlignKind.Manager => $"mgr.{Node}",
        CephAlignKind.Mds => $"mds.{MdsName ?? Node}",
        _ => CephSetupRules.OsdName(OsdId ?? -1)
    };

    /// <summary>Identifier passed to "ceph … ok-to-stop": monitor name, OSD number, MDS name; null for a manager (Ceph has none).</summary>
    public string? StopId => Kind switch
    {
        CephAlignKind.Monitor => Node,
        CephAlignKind.Osd => OsdId?.ToString(System.Globalization.CultureInfo.InvariantCulture),
        CephAlignKind.Mds => MdsName ?? Node,
        _ => null
    };
}

/// <summary>
///     What "Align" will do on a node: from which version to which version, and the services to restart, in order: monitor,
///     manager, then the OSDs one by one.
/// </summary>
public sealed record CephAlignPlan(string Node, string From, string To, IReadOnlyList<CephAlignService> Services)
{
    public bool HasMonitor => Services.Any(s => s.Kind == CephAlignKind.Monitor);

    public bool HasManager => Services.Any(s => s.Kind == CephAlignKind.Manager);

    public IReadOnlyList<CephAlignService> Osds => [.. Services.Where(s => s.Kind == CephAlignKind.Osd)];

    public IReadOnlyList<CephAlignService> Mds => [.. Services.Where(s => s.Kind == CephAlignKind.Mds)];
}

/// <summary>
///     "Align" (Ceph page, "Mixed Ceph versions" banner, pure core, tested): a node whose Ceph is behind receives its
///     Ceph packages (SSH key), then its services are restarted one at a time, in Ceph's order for an update: monitor, manager,
///     OSDs; each one is expected back with healthy placement groups (PGs) before the next. Refused when Ceph is not healthy or when a
///     monitor is out of quorum: restarting one more service would lose data or the quorum.
/// </summary>
public static class CephAlignRules
{
    /// <summary>
    ///     Plan for this node from a fresh reading of Ceph; null when Ceph is unreadable, or when the node is not behind (it has the latest
    ///     version, or no version was read). The OSDs are taken in number order, then the node's MDSs when their list is given.
    /// </summary>
    public static CephAlignPlan? Plan(CephOverviewDto overview, string node, IReadOnlyList<CephMdsDto>? mds = null)
    {
        ArgumentNullException.ThrowIfNull(overview);
        if (!overview.Available || CephPageRules.Mixed(overview.Hosts) is not { } mixed || mixed.Behind.FirstOrDefault(b => b.Host == node) is not { } behind)
            return null;
        return new CephAlignPlan(node, behind.Version, mixed.Newest, Services(overview, node, mds));
    }

    /// <summary>
    ///     "Restart Ceph on a node" (Tools › Ceph): the node's daemons in the order of a Ceph update (monitor, manager,
    ///     OSDs by number, then its MDSs), for any node that carries one, up to date or not. Null when Ceph is unreadable or the node has no daemon.
    /// </summary>
    public static CephAlignPlan? RestartPlan(CephOverviewDto overview, string node, IReadOnlyList<CephMdsDto> mds)
    {
        ArgumentNullException.ThrowIfNull(overview);
        if (!overview.Available || Services(overview, node, mds) is not { Count: > 0 } services)
            return null;
        var version = overview.Hosts.FirstOrDefault(h => h.Name == node)?.Version ?? "";
        return new CephAlignPlan(node, version, version, services);
    }

    /// <summary>
    ///     Reasons to refuse "Restart Ceph on a node", all of them: Ceph unreadable or in error, no daemon on the node, PGs not healthy, OSD
    ///     out of service, flags that suspend recovery, monitor out of quorum. Empty: possible.
    /// </summary>
    public static IReadOnlyList<string> RestartRefusals(CephOverviewDto overview, string node, IReadOnlyList<CephMdsDto> mds)
    {
        ArgumentNullException.ThrowIfNull(overview);
        if (!overview.Available)
            return [Messages.CephOsd_Health_Unreadable];
        return RestartPlan(overview, node, mds) is null ? [F(Messages.CephRestart_NoDaemon, node)] : HealthAndQuorum(overview);
    }

    /// <summary>MDS serving a CephFS ("up:active").</summary>
    public static bool IsActiveMds(IReadOnlyList<CephMdsDto> mds, string name) =>
        mds.Any(m => m.Name == name && m.State == "up:active");

    /// <summary>Another MDS is on standby ("up:standby", "up:standby-replay") and can take over.</summary>
    public static bool HasStandbyMds(IReadOnlyList<CephMdsDto> mds, string name) =>
        mds.Any(m => m.Name != name && m.State is "up:standby" or "up:standby-replay");

    /// <summary>Monitor, manager, OSDs by number, then the running MDSs carried by the node (by name).</summary>
    private static List<CephAlignService> Services(CephOverviewDto overview, string node, IReadOnlyList<CephMdsDto>? mds)
    {
        var services = new List<CephAlignService>();
        if (overview.Monitors.Any(m => m.Name == node))
            services.Add(new CephAlignService(CephAlignKind.Monitor, node));
        if (overview.Managers.Active == node || overview.Managers.Standbys.Contains(node, StringComparer.Ordinal))
            services.Add(new CephAlignService(CephAlignKind.Manager, node));
        services.AddRange((overview.Hosts.FirstOrDefault(h => h.Name == node)?.Osds ?? []).OrderBy(o => o.Id).Select(o => new CephAlignService(CephAlignKind.Osd, node, o.Id)));
        services.AddRange((mds ?? []).Where(m => m.Host == node && m.State?.StartsWith("up:", StringComparison.Ordinal) == true)
            .OrderBy(m => m.Name, StringComparer.Ordinal).Select(m => new CephAlignService(CephAlignKind.Mds, node, MdsName: m.Name)));
        return services;
    }

    /// <summary>
    ///     Reasons to refuse, all of them: Ceph unreadable or in error, node not behind, PGs not healthy, OSD out of service, flags that suspend
    ///     recovery, monitor out of quorum. A noout flag already set does not refuse (left as is, as when restarting an OSD).
    ///     Empty: possible.
    /// </summary>
    public static IReadOnlyList<string> Refusals(CephOverviewDto overview, string node)
    {
        ArgumentNullException.ThrowIfNull(overview);
        if (!overview.Available)
            return [Messages.CephOsd_Health_Unreadable];
        return Plan(overview, node) is null ? [F(Messages.CephAlign_NotBehind, node)] : HealthAndQuorum(overview);
    }

    private static List<string> HealthAndQuorum(CephOverviewDto overview)
    {
        var reasons = new List<string>(CephSiteRules.HealthReasons(overview));
        if (CephSetupRules.StuckFlags(overview.Flags.Select(f => f.Name), CephSetupRules.RestartFlags) is { } stuck)
            reasons.Add(stuck);
        var outOfQuorum = overview.Monitors.Where(m => !m.InQuorum).Select(m => m.Name).Order(StringComparer.Ordinal).ToList();
        if (outOfQuorum.Count > 0)
            reasons.Add(F(Messages.CephAlign_MonitorOut, ObjectList.Block(outOfQuorum)));
        return reasons;
    }

    /// <summary>
    ///     The service is back according to a fresh reading of Ceph: monitor in the quorum, manager active or standby, OSD "up" and "in" as before,
    ///     MDS listed again as active or standby (<paramref name="mds" />: list re-read).
    /// </summary>
    public static bool IsBack(CephOverviewDto overview, CephAlignService service, bool osdWasIn = true, IReadOnlyList<CephMdsDto>? mds = null)
    {
        ArgumentNullException.ThrowIfNull(overview);
        ArgumentNullException.ThrowIfNull(service);
        return service.Kind switch
        {
            CephAlignKind.Monitor => overview.Monitors.Any(m => m.Name == service.Node && m.InQuorum),
            CephAlignKind.Manager => overview.Managers.Active == service.Node || overview.Managers.Standbys.Contains(service.Node, StringComparer.Ordinal),
            CephAlignKind.Mds => (mds ?? []).Any(m => m.Name == (service.MdsName ?? service.Node) && m.State is "up:active" or "up:standby" or "up:standby-replay"),
            _ => CephSetupRules.IsBack(overview.Hosts.SelectMany(h => h.Osds).FirstOrDefault(o => o.Id == service.OsdId), osdWasIn)
        };
    }

    /// <summary>Ceph is healthy again: all PGs clean, no OSD out of service (the next service can be restarted).</summary>
    public static bool IsSettled(CephOverviewDto overview)
    {
        ArgumentNullException.ThrowIfNull(overview);
        return overview.Available && CephSetupRules.HealthIssues(overview, -1).Count == 0;
    }

    /// <summary>Final check: the node is no longer behind (null: aligned), otherwise its version and the expected one, in one sentence.</summary>
    public static string? Verify(CephOverviewDto overview, string node)
    {
        ArgumentNullException.ThrowIfNull(overview);
        if (!overview.Available)
            return Messages.CephOsd_Health_Unreadable;
        return CephPageRules.Mixed(overview.Hosts) is { } mixed && mixed.Behind.FirstOrDefault(b => b.Host == node) is { } behind
            ? F(Messages.CephAlign_NotAligned, node, behind.Version, mixed.Newest)
            : null;
    }

    /// <summary>Nodes behind according to a fresh reading of Ceph (scheduler), by name; empty when Ceph is unreadable or already aligned.</summary>
    public static IReadOnlyList<string> Behind(CephOverviewDto overview)
    {
        ArgumentNullException.ThrowIfNull(overview);
        return !overview.Available || CephPageRules.Mixed(overview.Hosts) is not { } mixed
            ? []
            : [.. mixed.Behind.Select(b => b.Host).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
    }

    /// <summary>
    ///     noout set by this "Align" or "Restart Ceph" job (outcome of its noout step) and never removed (outcome of its noout end):
    ///     once the job is over (usually interrupted by an API restart), its noout has to be removed.
    /// </summary>
    public static bool LeftNoout(JobDto job)
    {
        ArgumentNullException.ThrowIfNull(job);
        return job.Tool is ToolIds.CephAlign or ToolIds.CephRestart && job.IsFinished
               && job.Steps.Any(s => LanguageScope.InAnyLanguage(() => Done(s, Messages.CephAlign_Step_Noout, Messages.CephAlign_NooutSet)))
               && !job.Steps.Any(s => LanguageScope.InAnyLanguage(() => Done(s, Messages.CephAlign_Step_NooutEnd, Messages.Maintenance_NooutUnset)));
    }

    /// <summary>Completed step (successful or with a warning) with this label and this outcome.</summary>
    private static bool Done(JobStepDto step, string label, string message) =>
        step.Label == label && step.State is JobState.Ok or JobState.Warning && step.Message == message;
}
