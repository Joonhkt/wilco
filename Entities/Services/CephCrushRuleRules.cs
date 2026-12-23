using Entities.Models;
using Entities.Resources;
using Entities.Validation;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>
///     CRUSH rules ("CRUSH rules" tab of the Ceph page: CRUSH rules can also be managed from wilco),
///     pure core shared by the page and the API: roots and levels of the tree, rule in plain words, refusals to create, edit or delete.
///     Create: a simple replicated rule (ceph osd crush rule create-replicated) through the maintenance SSH key ("crush-rule-new", script
///     73). Edit: only a simple replicated rule that is neither the default rule nor a site rule; rebuilt under a temporary
///     name, pools switched one by one, the old one removed then the new one renamed. Delete: refused as long as a pool uses it.
/// </summary>
public static class CephCrushRuleRules
{
    /// <summary>Rule that Ceph creates with the cluster: never edited or deleted from wilco.</summary>
    public const string DefaultRule = "replicated_rule";

    /// <summary>Suffix of the temporary name of a rebuilt rule ("Edit").</summary>
    public const string TempSuffix = "-new";

    /// <summary>"All" class in the script argument.</summary>
    public const string AnyClass = "_";

    /// <summary>
    ///     Roots of the CRUSH tree based on the OSDs (root → osd chain): levels below the root, from the top down to the nodes (osd excluded), with
    ///     their buckets, and disk classes with their number of OSDs.
    /// </summary>
    public static IReadOnlyList<CephCrushRootDto> Roots(IReadOnlyList<CephOsdChain>? osds)
    {
        if (osds is null)
            return [];
        return osds.Where(o => o.Chain.Count >= 2)
            .GroupBy(o => o.Chain[0].Name, StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g =>
            {
                var buckets = g.SelectMany(o => o.Chain.Skip(1).SkipLast(1).Select((b, depth) => (b.Type, b.Name, Depth: depth, o.DeviceClass, o.Places))).ToList();
                var levels = buckets.GroupBy(b => b.Type, StringComparer.Ordinal)
                    .OrderBy(l => l.Min(b => b.Depth))
                    .Select(l => new CephCrushLevelDto(l.Key, [.. l.Select(b => b.Name).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)])
                    {
                        ByClass = l.Where(b => b.DeviceClass is not null).GroupBy(b => b.DeviceClass!, StringComparer.Ordinal)
                            .ToDictionary(c => c.Key, c => c.Select(b => b.Name).Distinct(StringComparer.Ordinal).Count(), StringComparer.Ordinal),
                        Placing = l.Where(b => b.Places).Select(b => b.Name).Distinct(StringComparer.Ordinal).Count(),
                        PlacingByClass = l.Where(b => b is { Places: true, DeviceClass: not null }).GroupBy(b => b.DeviceClass!, StringComparer.Ordinal)
                            .ToDictionary(c => c.Key, c => c.Select(b => b.Name).Distinct(StringComparer.Ordinal).Count(), StringComparer.Ordinal)
                    })
                    .ToList();
                var classes = g.Where(o => o.DeviceClass is not null).GroupBy(o => o.DeviceClass!, StringComparer.Ordinal)
                    .OrderBy(c => c.Key, StringComparer.Ordinal).Select(c => new CephCrushClassDto(c.Key, c.Count())).ToList();
                return new CephCrushRootDto { Name = g.Key, Osds = g.Count(), Levels = levels, Classes = classes };
            })
            .ToList();
    }

    /// <summary>Readable name of a level ("salle" for room); an unknown type stays as is.</summary>
    public static string LevelName(string? type) => type switch
    {
        "host" => Messages.CephCrush_Level_Host,
        "room" => Messages.CephCrush_Level_Room,
        "datacenter" => Messages.CephCrush_Level_Datacenter,
        "rack" => Messages.CephCrush_Level_Rack,
        "row" => Messages.CephCrush_Level_Row,
        "chassis" => Messages.CephCrush_Level_Chassis,
        "zone" => Messages.CephCrush_Level_Zone,
        "region" => Messages.CephCrush_Level_Region,
        _ => type ?? "?"
    };

    /// <summary>
    ///     Readable name of a level, singular or plural to match the number of buckets ("1 salle", "3 salles", <see cref="Words.Of" />); an unknown
    ///     type stays as is.
    /// </summary>
    public static string LevelName(string? type, int count) => Words.Of(count, LevelName(type), type switch
    {
        "host" => Messages.CephCrush_Level_Host_Many,
        "room" => Messages.CephCrush_Level_Room_Many,
        "datacenter" => Messages.CephCrush_Level_Datacenter_Many,
        "rack" => Messages.CephCrush_Level_Rack_Many,
        "row" => Messages.CephCrush_Level_Row_Many,
        "chassis" => Messages.CephCrush_Level_Chassis_Many,
        "zone" => Messages.CephCrush_Level_Zone_Many,
        "region" => Messages.CephCrush_Level_Region_Many,
        _ => type ?? "?"
    });

    /// <summary>Label of a level in a list: "salle (room)", or the type alone when it has no name.</summary>
    public static string LevelLabel(string type) => LevelName(type) == type ? type : $"{LevelName(type)} ({type})";

    /// <summary>The disks targeted: "all disks" or "ssd disks".</summary>
    public static string Disks(string? deviceClass) => deviceClass is null ? Messages.CephCrush_AllDisks : F(Messages.CephCrush_ClassDisks, deviceClass);

    /// <summary>The rule in plain words ("One copy per room under default, all disks").</summary>
    public static string Describe(CephCrushRuleDto rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        // Partially read (several starting points, extra steps): never described as a simple rule.
        if (!rule.Readable || rule.Root is null || rule.Domain is null)
            return Messages.CephCrush_DescribeOther;
        var level = LevelName(rule.Domain);
        var disks = Disks(rule.DeviceClass);
        if (rule.Type == CephCrushTypes.Erasure)
            return F(Messages.CephCrush_DescribeErasure, level, rule.Root, disks);
        return rule.PerBucket is > 1 and var per
            ? F(Messages.CephCrush_DescribePer, per, level, rule.Root, disks)
            : F(Messages.CephCrush_Describe, level, rule.Root, disks);
    }

    /// <summary>The request in plain words, then what it reaches for the chosen class ("… ssd disks only: 3 rooms, 12 OSDs").</summary>
    public static string Sentence(CephCrushRuleRequest request, IReadOnlyList<CephCrushRootDto> roots)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(roots);
        var disks = request.DeviceClass is null ? Messages.CephCrush_AllDisks : F(Messages.CephCrush_ClassDisksOnly, request.DeviceClass);
        var described = F(Messages.CephCrush_Describe, LevelName(request.Domain), request.Root, disks);
        var root = roots.FirstOrDefault(r => r.Name == request.Root);
        if (root is null)
            return described;
        var buckets = MaxCopies(request, roots);
        var osds = request.DeviceClass is null ? root.Osds : root.Classes.FirstOrDefault(c => c.Class == request.DeviceClass)?.Osds ?? 0;
        return F(Messages.CephCrush_Reach, described, buckets, LevelName(request.Domain, buckets), osds);
    }

    /// <summary>Refusals of a request, field by field, against the map read (<paramref name="editing" />: rule being edited, its name kept).</summary>
    public static CephCrushRuleErrors Errors(CephCrushRuleRequest request, IReadOnlyList<CephCrushRuleDto> rules, IReadOnlyList<CephCrushRootDto> roots,
        string? editing = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(roots);
        var name = editing is not null ? null
            : ProxmoxValidator.CephCrushRuleName(request.Name)
              ?? (CephSiteRules.IsOwnRule(request.Name) ? Messages.CephCrush_NameReserved : null)
              ?? (rules.Any(r => r.Name == request.Name) ? F(Messages.CephCrush_NameTaken, request.Name) : null);
        var root = ProxmoxValidator.IsCrushName(request.Root) ? roots.FirstOrDefault(r => r.Name == request.Root) : null;
        var rootError = root is null ? F(Messages.CephCrush_RootUnknown, request.Root) : null;
        var domain = root is null || (ProxmoxValidator.IsCrushType(request.Domain) && root.Levels.Any(l => l.Type == request.Domain))
            ? null
            : F(Messages.CephCrush_DomainUnknown, request.Domain, request.Root);
        var deviceClass = root is null || request.DeviceClass is null
                          || (ProxmoxValidator.IsCrushClass(request.DeviceClass) && root.Classes.Any(c => c.Class == request.DeviceClass))
            ? null
            : F(Messages.CephCrush_ClassUnknown, request.DeviceClass, request.Root);
        return new CephCrushRuleErrors(name, rootError, domain, deviceClass);
    }

    /// <summary>Why a rule stays read-only (null: "Edit" allowed).</summary>
    public static string? EditBlock(CephCrushRuleDto rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        if (rule.Name == DefaultRule)
            return Messages.CephCrush_EditDefault;
        // Name that Ceph allows but wilco does not (nor its temporary name): no possible argument for the script.
        if (!ProxmoxValidator.IsCrushName(rule.Name) || !ProxmoxValidator.IsCrushName(TempName(rule.Name)))
            return Messages.CephCrush_EditName;
        if (rule.Type != CephCrushTypes.Replicated)
            return Messages.CephCrush_EditErasure;
        if (CephSiteRules.IsOwnRule(rule.Name))
            return Messages.CephCrush_EditSites;
        return rule.Simple ? null : Messages.CephCrush_EditSteps;
    }

    /// <summary>
    ///     "Edit" refused (null: allowed): read-only rule, field refused, nothing that changes, temporary rule left by an
    ///     interrupted edit and different from the request, or (with <paramref name="pools" />) a pool of the rule that asks for more
    ///     copies than the desired rule can place.
    /// </summary>
    public static string? EditRefusal(CephCrushRuleDto rule, CephCrushRuleRequest request, IReadOnlyList<CephCrushRuleDto> rules,
        IReadOnlyList<CephCrushRootDto> roots, IReadOnlyList<CephPoolDto>? pools = null)
    {
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(rules);
        if ((EditBlock(rule) ?? Errors(request, rules, roots, rule.Name).First) is { } refusal)
            return refusal;
        if (rule.Root == request.Root && rule.Domain == request.Domain && rule.DeviceClass == request.DeviceClass)
            return Messages.CephCrush_EditSame;
        if (rules.FirstOrDefault(r => r.Name == TempName(rule.Name)) is { } temp && !IsResumable(temp, request))
            return F(Messages.CephCrush_TempLeft, temp.Name, Describe(temp));
        return pools is null ? null : PlaceRefusal(request, roots, pools.Where(p => rule.Pools.Contains(p.Name, StringComparer.Ordinal)));
    }

    /// <summary>Temporary rule left by an interrupted edit: resuming is allowed if it is exactly the desired rule.</summary>
    public static bool IsResumable(CephCrushRuleDto temp, CephCrushRuleRequest wanted)
    {
        ArgumentNullException.ThrowIfNull(temp);
        ArgumentNullException.ThrowIfNull(wanted);
        return temp.Simple && temp.Type == CephCrushTypes.Replicated && temp.Root == wanted.Root && temp.Domain == wanted.Domain
               && temp.DeviceClass == wanted.DeviceClass;
    }

    /// <summary>Pools that the desired rule cannot serve (more copies than buckets of the level, for the class); null: all fit.</summary>
    public static string? PlaceRefusal(CephCrushRuleRequest request, IReadOnlyList<CephCrushRootDto> roots, IEnumerable<CephPoolDto> pools)
    {
        ArgumentNullException.ThrowIfNull(pools);
        var max = MaxCopies(request, roots);
        var over = pools.Where(p => p.Size > max).Select(p => F(Messages.CephCrush_PoolCopies, p.Name, p.Size)).Order(StringComparer.Ordinal).ToList();
        return over.Count == 0 ? null : F(Messages.CephCrush_TooFew, max, LevelName(request.Domain), request.Root, ObjectList.Block(over));
    }

    /// <summary>Short reasons below the icons, one per line: "Ceph's default"; otherwise the read-only reason, then "used: N pools".</summary>
    public static IReadOnlyList<string> Reasons(CephCrushRuleDto rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        if (rule.Name == DefaultRule)
            return [Messages.CephCrush_ReasonDefault];
        var reasons = new List<string>();
        if (EditBlock(rule) is { } block)
            reasons.Add(block);
        if (rule.Pools.Count > 0)
            reasons.Add(F(Words.Of(rule.Pools.Count, Messages.CephCrush_UsedBy_One, Messages.CephCrush_UsedBy_Many), rule.Pools.Count));
        return reasons;
    }

    /// <summary>Why a rule cannot be deleted (null: allowed): default rule, or pools use it.</summary>
    public static string? DeleteBlock(CephCrushRuleDto rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        if (rule.Name == DefaultRule)
            return Messages.CephCrush_DeleteDefault;
        if (!ProxmoxValidator.IsCrushName(rule.Name))
            return Messages.CephCrush_EditName;
        return rule.Pools.Count > 0
            ? F(Words.Of(rule.Pools.Count, Messages.CephCrush_DeleteUsed_One, Messages.CephCrush_DeleteUsed_Many), rule.Pools.Count, ObjectList.Block(rule.Pools))
            : null;
    }

    /// <summary>Equivalent Ceph command, shown collapsed in the window ("View the command").</summary>
    public static string Command(CephCrushRuleRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return $"ceph osd crush rule create-replicated {request.Name} {request.Root} {request.Domain}"
               + (request.DeviceClass is null ? "" : " " + request.DeviceClass);
    }

    /// <summary>Argument of "crush-rule-new": "name:root:level:class" (class "_": all); null if a field does not have the allowed format.</summary>
    public static string? CreateArgument(string name, CephCrushRuleRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!ProxmoxValidator.IsCrushName(name) || !ProxmoxValidator.IsCrushName(request.Root) || !ProxmoxValidator.IsCrushType(request.Domain)
            || (request.DeviceClass is not null && !ProxmoxValidator.IsCrushClass(request.DeviceClass)))
            return null;
        return $"{name}:{request.Root}:{request.Domain}:{request.DeviceClass ?? AnyClass}";
    }

    /// <summary>
    ///     Argument of "crush-rule-rename": "temporary:name", the only allowed use (the temporary rule of an edit takes its name back);
    ///     null if a name does not have the allowed format, if the old one is not the <see cref="TempName" /> of the new one, or if the new one is
    ///     the default rule or a site rule (the script repeats these checks).
    /// </summary>
    public static string? RenameArgument(string from, string to) =>
        ProxmoxValidator.IsCrushName(from) && ProxmoxValidator.IsCrushName(to) && from == TempName(to) && to != DefaultRule && !CephSiteRules.IsOwnRule(to)
            ? $"{from}:{to}"
            : null;

    /// <summary>Temporary name of a rebuilt rule: its name (60 characters at most) followed by "-new".</summary>
    public static string TempName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return (name.Length > 60 ? name[..60] : name) + TempSuffix;
    }

    /// <summary>
    ///     Most copies the request can place: one bucket of the level (failure domain) per copy, counted among those that carry an OSD
    ///     of the chosen class that is "up", "in" and with a weight above 0 (a host whose OSDs are all stopped or drained receives no copy).
    /// </summary>
    public static int MaxCopies(CephCrushRuleRequest request, IReadOnlyList<CephCrushRootDto> roots)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(roots);
        var level = roots.FirstOrDefault(r => r.Name == request.Root)?.Levels.FirstOrDefault(l => l.Type == request.Domain);
        if (level is null)
            return 0;
        return request.DeviceClass is null ? level.Placing ?? level.Count : (level.PlacingByClass ?? level.ByClass).GetValueOrDefault(request.DeviceClass);
    }

    /// <summary>
    ///     Refusal of a pool with <paramref name="size" /> copies on the rule <paramref name="ruleName" /> (default rule if null) that places
    ///     fewer (null: allowed, or rule unreadable, erasure or missing from the map, nothing checked). Creation and edit of a pool.
    /// </summary>
    public static string? PlaceTooFew(string pool, int size, string? ruleName, IReadOnlyList<CephCrushRuleDto> rules, IReadOnlyList<CephCrushRootDto> roots)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(roots);
        var rule = rules.FirstOrDefault(r => r.Name == (ruleName ?? DefaultRule));
        return rule is not null && roots.Count > 0 && MaxCopies(rule, roots) is { } max && size > max
            ? F(Messages.CephCrush_PlacesOnly, rule.Name, max, LevelName(rule.Domain), rule.Root, size, pool)
            : null;
    }

    /// <summary>
    ///     Most copies of a rule read from the map ("Edit the pool"): buckets of the level × copies per bucket; null: rule unreadable,
    ///     erasure or without a level (nothing checked).
    /// </summary>
    public static int? MaxCopies(CephCrushRuleDto rule, IReadOnlyList<CephCrushRootDto> roots)
    {
        ArgumentNullException.ThrowIfNull(rule);
        if (!rule.Readable || rule.Root is null || rule.Domain is null || rule.Type != CephCrushTypes.Replicated)
            return null;
        var buckets = MaxCopies(new CephCrushRuleRequest { Name = rule.Name, Root = rule.Root, Domain = rule.Domain, DeviceClass = rule.DeviceClass }, roots);
        return buckets * (rule.PerBucket is > 1 and var per ? per : 1);
    }
}
