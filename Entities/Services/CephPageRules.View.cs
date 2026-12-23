using System.Globalization;
using Entities.Models;

namespace Entities.Services;

/// <summary>Ceph page: OSD rings, grouping by site, card texts and icons (moved out of CephPage.razor.cs).</summary>
public static partial class CephPageRules
{
    /// <summary>Gap between two arcs of the small rings (units of the 56 SVG).</summary>
    public const double MiniGap = 3;

    /// <summary>Beyond this, one arc per OSD would be unreadable: two arcs (up and in / the others).</summary>
    public const int MaxOsdSegments = 24;

    /// <summary>Circumference of the small rings (radius 22).</summary>
    public static readonly double MiniCircumference = 2 * Math.PI * 22;

    /// <summary>Nodes grouped by site, or by zone within a site (by name, then those that have none).</summary>
    public static IEnumerable<(string? Key, IReadOnlyList<CephOsdHostDto> Hosts)> Groups(IReadOnlyList<CephOsdHostDto> hosts, Func<CephOsdHostDto, string?> key) =>
        hosts.GroupBy(key).OrderBy(g => g.Key is null).ThenBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => (g.Key, (IReadOnlyList<CephOsdHostDto>)g.ToList()));

    /// <summary>
    ///     Arcs of the OSD ring: one per OSD (sea green when up and in, coral otherwise) as long as they stay readable; beyond that, or without
    ///     an OSD tree, two arcs (up and in / the others).
    /// </summary>
    public static IEnumerable<(RingArc Arc, string Tone)> OsdArcs(CephOverviewDto o)
    {
        var osds = o.Hosts.SelectMany(h => h.Osds).OrderBy(d => d.Id).ToList();
        if (osds.Count > 0 && osds.Count <= MaxOsdSegments)
        {
            var arcs = Segments(osds.Count, MiniCircumference, MiniGap);
            for (var i = 0; i < arcs.Count; i++)
                yield return (arcs[i], osds[i].Up && osds[i].In ? "ok" : "bad");
            yield break;
        }

        var good = DisplayFormat.Ratio(UpAndIn(o), o.Osds.Total);
        if (Arc(0, good, MiniCircumference, good < 1 ? MiniGap : 0) is { } ok)
            yield return (ok, "ok");
        if (Arc(good, o.Osds.Total > 0 ? 1 : 0, MiniCircumference, MiniGap) is { } bad)
            yield return (bad, "bad");
    }

    /// <summary>OSDs both started (up) and in the cluster (in): counted in the tree if it was read, otherwise the smaller of the two counters.</summary>
    public static int UpAndIn(CephOverviewDto o)
    {
        var osds = o.Hosts.SelectMany(h => h.Osds).ToList();
        return osds.Count > 0 ? osds.Count(d => d.Up && d.In) : Math.Min(o.Osds.Up, o.Osds.In);
    }

    /// <summary>Tint of a dot or a figure by severity (ok without severity).</summary>
    public static string Tone(HealthSeverity? severity) => severity switch
    {
        HealthSeverity.Critical => "bad",
        HealthSeverity.Warning => "warn",
        _ => "ok"
    };

    /// <summary>Icon of an alert card: muted, flags, error, otherwise warning.</summary>
    public static string AlertIcon(CephCheckDto check, CephAlertKind kind) =>
        check.Muted ? "bi-volume-mute-fill"
        : kind == CephAlertKind.Flags ? "bi-flag-fill"
        : check.Severity == "HEALTH_ERR" ? "bi-x-octagon-fill"
        : "bi-exclamation-triangle-fill";

    /// <summary>Pools whose autoscaler targets another number of PGs ("ceph-bulk · 32 → 256"); Ceph's message failing that.</summary>
    public static string PoolPgsText(CephOverviewDto o, CephCheckDto check)
    {
        // "Too few": increases only; "too many": decreases (a reduction is not "too few").
        var fewer = check.Code.Contains("TOO_MANY", StringComparison.Ordinal);
        var pools = o.Pools.Where(p => !p.System && p.PgNumFinal is { } final && final != p.PgNum && (fewer ? final < p.PgNum : final > p.PgNum))
            .Select(p => $"{p.Name} · {p.PgNum} → {p.PgNumFinal}").ToList();
        return pools.Count > 0 ? string.Join(", ", pools) : check.Message;
    }

    /// <summary>Share as a percentage ("0.5%"); "—" when the total is zero.</summary>
    public static string RatioText(long part, long total) => total <= 0 ? "—" : string.Create(CultureInfo.CurrentCulture, $"{part * 100.0 / total:0.###}{DisplayFormat.PercentSign}");

    /// <summary>CRUSH weight / reweight of an OSD ("1.819 / 1"); "—" without a weight.</summary>
    public static string Weight(CephOsdDto osd) => osd.CrushWeight is not { } weight
        ? "—"
        : string.Create(CultureInfo.CurrentCulture, $"{weight:0.###} / {osd.Reweight ?? 1:0.##}");
}
