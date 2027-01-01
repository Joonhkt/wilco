using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>
///     Does a CRUSH rule spread the copies across sites? The spread level T (first choose/chooseleaf step
///     under the "step take") guarantees distinct sites when each site contains at most one bucket of type T with disks of
///     the rule's class: true for T = the site level or above (region…), and for a level below (room, rack…) only
///     if each site has just one. "Stretch" rule (step take on 2 sites or more): spreads. Unreadable map or rule: null (no
///     alert on missing data).
/// </summary>
public static partial class CephSiteRules
{
    /// <param name="rule">Name of the rule (reason shown).</param>
    /// <param name="takes">Its "step take" entries and their spread level.</param>
    /// <param name="osds">OSDs of the tree with their buckets.</param>
    /// <param name="size">Copies of the pool: a rule that puts that many (or more) per bucket of the level keeps them in one site; null: unknown.</param>
    public static CephSpreadVerdict? Spread(string rule, IReadOnlyList<CephRuleTake> takes, IReadOnlyList<CephOsdChain> osds, int? size = null)
    {
        ArgumentNullException.ThrowIfNull(takes);
        ArgumentNullException.ThrowIfNull(osds);
        var placed = osds.Select(o => (Osd: o, Site: SiteOf(o.Chain))).ToList();
        var siteNames = placed.Select(p => p.Site).OfType<string>().ToHashSet(StringComparer.Ordinal);
        if (takes.Select(t => t.Bucket).Where(siteNames.Contains).Distinct(StringComparer.Ordinal).Count() >= 2)
            return new CephSpreadVerdict(true);
        if (takes is not [{ Domain: { } domain } take, ..])
            return null;
        var under = placed.Where(p => p.Osd.Chain.Any(b => b.Name == take.Bucket)
                                      && (take.DeviceClass is null || string.Equals(p.Osd.DeviceClass, take.DeviceClass, StringComparison.Ordinal)))
            .Select(p => (p.Site, Bucket: DomainOf(p.Osd.Chain, domain)))
            .Where(p => p is { Site: not null, Bucket: not null }).ToList();
        if (under.Count == 0)
            return null;
        var sites = under.GroupBy(p => p.Site!, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => (Site: g.Key, Buckets: g.Select(p => p.Bucket!).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList())).ToList();
        if (sites.Count == 1)
            return new CephSpreadVerdict(false, F(Messages.CephSpread_OneSite, rule, sites[0].Site));
        // All copies in the first bucket of the level ("choose firstn 0 datacenter" then "chooseleaf firstn 2 host", pool with 2 copies),
        // except for a level above the sites (one bucket over several sites).
        var aboveSites = under.GroupBy(p => p.Bucket!, StringComparer.Ordinal).Any(g => g.Select(p => p.Site).Distinct(StringComparer.Ordinal).Count() >= 2);
        if (!aboveSites && size is { } copies && take.PerBucket is { } per && (per == 0 || copies <= per))
            return new CephSpreadVerdict(false, F(Messages.CephSpread_PerBucket, rule, per == 0 ? copies : per, domain, copies));
        return sites.FirstOrDefault(s => s.Buckets.Count >= 2) is { Site: not null } shared
            ? new CephSpreadVerdict(false, F(Messages.CephSpread_Shared, rule, domain, shared.Site, shared.Buckets.Count, string.Join(", ", shared.Buckets)))
            : new CephSpreadVerdict(true);
    }

    /// <summary>
    ///     One reading during the wait between two spread pools ("one pool at a time"): never move on to the next pool on a false "clean".
    ///     The rule change is only considered applied once PGs were seen moving (<paramref name="seenMoving" />) or once the delay
    ///     <paramref name="settle" /> has passed with nothing to move; HEALTH_ERR, or PGs inactive for at least <paramref name="settle" />: stop.
    /// </summary>
    /// <param name="overview">Ceph state, re-read.</param>
    /// <param name="seenMoving">PGs were already seen moving since the rule change.</param>
    /// <param name="inactiveFor">How long PGs have been continuously inactive (null: not at the previous reading).</param>
    /// <param name="elapsed">Time elapsed since the rule change.</param>
    /// <param name="settle">Delay for the rule to take effect (<c>ceph.sites.prise-regle</c>).</param>
    public static CephSpreadWait SpreadWait(CephOverviewDto overview, bool seenMoving, TimeSpan? inactiveFor, TimeSpan elapsed, TimeSpan settle)
    {
        ArgumentNullException.ThrowIfNull(overview);
        if (overview is { Available: true, Health: CephHealth.Err })
            return new CephSpreadWait(CephSpreadWaitState.Stop, Messages.CephSites_HealthErr);
        var inactive = overview.Available ? overview.Pgs.States.Where(s => !IsActive(s.State)).Sum(s => s.Count) : 0;
        if (inactive > 0 && inactiveFor >= settle)
            return new CephSpreadWait(CephSpreadWaitState.Stop, F(Messages.CephSpread_PgInactive, inactive, (long)settle.TotalSeconds), true);
        var issues = CephSetupRules.HealthIssues(overview, -1);
        var moving = overview.Available && (overview.Pgs.States.Any(s => !CephPgStates.IsClean(s.State)) || overview.Pgs.MisplacedObjects > 0);
        if (moving)
        {
            var why = issues.Count > 0 ? string.Join(Words.Semicolon, issues) : Messages.CephSpread_Misplaced;
            return new CephSpreadWait(CephSpreadWaitState.Moving, why, inactive > 0);
        }

        if (issues.Count > 0)
            return new CephSpreadWait(CephSpreadWaitState.Waiting, string.Join(Words.Semicolon, issues));
        return seenMoving || elapsed >= settle
            ? new CephSpreadWait(CephSpreadWaitState.Clean)
            : new CephSpreadWait(CephSpreadWaitState.Waiting, Messages.CephSpread_NotTaken);
    }

    private static bool IsActive(string? state) =>
        (state ?? "").Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Contains("active", StringComparer.Ordinal);

    /// <summary>Site of an OSD: <see cref="Place" /> over the buckets between the root (excluded) and its host (excluded).</summary>
    private static string? SiteOf(IReadOnlyList<(string Type, string Name)> chain)
    {
        var host = chain.ToList().FindIndex(b => b.Type == "host");
        var above = (host < 0 ? chain.Take(Math.Max(0, chain.Count - 1)) : chain.Take(host)).Where(b => b.Type != "root").ToList();
        return Place(above).Site;
    }

    /// <summary>Bucket of type <paramref name="domain" /> crossed by the OSD (the OSD itself for "osd"); null: none.</summary>
    private static string? DomainOf(IReadOnlyList<(string Type, string Name)> chain, string domain) =>
        chain.Where(b => b.Type == domain).Select(b => b.Name).FirstOrDefault();
}

public static partial class CephSiteRules
{
    /// <summary>
    ///     Health's "Spread the pools across sites": each pool that does not spread (<see cref="NeedsSpread" />) takes a rule that
    ///     already spreads (that of another pool of the same class, copies kept), otherwise the application's site rule (created if no
    ///     pool uses it, copies as in "Ceph sites"), without moving any node.
    /// </summary>
    public static CephSpreadPlan SpreadPlan(IReadOnlyList<CephOsdHostDto> hosts, IReadOnlyList<CephPoolDto> pools)
    {
        ArgumentNullException.ThrowIfNull(hosts);
        ArgumentNullException.ThrowIfNull(pools);
        var sites = SiteCount(Nodes(hosts));
        var planned = Plan(new CephSitesRequest(), hosts, pools).Pools;
        var spread = new List<CephPoolSpread>();
        foreach (var pool in pools.Where(p => NeedsSpread(p, sites)).OrderBy(p => p.Name, StringComparer.Ordinal))
        {
            if (CephHealthFixRules.SpreadRule(pools, pool.Name) is { } existing)
                spread.Add(new CephPoolSpread(pool.Name, existing, pool.Size, pool.MinSize, pool.BytesUsed));
            else if (planned.FirstOrDefault(p => p.Pool == pool.Name) is { } own)
                spread.Add(own);
        }

        var create = spread.Select(p => p.Rule).Distinct(StringComparer.Ordinal)
            .Where(r => RuleArgument(r) is not null && pools.All(p => p.CrushRule != r)).ToList();
        return new CephSpreadPlan(spread, create);
    }

    /// <summary>
    ///     Why the spread cannot start safely (null: it can): nothing to spread, Ceph not healthy (HEALTH_ERR, PGs, OSDs,
    ///     flags), site request refused (node without a site, too few nodes for the copies), or a site without an in-service disk of the
    ///     class of a pool (it would not get its copy).
    /// </summary>
    public static string? SpreadRefusal(CephOverviewDto overview, CephSpreadPlan plan)
    {
        ArgumentNullException.ThrowIfNull(overview);
        ArgumentNullException.ThrowIfNull(plan);
        if (plan.Pools.Count == 0)
            return Messages.CephFix_SpreadNothing;
        if (HealthReasons(overview) is { Count: > 0 } reasons)
            return F(Messages.CephFix_SpreadRefused, string.Join(Words.Semicolon, reasons));
        if (CephHealthFixRules.MinAboveCopies(plan.Pools, overview.Pools) is { } single)
            return single;
        if (plan.Pools.Any(p => IsOwnRule(p.Rule)) && Validate(new CephSitesRequest(), overview.Hosts, overview.Pools) is { } error)
            return error;
        var sites = Nodes(overview.Hosts).Where(h => h.Site is not null).GroupBy(h => h.Site!, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal).ToList();
        foreach (var spread in plan.Pools)
        {
            var deviceClass = overview.Pools.FirstOrDefault(p => p.Name == spread.Pool)?.DeviceClass;
            if (sites.FirstOrDefault(site => !site.SelectMany(h => h.Osds).Any(o => o.Up && o.In
                    && (deviceClass is null || string.Equals(o.DeviceClass, deviceClass, StringComparison.Ordinal)))) is { } empty)
                return F(Messages.CephSpread_SiteNoDisk, empty.Key, deviceClass ?? "", spread.Pool);
        }

        return null;
    }
}
