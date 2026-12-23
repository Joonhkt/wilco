using System.Globalization;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Cluster options (pure core, tested): Proxmox defaults (datacenter.cfg schema, PVE 9), keys of each group, values as
///     Proxmox properties ("type=secure,network=…") and body of the PUT /cluster/options of a group: only the changed keys, "delete"
///     for those reset to the default.
/// </summary>
public static class ClusterOptionsRules
{
    // Defaults of the Proxmox schema (pve-cluster DataCenterConfig.pm).
    public const string DefaultMigrationType = "secure";
    public const string DefaultShutdownPolicy = "conditional";
    public const string DefaultCrsHa = "basic";
    public const string DefaultFencing = "watchdog";
    public const int DefaultNextIdLower = 100;
    public const int DefaultNextIdUpper = 1_000_000;
    public const int MaxNextIdLower = 999_999_999;
    public const int MaxNextIdUpper = 1_000_000_000;
    public const string DefaultTagShape = "circle";
    public const string DefaultTagOrdering = "alphabetical";
    public const string DefaultUserTagAllow = "free";
    public const string DefaultMacPrefix = "BC:24:11";
    public const int DefaultMaxWorkers = 4;

    public static readonly string[] ShutdownPolicies = ["conditional", "migrate", "failover", "freeze"];
    public static readonly string[] Fencings = ["watchdog", "hardware", "both"];

    /// <summary>Placement of HA VMs ("crs: ha="): number of VMs, reserved CPU and RAM, actual load (PVE 9.1+).</summary>
    public static readonly string[] CrsModes = ["basic", "static", "dynamic"];
    public static readonly string[] TagShapes = ["full", "circle", "dense", "none"];
    public static readonly string[] TagOrderings = ["alphabetical", "config"];
    public static readonly string[] UserTagAllows = ["free", "existing", "list", "none"];
    public static readonly string[] Consoles = ["html5", "xtermjs", "vv", "applet"];

    public static readonly string[] Keyboards =
        ["da", "de", "de-ch", "en-gb", "en-us", "es", "fi", "fr", "fr-be", "fr-ca", "fr-ch", "hu", "is", "it", "ja", "lt", "mk", "nl", "no", "pl", "pt", "pt-br", "sl", "sv", "tr"];

    public static readonly ClusterOptionsGroup[] Groups =
    [
        ClusterOptionsGroup.Migration, ClusterOptionsGroup.Bandwidth, ClusterOptionsGroup.Ha, ClusterOptionsGroup.NextId, ClusterOptionsGroup.Tags,
        ClusterOptionsGroup.Console, ClusterOptionsGroup.Misc
    ];

    /// <summary>datacenter.cfg keys of a group: only those are written by its dialog.</summary>
    public static IReadOnlyList<string> Keys(ClusterOptionsGroup group) => group switch
    {
        ClusterOptionsGroup.Migration => ["migration", "replication"],
        ClusterOptionsGroup.Bandwidth => ["bwlimit"],
        ClusterOptionsGroup.Ha => ["ha", "crs", "fencing"],
        ClusterOptionsGroup.NextId => ["next-id"],
        ClusterOptionsGroup.Tags => ["tag-style", "registered-tags", "user-tag-access"],
        ClusterOptionsGroup.Console => ["console", "keyboard"],
        ClusterOptionsGroup.Misc => ["email_from", "mac_prefix", "max_workers", "description", "http_proxy"],
        _ => []
    };

    /// <summary>Replacement for "user:password" in the proxy address shown on screen.</summary>
    public const string ProxyMask = "***";

    private const string ProxyScheme = "http://";

    /// <summary>
    ///     "http://user:pass@host:3128" → "http://***@host:3128": a proxy password never leaves on read; without credentials, unchanged.
    /// </summary>
    public static string? MaskProxy(string? proxy) =>
        SplitProxy(proxy) is { UserInfo: not null } parts ? $"{ProxyScheme}{ProxyMask}@{parts.Remainder}" : proxy;

    /// <summary>
    ///     Address wanted by the person: "***@" (the mask read back) takes the real credentials of the proxy that was read only if the host, port and
    ///     path are those of that proxy; otherwise the address goes without credentials (never sent to another proxy). Credentials that were
    ///     entered, or none, are left as is.
    /// </summary>
    public static string? RestoreProxyCredentials(string? wanted, string? real) =>
        SplitProxy(wanted) is { UserInfo: ProxyMask } parts
            ? SplitProxy(real) is { UserInfo: { } realInfo } known && string.Equals(known.Remainder, parts.Remainder, StringComparison.OrdinalIgnoreCase)
                ? $"{ProxyScheme}{realInfo}@{parts.Remainder}"
                : $"{ProxyScheme}{parts.Remainder}"
            : wanted;

    /// <summary>The mask came back but the address changed: the real credentials cannot follow, they have to be entered again in Proxmox.</summary>
    public static bool ProxyCredentialsDropped(string? wanted, string? real) =>
        SplitProxy(wanted) is { UserInfo: ProxyMask } && SplitProxy(RestoreProxyCredentials(wanted, real)) is { UserInfo: null };

    private static (string? UserInfo, string Remainder)? SplitProxy(string? proxy)
    {
        if (proxy is null || !proxy.StartsWith(ProxyScheme, StringComparison.OrdinalIgnoreCase))
            return null;
        var after = proxy[ProxyScheme.Length..];
        var slash = after.IndexOf('/', StringComparison.Ordinal);
        var at = after[..(slash < 0 ? after.Length : slash)].LastIndexOf('@');
        return at < 0 ? (null, after) : (after[..at], after[(at + 1)..]);
    }

    /// <summary>Each key as a Proxmox property, as it is written; null: absent (Proxmox default).</summary>
    public static IReadOnlyDictionary<string, string?> Format(ClusterOptionsValues values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var network = TextRules.NullIfBlank(values.MigrationNetwork) is { } cidr ? NetworkAddress.NetworkOf(cidr) ?? cidr : null;
        var replication = TextRules.NullIfBlank(values.ReplicationNetwork) is { } replicationCidr ? NetworkAddress.NetworkOf(replicationCidr) ?? replicationCidr : null;
        return new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["migration"] = values.MigrationType is null && network is null ? null : $"type={values.MigrationType ?? DefaultMigrationType}{(network is null ? "" : $",network={network}")}",
            ["bwlimit"] = Join(("clone", N(values.BwClone)), ("default", N(values.BwDefault)), ("migration", N(values.BwMigration)), ("move", N(values.BwMove)),
                ("restore", N(values.BwRestore))),
            ["ha"] = TextRules.NullIfBlank(values.HaShutdownPolicy) is { } policy ? $"shutdown_policy={policy}" : null,
            ["crs"] = Crs(values),
            ["fencing"] = TextRules.NullIfBlank(values.Fencing),
            ["next-id"] = Join(("lower", N(values.NextIdLower)), ("upper", N(values.NextIdUpper))),
            ["tag-style"] = Join(("case-sensitive", values.TagCaseSensitive is true ? "1" : null), ("color-map", TextRules.NullIfBlank(values.TagColorMap)),
                ("ordering", TextRules.NullIfBlank(values.TagOrdering)), ("shape", TextRules.NullIfBlank(values.TagShape))),
            ["registered-tags"] = values.RegisteredTags.Count > 0 ? string.Join(';', values.RegisteredTags) : null,
            ["user-tag-access"] = Join(("user-allow", TextRules.NullIfBlank(values.UserTagAllow)),
                ("user-allow-list", values.UserTagAllowList.Count > 0 ? string.Join(';', values.UserTagAllowList) : null)),
            ["console"] = TextRules.NullIfBlank(values.Console),
            ["keyboard"] = TextRules.NullIfBlank(values.Keyboard),
            ["email_from"] = TextRules.NullIfBlank(values.EmailFrom),
            ["mac_prefix"] = TextRules.NullIfBlank(values.MacPrefix),
            ["max_workers"] = N(values.MaxWorkers),
            ["description"] = string.IsNullOrWhiteSpace(values.Description) ? null : values.Description.TrimEnd(),
            ["http_proxy"] = TextRules.NullIfBlank(values.HttpProxy),
            ["replication"] = Join(("network", replication), ("type", TextRules.NullIfBlank(values.ReplicationType)))
        };
    }

    /// <summary>
    ///     Body of the PUT /cluster/options of a group: the keys of the group that change between <paramref name="before" /> (re-read) and
    ///     <paramref name="after" /> (wanted), then "delete=…" for those that become absent; empty if nothing changes.
    /// </summary>
    public static List<KeyValuePair<string, string?>> Form(ClusterOptionsValues before, ClusterOptionsValues after, ClusterOptionsGroup group)
    {
        var (old, next) = (Format(before), Format(after));
        var form = new List<KeyValuePair<string, string?>>();
        var delete = new List<string>();
        foreach (var key in Keys(group).Where(k => old[k] != next[k]))
        {
            if (next[key] is { } value)
                form.Add(new(key, value));
            else
                delete.Add(key);
        }

        if (delete.Count > 0)
            form.Add(new("delete", string.Join(',', delete)));
        return form;
    }

    /// <summary>The keys of the group as written (log: before → after).</summary>
    public static List<KeyValuePair<string, string?>> GroupForm(ClusterOptionsValues values, ClusterOptionsGroup group)
    {
        var formatted = Format(values);
        return Keys(group).Select(k => new KeyValuePair<string, string?>(k, formatted[k])).ToList();
    }

    /// <summary>
    ///     Values brought back to the default when they are equal to it ("secure" without a network, "conditional", 100, BC:24:11…): null or empty
    ///     then means "at the default" for display.
    /// </summary>
    public static ClusterOptionsValues Normalized(ClusterOptionsValues values)
    {
        ArgumentNullException.ThrowIfNull(values);
        return values with
        {
            MigrationType = values.MigrationType == DefaultMigrationType ? null : TextRules.NullIfBlank(values.MigrationType),
            MigrationNetwork = TextRules.NullIfBlank(values.MigrationNetwork),
            HaShutdownPolicy = Same(values.HaShutdownPolicy, DefaultShutdownPolicy),
            CrsHa = Same(values.CrsHa, DefaultCrsHa),
            CrsRebalanceOnStart = values.CrsRebalanceOnStart is true ? true : null,
            CrsAutoRebalance = values.CrsAutoRebalance is true ? true : null,
            HttpProxy = TextRules.NullIfBlank(values.HttpProxy),
            ReplicationNetwork = TextRules.NullIfBlank(values.ReplicationNetwork),
            ReplicationType = TextRules.NullIfBlank(values.ReplicationType),
            CrsOther = TextRules.NullIfBlank(values.CrsOther),
            Fencing = Same(values.Fencing, DefaultFencing),
            NextIdLower = values.NextIdLower == DefaultNextIdLower ? null : values.NextIdLower,
            NextIdUpper = values.NextIdUpper == DefaultNextIdUpper ? null : values.NextIdUpper,
            TagShape = Same(values.TagShape, DefaultTagShape),
            TagOrdering = Same(values.TagOrdering, DefaultTagOrdering),
            TagCaseSensitive = values.TagCaseSensitive is true ? true : null,
            TagColorMap = TextRules.NullIfBlank(values.TagColorMap),
            UserTagAllow = Same(values.UserTagAllow, DefaultUserTagAllow),
            Console = TextRules.NullIfBlank(values.Console),
            Keyboard = TextRules.NullIfBlank(values.Keyboard),
            EmailFrom = TextRules.NullIfBlank(values.EmailFrom),
            MacPrefix = string.Equals(values.MacPrefix?.TrimEnd(':'), DefaultMacPrefix, StringComparison.OrdinalIgnoreCase) ? null : TextRules.NullIfBlank(values.MacPrefix),
            MaxWorkers = values.MaxWorkers == DefaultMaxWorkers ? null : values.MaxWorkers,
            Description = string.IsNullOrWhiteSpace(values.Description) ? null : values.Description
        };
    }

    /// <summary>The group differs from the Proxmox default ("Different from the default" badge).</summary>
    public static bool Differs(ClusterOptionsValues values, ClusterOptionsGroup group)
    {
        var normalized = Format(Normalized(values));
        return Keys(group).Any(k => normalized[k] is not null);
    }

    /// <summary>The group changes between the two (the Save button waits for a change).</summary>
    public static bool Changed(ClusterOptionsValues before, ClusterOptionsValues after, ClusterOptionsGroup group) => Form(before, after, group).Count > 0;

    /// <summary>
    ///     The group changed elsewhere between the opening of the dialog (<paramref name="seen" />) and the save
    ///     (<paramref name="current" />, re-read): saving would overwrite that change. False without seen values (old caller).
    /// </summary>
    public static bool ChangedSince(ClusterOptionsValues? seen, ClusterOptionsValues current, ClusterOptionsGroup group) =>
        seen is not null && Changed(Normalized(seen), Normalized(current), group);

    /// <summary>Full "crs": managed subkeys, then those wilco does not manage, sent back as is (Proxmox replaces the property).</summary>
    private static string? Crs(ClusterOptionsValues values)
    {
        var managed = Join(("ha", TextRules.NullIfBlank(values.CrsHa)), ("ha-rebalance-on-start", values.CrsRebalanceOnStart is true ? "1" : null),
            ("ha-auto-rebalance", values.CrsAutoRebalance is true ? "1" : null));
        return TextRules.NullIfBlank(values.CrsOther) is { } other ? managed is null ? other : $"{managed},{other}" : managed;
    }

    /// <summary>Managed subkeys of "crs" (the others are kept as is, <see cref="ClusterOptionsValues.CrsOther" />).</summary>
    private static readonly string[] _ManagedCrsKeys = ["ha", "ha-rebalance-on-start", "ha-auto-rebalance"];

    /// <summary>The subkeys of "crs" that wilco does not manage, "key=value,…" sorted (comparable); null if there are none.</summary>
    public static string? OtherCrs(IReadOnlyDictionary<string, string> crs)
    {
        ArgumentNullException.ThrowIfNull(crs);
        var other = crs.Where(p => !_ManagedCrsKeys.Contains(p.Key, StringComparer.Ordinal)).OrderBy(p => p.Key, StringComparer.Ordinal)
            .Select(p => $"{p.Key}={p.Value}").ToList();
        return other.Count == 0 ? null : string.Join(',', other);
    }

    /// <summary>"a;b ; c" or "a,b" → tags, without empty ones.</summary>
    public static IReadOnlyList<string> SplitTags(string? text) =>
        (text ?? "").Split([';', ',', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static string? Same(string? text, string defaultValue) => TextRules.NullIfBlank(text) is { } value && value != defaultValue ? value : null;

    private static string? N(long? value) => value?.ToString(CultureInfo.InvariantCulture);

    private static string? N(int? value) => value?.ToString(CultureInfo.InvariantCulture);

    private static string? Join(params (string Key, string? Value)[] parts) =>
        parts.Where(p => p.Value is not null).Select(p => $"{p.Key}={p.Value}").ToList() is { Count: > 0 } set ? string.Join(',', set) : null;

    /// <summary>
    ///     "static" advice: a cluster of at least 2 online nodes with VMs under HA whose placement (<c>crs: ha</c>) is "basic" or
    ///     absent. "static" and "dynamic" are never advised against (dynamic, the finest, is never moved back).
    /// </summary>
    public static bool AdvisesStaticCrs(string? crsHa, int haResources, int onlineNodes) => haResources > 0 && onlineNodes >= 2 && IsBasicCrs(crsHa);

    /// <summary>"basic" placement: written as such or absent (the Proxmox default).</summary>
    public static bool IsBasicCrs(string? crsHa) => string.IsNullOrWhiteSpace(crsHa) || string.Equals(crsHa, DefaultCrsHa, StringComparison.Ordinal);
}
