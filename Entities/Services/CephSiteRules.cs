using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>
///     Ceph sites (pure core, tested): a node is placed in a site (CRUSH bucket of type datacenter, under the default root), and
///     optionally in a zone of that site (room, rack: bucket of type room under the site); its disks follow it. A CRUSH rule
///     then spreads the copies of a pool across the sites. Two sites: "2 per site at most" (3 copies: 2 + 1, or 4: 2 per site), the 2
///     copies of a site in 2 different zones when each node has a zone and each site at least 2 zones; three sites or more: one
///     copy per site. A pool that targets only one disk class (ssd…) keeps it: one rule per class. Back to fewer than 2 sites: the
///     pools on a site rule return to a per-node rule, before any move. The rules are created by the maintenance
///     script (wilco_sites_1, wilco_sites_2, wilco_sites_2z, followed by _class; wilco_hosts_class), the rule and the copies
///     of a pool are written through the Proxmox API.
/// </summary>
public static partial class CephSiteRules
{
    /// <summary>Prefix of the site rules created by the application; then: copies per site at most ("z": 2 zones per site), then "_class".</summary>
    public const string RulePrefix = "wilco_sites_";

    /// <summary>Prefix of the per-node rules for a disk class created by the application (back to fewer than 2 sites).</summary>
    public const string HostRulePrefix = "wilco_hosts_";

    /// <summary>Proxmox's per-node rule, all classes: the one for a pool that leaves the sites without a class.</summary>
    public const string DefaultRule = "replicated_rule";

    /// <summary>Argument of "crush-site" that brings the node back outside any site (under the root).</summary>
    public const string NoSite = "_";

    /// <summary>
    ///     CRUSH rule for <paramref name="perSite" /> copies per site at most (1 or 2); <paramref name="byZone" />: the 2 copies of a site
    ///     in 2 different zones; <paramref name="deviceClass" />: only the disks of that class.
    /// </summary>
    public static string RuleName(int perSite, bool byZone = false, string? deviceClass = null) =>
        RulePrefix + perSite.ToString(CultureInfo.InvariantCulture) + (byZone && perSite == 2 ? "z" : "") + (deviceClass is null ? "" : "_" + deviceClass);

    /// <summary>Per-node rule for a pool that leaves the sites: Proxmox's own, or the one for its disk class.</summary>
    public static string HostRuleName(string? deviceClass) => deviceClass is null ? DefaultRule : HostRulePrefix + deviceClass;

    /// <summary>
    ///     Argument of "crush-rule" that creates <paramref name="rule" />: what follows wilco_sites_ ("2z_ssd"), "h_class" for
    ///     wilco_hosts_class; null: rule that does not have to be created (replicated_rule).
    /// </summary>
    public static string? RuleArgument(string rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        return rule.StartsWith(RulePrefix, StringComparison.Ordinal) ? rule[RulePrefix.Length..]
            : rule.StartsWith(HostRulePrefix, StringComparison.Ordinal) ? "h_" + rule[HostRulePrefix.Length..]
            : null;
    }

    /// <summary>Name entered, brought to its canonical form (lowercase, no surrounding blanks); null: no site (or no zone).</summary>
    /// <summary>
    ///     Site and zone of a node from the CRUSH buckets crossed under the root down to it (sites stored as "zone",
    ///     "region" or "rack" are read too): the site is the bucket of type datacenter if there is one, otherwise the first level
    ///     under the root, whatever its type; the zone, the bucket of type room under the site, otherwise the next level. Without a bucket:
    ///     neither.
    /// </summary>
    /// <param name="chain">Buckets crossed, from the root (excluded) to the node (excluded): type and name.</param>
    public static (string? Site, string? Zone) Place(IReadOnlyList<(string Type, string Name)> chain)
    {
        ArgumentNullException.ThrowIfNull(chain);
        if (chain.Count == 0)
            return (null, null);
        var index = chain.ToList().FindIndex(b => b.Type == "datacenter");
        index = index < 0 ? 0 : index;
        var below = chain.Skip(index + 1).ToList();
        var zone = below.Where(b => b.Type == "room").Select(b => b.Name).FirstOrDefault() ?? below.Select(b => b.Name).FirstOrDefault();
        return (chain[index].Name, zone);
    }

    public static string? Normalize(string? site) => TextRules.NullIfBlank(site);

    /// <summary>
    ///     Site or zone name accepted, like a CRUSH bucket: a letter or digit then letters, digits, "-", "_" or "." (64 at
    ///     most), never "default"; case is kept (a name already in the map is never renamed).
    /// </summary>
    public static bool IsSiteName(string? site) => site is not null && site != "default" && SiteRegex().IsMatch(site);

    /// <summary>Disk class accepted in a rule name: lowercase letters, digits, "_" (16 at most).</summary>
    public static bool IsClassName(string? deviceClass) => deviceClass is not null && ClassRegex().IsMatch(deviceClass);

    /// <summary>Copies per site at most, by number of sites (null: fewer than 2 sites, nothing to spread).</summary>
    public static int? PerSite(int sites) => sites switch { < 2 => null, 2 => 2, _ => 1 };

    /// <summary>
    ///     Desired copies of a pool: two sites, 4 (2 per site) or 3 (2 + 1); three sites or more, one per site: those of the pool, no more
    ///     than there are sites nor than 3 (min_size 2); fewer than 2 sites, those of the pool.
    /// </summary>
    public static (int Size, int MinSize) Copies(int sites, bool fourCopies, int size, int minSize)
    {
        if (sites == 2)
            return (fourCopies ? 4 : 3, 2);
        if (sites < 3)
            return (size, minSize);
        var copies = Math.Min(Math.Min(size, sites), 3);
        // Never min_size = size from 2 copies up: losing a site (the point of the spread) must not freeze writes.
        return (copies, Math.Max(1, Math.Min(2, copies - 1)));
    }

    /// <summary>Ceph nodes for the site rules: without the group of OSDs outside any host (<see cref="Messages.Ceph_NoHost" />), which is not a node.</summary>
    public static IReadOnlyList<CephOsdHostDto> Nodes(IEnumerable<CephOsdHostDto> hosts) =>
        hosts.Where(h => !string.Equals(h.Name, Messages.Ceph_NoHost, StringComparison.Ordinal)).ToList();

    /// <summary>Distinct sites among the Ceph nodes.</summary>
    public static int SiteCount(IEnumerable<CephOsdHostDto> hosts) => hosts.Select(h => h.Site).OfType<string>().Distinct(StringComparer.Ordinal).Count();

    /// <summary>
    ///     Do the 2 copies of a site go to 2 different zones ("2z" rule)? Only with 2 copies per site, if each node has a site
    ///     and a zone and each site at least 2 zones: otherwise CRUSH would find too few zones, and the "2" rule (2 nodes) is kept.
    /// </summary>
    public static bool ByZone(int? perSite, IEnumerable<(string? Site, string? Zone)> places)
    {
        ArgumentNullException.ThrowIfNull(places);
        var all = places.ToList();
        return perSite == 2 && all.Count > 0 && all.All(p => p is { Site: not null, Zone: not null })
            && all.GroupBy(p => p.Site, StringComparer.Ordinal).All(site => site.Select(p => p.Zone).Distinct(StringComparer.Ordinal).Count() >= 2);
    }

    /// <summary>
    ///     Final site and zone of each Ceph node: those requested, otherwise today's (never a zone without a site). A name typed with
    ///     different case from a name already in the map takes the one from the map (never renamed); otherwise the first spelling in the request.
    /// </summary>
    public static IReadOnlyDictionary<string, (string? Site, string? Zone)> FinalPlaces(CephSitesRequest request, IReadOnlyList<CephOsdHostDto> hosts)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(hosts);
        var known = Nodes(hosts).SelectMany(h => new[] { h.Site, h.Zone }).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        string? Canon(string? name)
        {
            if (Normalize(name) is not { } trimmed)
                return null;
            if (known.FirstOrDefault(k => string.Equals(k, trimmed, StringComparison.OrdinalIgnoreCase)) is { } existing)
                return existing;
            known.Add(trimmed);
            return trimmed;
        }

        var asked = request.Nodes.GroupBy(n => n.Node, StringComparer.Ordinal).Select(g => (g.Key, Site: Canon(g.Last().Site), Zone: Canon(g.Last().Zone)))
            .ToDictionary(g => g.Key, g => (g.Site, g.Zone), StringComparer.Ordinal);
        return Nodes(hosts).ToDictionary(h => h.Name, h =>
        {
            var (site, zone) = asked.TryGetValue(h.Name, out var place) ? place : (h.Site, h.Zone);
            return (site, site is null ? null : zone);
        }, StringComparer.Ordinal);
    }

    /// <summary>Distinct sites once the request is done, even if it is refused (the dialog keeps its copy choices).</summary>
    public static int Sites(CephSitesRequest request, IReadOnlyList<CephOsdHostDto> hosts) =>
        FinalPlaces(request, hosts).Values.Select(p => p.Site).OfType<string>().Distinct(StringComparer.Ordinal).Count();

    /// <summary>
    ///     Why "4 copies" is impossible (two sites, fewer than 2 nodes in a site, a replicated pool); null: possible, or not
    ///     applicable (not two sites, no pool to spread).
    /// </summary>
    public static string? FourCopiesRefusal(CephSitesRequest request, IReadOnlyList<CephOsdHostDto> hosts, IReadOnlyList<CephPoolDto> pools)
    {
        ArgumentNullException.ThrowIfNull(pools);
        var final = FinalPlaces(request, hosts);
        if (Sites(request, hosts) != 2 || Spreadable(pools).FirstOrDefault() is not { } pool)
            return null;
        var placeable = final.Values.Where(p => p.Site is not null).GroupBy(p => p.Site, StringComparer.Ordinal).Sum(g => Math.Min(g.Count(), 2));
        return placeable < 4 ? F(Messages.CephSites_TooFewNodes, pool.Name, 4) : null;
    }

    /// <summary>
    ///     Request refused and why (null: accepted): unknown node, name invalid or already taken (a node, a site, a zone of another site),
    ///     zone without a site, node without a site although the copies are spread, too few nodes per site for the copies of a pool, disk
    ///     class of a pool that a rule name cannot carry.
    /// </summary>
    public static string? Validate(CephSitesRequest request, IReadOnlyList<CephOsdHostDto> hosts, IReadOnlyList<CephPoolDto> pools)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(hosts);
        ArgumentNullException.ThrowIfNull(pools);
        var names = Nodes(hosts).Select(h => h.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var node in request.Nodes)
        {
            if (!names.Contains(node.Node))
                return F(Messages.CephSites_Node, node.Node);
            var zone = Normalize(node.Zone);
            if (Normalize(node.Site) is not { } site)
            {
                if (zone is not null)
                    return F(Messages.CephSites_ZoneNoSite, node.Node);
                continue;
            }

            if (!IsSiteName(site))
                return F(Messages.CephSites_Name, site);
            if (names.Contains(site))
                return F(Messages.CephSites_NameIsHost, site);
            if (zone is null)
                continue;
            if (!IsSiteName(zone))
                return F(Messages.CephSites_ZoneName, zone);
            if (names.Contains(zone))
                return F(Messages.CephSites_NameIsHost, zone);
        }

        var final = FinalPlaces(request, hosts);
        if (TakenName([.. final.Values]) is { } taken)
            return F(Messages.CephSites_NameTaken, taken);
        if (Spreadable(pools).FirstOrDefault(p => p.DeviceClass is { } deviceClass && !IsClassName(deviceClass)) is { } odd)
            return F(Messages.CephSites_Class, odd.Name, odd.DeviceClass);
        var sites = final.Values.Select(p => p.Site).OfType<string>().Distinct(StringComparer.Ordinal).Count();
        if (!request.SpreadPools || PerSite(sites) is not { } perSite)
            return null;
        // The rule starts from the sites: a node without a site would no longer receive anything.
        if (final.Where(h => h.Value.Site is null).Select(h => h.Key).Order(StringComparer.Ordinal).FirstOrDefault() is { } alone)
            return F(Messages.CephSites_AllNodes, alone);
        // Copies the rule can place: at most perSite per site, one per node (with zones, one per zone: each site then has at least 2).
        var placeable = final.GroupBy(h => h.Value.Site, StringComparer.Ordinal).Sum(g => Math.Min(g.Count(), perSite));
        foreach (var pool in Spreadable(pools))
        {
            var (size, _) = Copies(sites, request.FourCopies, pool.Size, pool.MinSize);
            if (placeable < size)
                return F(Messages.CephSites_TooFewNodes, pool.Name, size);
        }

        return null;
    }

    /// <summary>
    ///     What the (validated) request will do: nodes to move (site or zone), then pools whose rule or copies change. Fewer than 2
    ///     sites in the end: the pools on a site rule return to a per-node rule (otherwise their PGs would have nowhere to go), and this
    ///     before moving the nodes (<see cref="CephSitesPlan.PoolsFirst" />).
    /// </summary>
    public static CephSitesPlan Plan(CephSitesRequest request, IReadOnlyList<CephOsdHostDto> hosts, IReadOnlyList<CephPoolDto> pools)
    {
        ArgumentNullException.ThrowIfNull(pools);
        var final = FinalPlaces(request, hosts);
        var moves = Nodes(hosts)
            .Where(h => !string.Equals(h.Site, final[h.Name].Site, StringComparison.Ordinal) || !string.Equals(h.Zone, final[h.Name].Zone, StringComparison.Ordinal))
            .Select(h => new CephSiteMove(h.Name, h.Site, final[h.Name].Site, h.Zone, final[h.Name].Zone))
            // Those leaving their zone first: a zone moved to another site does not take along a node that is leaving it.
            .OrderBy(m => m.FromZone is not null && m.FromZone != m.ToZone ? 0 : 1).ThenBy(m => m.Node, StringComparer.Ordinal).ToList();
        var sites = final.Values.Select(p => p.Site).OfType<string>().Distinct(StringComparer.Ordinal).Count();
        if (PerSite(sites) is null)
        {
            var back = Spreadable(pools).Where(p => p.CrushRule?.StartsWith(RulePrefix, StringComparison.Ordinal) == true)
                .Select(p => new CephPoolSpread(p.Name, HostRuleName(p.DeviceClass), Math.Min(p.Size, 3), Math.Min(p.MinSize, 2), p.BytesUsed))
                .ToList();
            return new CephSitesPlan(moves, sites, null, back, PoolsFirst: back.Count > 0);
        }

        if (!request.SpreadPools)
            return new CephSitesPlan(moves, sites, null, []);
        var perSite = PerSite(sites)!.Value;
        var byZone = ByZone(perSite, final.Values);
        var spread = Spreadable(pools)
            .Select(p => (Pool: p, Rule: RuleName(perSite, byZone, p.DeviceClass), Copies: Copies(sites, request.FourCopies, p.Size, p.MinSize)))
            .Where(p => p.Pool.CrushRule != p.Rule || p.Pool.Size != p.Copies.Size || p.Pool.MinSize != p.Copies.MinSize)
            .Select(p => new CephPoolSpread(p.Pool.Name, p.Rule, p.Copies.Size, p.Copies.MinSize, p.Pool.BytesUsed))
            .ToList();
        return new CephSitesPlan(moves, sites, perSite, spread, byZone);
    }

    /// <summary>Rule created by the application (wilco_sites_…, wilco_hosts_…): removed by "crush-rule-prune" when no pool uses it any more.</summary>
    public static bool IsOwnRule(string? rule) =>
        rule is not null && (rule.StartsWith(RulePrefix, StringComparison.Ordinal) || rule.StartsWith(HostRulePrefix, StringComparison.Ordinal));

    /// <summary>
    ///     Does the plan make a pool leave a rule of the application (back to fewer than 2 sites, going from 2 copies per site to 1…)? Yes:
    ///     last step of the job, the application's rules without a pool are removed (otherwise they stay in the CRUSH map).
    /// </summary>
    public static bool LeavesOwnRule(CephSitesPlan plan, IReadOnlyList<CephPoolDto> pools)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(pools);
        return plan.Pools.Any(p => pools.FirstOrDefault(x => x.Name == p.Pool)?.CrushRule is { } current && current != p.Rule && IsOwnRule(current));
    }

    /// <summary>Can the pool keep all its copies in a single site (at least 2 sites, rule read and not spreading)?</summary>
    public static bool NeedsSpread(CephPoolDto pool, int sites)
    {
        ArgumentNullException.ThrowIfNull(pool);
        return sites >= 2 && pool.Type != "erasure" && pool.SpreadsSites == false;
    }

    /// <summary>
    ///     Reasons to refuse "Sites…", as for recreating an OSD: Ceph unreadable or in error, PGs not healthy, OSDs down, flags that
    ///     suspend recovery (the data could not follow the nodes). Empty: possible.
    /// </summary>
    public static IReadOnlyList<string> HealthReasons(CephOverviewDto overview)
    {
        ArgumentNullException.ThrowIfNull(overview);
        var reasons = new List<string>();
        if (overview is { Available: true, Health: CephHealth.Err })
            reasons.Add(Messages.CephSites_HealthErr);
        reasons.AddRange(CephSetupRules.HealthIssues(overview, -1));
        var flags = overview.Flags.Select(f => f.Name).ToHashSet(StringComparer.Ordinal);
        if (CephSetupRules.RecoveryFlags.Where(flags.Contains).ToList() is { Count: > 0 } blocking)
            reasons.Add(F(Messages.CephOsd_RecoveryFlags, string.Join(", ", blocking)));
        return reasons;
    }

    /// <summary>
    ///     Zone whose name is already taken (a CRUSH bucket name is unique in the cluster): that of a site, or the same zone in two sites;
    ///     null: none.
    /// </summary>
    private static string? TakenName(IReadOnlyCollection<(string? Site, string? Zone)> places)
    {
        var sites = places.Select(p => p.Site).OfType<string>().ToHashSet(StringComparer.Ordinal);
        return places.Where(p => p is { Site: not null, Zone: not null }).GroupBy(p => p.Zone!, StringComparer.Ordinal)
            .Where(z => sites.Contains(z.Key) || z.Select(p => p.Site).Distinct(StringComparer.Ordinal).Count() > 1)
            .Select(z => z.Key).Order(StringComparer.Ordinal).FirstOrDefault();
    }

    /// <summary>Replicated pools (an erasure pool keeps its rule, made for it).</summary>
    private static IEnumerable<CephPoolDto> Spreadable(IEnumerable<CephPoolDto> pools) => pools.Where(p => p.Type != "erasure");

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex SiteRegex();

    [GeneratedRegex("^[a-z0-9_]{1,16}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex ClassRegex();
}
