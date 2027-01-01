using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Proxmox;

/// <summary>Ceph view (Ceph page, health, PG report) assembled from the raw responses: pure core, without a call to Proxmox.</summary>
internal static class CephOverviewBuilder
{
    /// <summary>Internal Ceph pools: displayed, but left out of the PG computation (Ceph manages their size).</summary>
    private static readonly HashSet<string> _SystemPools = new(StringComparer.Ordinal) { ".mgr", "device_health_metrics" };

    public static CephOverviewDto Build(DatacenterRef datacenter, CephSnapshot snapshot, DateTimeOffset now)
    {
        var overview = new CephOverviewDto
        {
            Datacenter = datacenter,
            CheckedAt = now,
            Installed = snapshot.Installed,
            Error = snapshot.Error,
            Node = snapshot.Node,
            TargetPgPerOsd = CephPgCalculator.TargetPgPerOsd
        };
        if (!snapshot.Installed || snapshot.Error is not null)
            return overview;

        var status = snapshot.Status;
        var checks = CephStatusParser.Checks(status);
        var tree = snapshot.OsdTree is { } osdTree ? CephOsdTreeParser.Parse(osdTree, Messages.Ceph_NoHost) : null;
        var rules = snapshot.CrushMap is { } crushMap ? CephCrushMapParser.Rules(crushMap) : null;
        var counts = CephStatusParser.Osds(status);
        if (counts.Total == 0 && tree is not null)
        {
            var osds = tree.Hosts.SelectMany(h => h.Osds).ToList();
            counts = new CephOsdCountsDto { Total = osds.Count, Up = osds.Count(o => o.Up), In = osds.Count(o => o.In) };
        }

        var capacity = CephStatusParser.Capacity(status);
        var (pools, byRule) = Pools(snapshot.Pools ?? [], tree, rules, capacity?.Total ?? 0, counts);
        return overview with
        {
            Release = CephStatusParser.Release(status),
            Versions = (tree?.Hosts ?? []).Select(h => h.Version).Concat((tree?.Hosts ?? []).SelectMany(h => h.Osds).Select(o => o.Version))
                .OfType<string>().Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList(),
            Health = CephStatusParser.Health(status),
            Checks = checks,
            Capacity = capacity is null ? null : capacity with { Copies = CephPoolRules.AverageCopies(pools) },
            Pools = pools,
            Osds = counts,
            Hosts = tree?.Hosts ?? [],
            Monitors = CephStatusParser.Monitors(status),
            Managers = CephStatusParser.Managers(status),
            Pgs = CephStatusParser.Pgs(status),
            Flags = Flags(snapshot, tree, checks),
            Network = CephNetworkRules.Read(snapshot.NetworkModes),
            OsdsByRule = byRule,
            CrushRules = CrushRules(rules, snapshot.Pools ?? []),
            CrushRoots = CephCrushRuleRules.Roots(tree?.Chains),
            Unread = snapshot.Unread
        };
    }

    /// <summary>Rules of the map (CRUSH rules tab) and the pools that use them; unreadable map: none.</summary>
    private static IReadOnlyList<CephCrushRuleDto> CrushRules(IReadOnlyList<CephCrushRule>? rules, IReadOnlyList<PveCephPool> pools) =>
        rules is null
            ? []
            : rules.Select(r => (Rule: r, Take: r.Takes.Count > 0 ? r.Takes[0] : null)).Select(x => new CephCrushRuleDto
                {
                    Id = x.Rule.Id, Name = x.Rule.Name, Type = x.Rule.Type, Simple = x.Rule.Simple, Readable = x.Rule.Readable,
                    Root = x.Take?.Bucket, DeviceClass = x.Take?.DeviceClass, Domain = x.Take?.Domain, PerBucket = x.Take?.PerBucket,
                    Pools = [.. pools.Where(p => p.CrushRuleName == x.Rule.Name).Select(p => p.Name).Order(StringComparer.Ordinal)]
                })
                .OrderBy(r => r.Name, StringComparer.Ordinal)
                .ToList();

    /// <summary>
    ///     Presence and summary of Ceph of a datacenter (Datacenters page and detail page, dashboard widget) drawn from the status and the pools: state,
    ///     raw capacity, OSDs, active+clean PGs, unmuted alerts and flags (quoted by the OSDMAP_FLAGS alert). Without Ceph or unreadable,
    ///     only the presence and the error.
    /// </summary>
    public static CephDatacenterDto Presence(DatacenterRef datacenter, CephSnapshot snapshot)
    {
        var overview = Build(datacenter, snapshot, default);
        var presence = new CephDatacenterDto { Datacenter = datacenter, Installed = snapshot.Installed, Error = snapshot.Error };
        if (!overview.Available)
            return presence;
        return presence with
        {
            Health = overview.Health,
            Capacity = overview.Capacity,
            Osds = overview.Osds,
            PgsTotal = overview.Pgs.Total,
            PgsClean = overview.Pgs.Clean,
            PgsComplete = overview.Pgs.Complete,
            MonsDown = overview.Monitors.Count(m => !m.InQuorum),
            Alerts = overview.Checks.Count(c => !c.Muted),
            Flags = overview.Flags.Select(f => f.Name).ToList()
        };
    }

    /// <summary>PG report (Ceph tab of the Reports): data pools only, active alerts as text.</summary>
    public static CephReportDto Report(CephOverviewDto overview)
    {
        var notes = overview.Unread.ToList();
        if (overview.Available && !overview.OsdsByRule)
            notes.Add(Messages.Ceph_Pg_AllOsds);
        return new CephReportDto
        {
            Datacenter = overview.Datacenter,
            Available = overview.Available,
            Error = overview.Error,
            Health = overview.Health,
            HealthChecks = overview.Checks.Where(c => !c.Muted).Select(c => $"{c.Code} : {c.Message}").ToList(),
            Release = overview.Release,
            // All host versions: a mix (update in progress or incomplete) shows in the report.
            Version = CephPageRules.VersionsText(overview.Versions),
            Capacity = overview.Capacity,
            OsdsInFault = [.. overview.Hosts.SelectMany(h => h.Osds).Where(o => !o.Up || !o.In).OrderBy(o => o.Id)],
            OsdsTotal = overview.Osds.Total,
            OsdsUp = overview.Osds.Up,
            OsdsIn = overview.Osds.In,
            TargetPgPerOsd = overview.TargetPgPerOsd,
            OsdsByRule = overview.OsdsByRule,
            Notes = notes,
            Pools = overview.Pools.Where(p => !p.System).ToList()
        };
    }

    /// <summary>
    ///     MAX AVAIL of ceph df (data before replication), recovered from %USED: Ceph computes used / (used + raw available).
    ///     Null if the pool is empty or full (nothing to deduce from it) or if the replication is unknown.
    /// </summary>
    internal static long? MaxAvailable(long bytesUsed, double percentUsed, double rawUsedRate)
    {
        if (bytesUsed <= 0 || percentUsed is <= 0 or >= 1 || rawUsedRate <= 0)
            return null;
        return (long)(bytesUsed * (1 - percentUsed) / percentUsed / rawUsedRate);
    }

    /// <summary>
    ///     MAX AVAIL recovered from the stored data ("stored" of ceph df): %USED equals stored / (stored + MAX AVAIL), whatever the replication.
    ///     Null if the pool is empty or full.
    /// </summary>
    internal static long? MaxAvailableOfStored(long stored, double percentUsed) =>
        stored <= 0 || percentUsed is <= 0 or >= 1 ? null : (long)(stored * (1 - percentUsed) / percentUsed);

    /// <summary>
    ///     Pool data before replication and before compression ("stored" of ceph df, "logical_used" of the autoscaler): what the Proxmox
    ///     storage counts. Null if the autoscaler does not give it.
    /// </summary>
    internal static long? StoredBytes(PveCephPool pool) =>
        JsonRead.Long(JsonRead.Prop(pool.AutoscaleStatus, "logical_used")) is { } stored and > 0 ? stored : null;

    private static (IReadOnlyList<CephPoolDto> Pools, bool ByRule) Pools(IReadOnlyList<PveCephPool> raw, CephOsdTree? tree,
        IReadOnlyList<CephCrushRule>? rules, long capacity, CephOsdCountsDto counts)
    {
        var osds = tree?.Placements;
        var data = raw.Where(p => !_SystemPools.Contains(p.Name)).ToList();
        var results = CephPgCalculator.Compute(
            data.Select(p => new CephPgPool(p.Name, p.Size ?? 3, p.PgNum ?? 0, p.BytesUsed ?? 0, Ratio(p), p.TargetSize, RawUsedRate(p), p.CrushRuleName)).ToList(),
            osds, rules, capacity, counts.In > 0 ? counts.In : counts.Total);
        var computed = new Dictionary<string, CephPgResult>(StringComparer.Ordinal);
        for (var i = 0; i < data.Count; i++)
            computed.TryAdd(data[i].Name, results[i]);

        var pools = raw.Select(p => Pool(p, computed.GetValueOrDefault(p.Name), rules?.FirstOrDefault(r => r.Name == p.CrushRuleName)?.Spread(tree?.Chains, p.Size)))
            .OrderBy(p => p.System).ToList();
        return (pools, osds is not null && rules is not null && results.All(r => r.ByRule));
    }

    internal static CephPoolDto Pool(PveCephPool pool, CephPgResult? pg, CephSpreadVerdict? spread)
    {
        var percent = PercentUsed(pool);
        return new CephPoolDto
        {
            Name = pool.Name,
            Type = pool.Type,
            System = pg is null,
            Applications = Applications(pool.Applications),
            CrushRule = pool.CrushRuleName,
            SpreadsSites = spread?.Spreads,
            SitesWhy = spread?.Why,
            DeviceClass = pg?.DeviceClass,
            Osds = pg?.Osds ?? 0,
            PgNumFinal = pool.PgNumFinal,
            TargetSize = pool.TargetSize is > 0 ? pool.TargetSize : null,
            StoredBytes = StoredBytes(pool),
            MaxAvailable = StoredBytes(pool) is { } stored ? MaxAvailableOfStored(stored, percent) : MaxAvailable(pool.BytesUsed ?? 0, percent, RawUsedRate(pool)),
            Advice = pg?.Advice ?? CephPgAdvice.Unknown,
            PgSteps = pg?.Steps ?? [],
            BackfillBytes = pg?.BackfillBytes ?? 0,
            Size = pool.Size ?? 3,
            MinSize = pool.MinSize ?? 2,
            PgNum = pool.PgNum ?? 0,
            Autoscale = pool.Autoscale,
            QuotaBytes = pool.QuotaBytes is > 0 ? pool.QuotaBytes : null,
            QuotaUnknown = pool.QuotaBytes is null,
            BytesUsed = pool.BytesUsed ?? 0,
            RawUsedRate = RawUsedRate(pool),
            PercentUsed = percent,
            TargetRatio = Ratio(pool),
            DataShare = pg?.Share ?? 0,
            RecommendedPg = pg?.Recommended ?? 0
        };
    }

    private static double? Ratio(PveCephPool pool) => pool.TargetSizeRatio is > 0 ? pool.TargetSizeRatio : null;

    /// <summary>%USED as a 0..1 fraction (old Ceph versions gave it as a percentage).</summary>
    private static double PercentUsed(PveCephPool pool) => pool.PercentUsed switch
    {
        > 1 and double percent => Math.Min(percent / 100, 1),
        > 0 and double fraction => fraction,
        _ => 0
    };

    /// <summary>Replication factor: that of the autoscaler if given, otherwise size (replicated pool); 0 if unknown (erasure coding).</summary>
    internal static double RawUsedRate(PveCephPool pool)
    {
        if (JsonRead.Double(JsonRead.Prop(pool.AutoscaleStatus, "raw_used_rate")) is { } rate and > 0)
            return rate;
        return pool.Type == "erasure" ? 0 : pool.Size ?? 3;
    }

    /// <summary>Applications: object { "rbd": {} } (keys), or list depending on the version.</summary>
    private static IReadOnlyList<string> Applications(JsonElement? metadata) => metadata switch
    {
        { ValueKind: JsonValueKind.Object } value => value.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToList(),
        { ValueKind: JsonValueKind.Array } value => value.EnumerateArray().Select(e => JsonRead.Text(e)).OfType<string>().ToList(),
        _ => []
    };

    /// <summary>Flags set: GET /cluster/ceph/flags, otherwise those of the OSD tree (osd dump), otherwise those quoted by OSDMAP_FLAGS.</summary>
    private static IReadOnlyList<CephFlagDto> Flags(CephSnapshot snapshot, CephOsdTree? tree, IReadOnlyList<CephCheckDto> checks)
    {
        if (snapshot.Flags is { } flags)
            return CephFlagsParser.FromApi(flags);
        if (tree is not null)
            return CephFlagsParser.FromList(tree.Flags);
        return CephFlagsParser.FromList(CephFlagsParser.FromCheck(checks.FirstOrDefault(c => c.Code == "OSDMAP_FLAGS")?.Message));
    }
}
