using System.Globalization;
using Entities.Models;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>
///     Capacity Load report, top of the page, display: tested pure core (tones, gauge scales, traceability tooltip,
///     "If a node goes down", filters of the limiting factors, node indicators, host curves). No capacity rule here: everything
///     comes from <see cref="LoadCapacityDto" />.
/// </summary>
public static class LoadCapacityTopDisplay
{
    /// <summary>Common legend of "p95" and "peak" (tiles and host detail): two different figures, never a contradiction.</summary>
    public static string PercentileLegend => T("p95 : la valeur dépassée 5 % du temps. Pic : le plus haut relevé de la période.");

    private static CultureInfo _Culture => CultureInfo.CurrentCulture;

    /// <summary>Tone of a verdict: ok, warn or muted (unknown).</summary>
    public static string Tone(LoadVerdict verdict) => verdict switch
    {
        LoadVerdict.Enough => "ok",
        LoadVerdict.Short => "warn",
        _ => "muted"
    };

    /// <summary>Tone of an indicator: ok, warn, bad or muted (unknown).</summary>
    public static string Tone(LoadLight light) => light switch
    {
        LoadLight.Ok => "ok",
        LoadLight.Warning => "warn",
        LoadLight.Bad => "bad",
        _ => "muted"
    };

    public static string LightLabel(LoadLight light) => light switch
    {
        LoadLight.Ok => T("Bon"),
        LoadLight.Warning => T("À surveiller"),
        LoadLight.Bad => T("Mauvais"),
        _ => T("Inconnu")
    };

    /// <summary>Tone of a severity: bad (critical, high), warn (medium), muted (low).</summary>
    public static string Tone(LoadSeverity severity) => severity switch
    {
        LoadSeverity.Critical or LoadSeverity.High => "bad",
        LoadSeverity.Medium => "warn",
        _ => "muted"
    };

    public static string SeverityLabel(LoadSeverity severity) => severity switch
    {
        LoadSeverity.Critical => T("Critique"),
        LoadSeverity.High => T("Haute"),
        LoadSeverity.Medium => T("Moyenne"),
        _ => T("Basse")
    };

    public static string AxisLabel(LoadAxis axis) => axis switch
    {
        LoadAxis.Cpu => T("CPU"),
        LoadAxis.Ram => T("RAM"),
        LoadAxis.Storage => T("Stockage"),
        _ => T("IOwait")
    };

    /// <summary>Label of the "When" column: immediate, VM reboot, maintenance window, purchase, monitoring.</summary>
    public static string WhenLabel(LoadWhen when) => when switch
    {
        LoadWhen.Immediate => T("Immédiat"),
        LoadWhen.VmRestart => T("Redémarrage de VM"),
        LoadWhen.MaintenanceWindow => T("Fenêtre de maintenance"),
        LoadWhen.Purchase => T("Achat"),
        _ => T("Suivi")
    };

    /// <summary>Threshold of the axis (%), as set in the settings.</summary>
    public static double Threshold(LoadAxis axis, LoadCapacityThresholds thresholds) => axis switch
    {
        LoadAxis.Cpu => thresholds.CpuPercent,
        LoadAxis.Ram => thresholds.RamPercent,
        LoadAxis.Storage => thresholds.StoragePercent,
        _ => thresholds.IowaitPercent
    };

    /// <summary>Top of the scale (%): 100 for the fill; IOwait is zoomed (4 times its threshold, at least 5%) and the scale is written.</summary>
    public static double ScaleMax(LoadAxis axis, LoadCapacityThresholds thresholds) =>
        axis == LoadAxis.Iowait ? Math.Max(5, thresholds.IowaitPercent * 4) : 100;

    /// <summary>Share (0 to 1) of a value on the scale, bounded; 0 without a value.</summary>
    public static double Fraction(double? value, double scaleMax) =>
        value is { } v && scaleMax > 0 ? Math.Clamp(v / scaleMax, 0, 1) : 0;

    /// <summary>
    ///     Tone of a bar or of a gauge, from the p95: ok up to the threshold, warn beyond, bad halfway between the threshold and the top of
    ///     the scale; muted without a measurement.
    /// </summary>
    public static string FillTone(LoadFillDto fill, LoadCapacityThresholds thresholds)
    {
        ArgumentNullException.ThrowIfNull(fill);
        ArgumentNullException.ThrowIfNull(thresholds);
        if (fill.P95 is not { } p95)
            return "muted";
        var threshold = Threshold(fill.Axis, thresholds);
        var max = ScaleMax(fill.Axis, thresholds);
        return p95 > (threshold + max) / 2 ? "bad" : p95 > threshold ? "warn" : "ok";
    }

    /// <summary>Width of a bar in % (0 to 100), CSS decimal separator.</summary>
    public static string BarWidth(double fraction) => (Math.Clamp(fraction, 0, 1) * 100).ToString("0.#", CultureInfo.InvariantCulture);

    /// <summary>"41%"; "3.1%" with a decimal; "—" without a measurement.</summary>
    public static string Pct(double? value, int decimals = 0) =>
        value is { } v ? v.ToString(decimals == 0 ? "0" : "0." + new string('0', decimals), _Culture) + DisplayFormat.PercentSign : "—";

    /// <summary>Difference in points under a tile: "+4 pts vs previous period", "-2 pts…", "stable…" under half a point; null without a previous period.</summary>
    public static string? Delta(LoadFillDto fill)
    {
        ArgumentNullException.ThrowIfNull(fill);
        if (fill.DeltaPoints is not { } delta)
            return null;
        var rounded = Math.Round(delta, fill.Axis == LoadAxis.Iowait ? 1 : 0, MidpointRounding.AwayFromZero);
        return rounded == 0
            ? T("stable vs période précédente")
            : T("{0} pts vs période précédente", (rounded > 0 ? "+" : "") + rounded.ToString(fill.Axis == LoadAxis.Iowait ? "0.0" : "0", _Culture));
    }

    /// <summary>Direction of the difference: "up", "down" or "flat" (less than half a point; 0.05 for IOwait, displayed to the tenth, like <see cref="Delta" />).</summary>
    public static string DeltaDirection(LoadFillDto fill)
    {
        ArgumentNullException.ThrowIfNull(fill);
        var step = fill.Axis == LoadAxis.Iowait ? 0.05 : 0.5;
        return fill.DeltaPoints switch { { } d when d >= step => "up", { } d when d <= -step => "down", _ => "flat" };
    }

    /// <summary>"average 1.9%, peak 6.8%" (one decimal for IOwait).</summary>
    public static string AverageAndPeak(LoadFillDto fill)
    {
        ArgumentNullException.ThrowIfNull(fill);
        var decimals = fill.Axis == LoadAxis.Iowait ? 1 : 0;
        return T("moyenne {0}, pic {1}", Pct(fill.Average, decimals), Pct(fill.Max, decimals));
    }

    /// <summary>Readable source of a measurement.</summary>
    public static string SourceLabel(LoadSource source) => source switch
    {
        LoadSource.NodeRrd => T("historique des nœuds"),
        LoadSource.GuestRrd => T("historique des VM"),
        LoadSource.Ksm => T("KSM"),
        LoadSource.Ceph => T("Ceph"),
        LoadSource.Hardware => T("matériel lu"),
        LoadSource.Inventory => T("inventaire"),
        LoadSource.Setting => T("paramètre"),
        _ => T("Redfish")
    };

    /// <summary>Traceability tooltip: source, period, step, value (Average or Maximum). A single instant (Ceph): no step.</summary>
    public static string TraceTip(LoadTraceDto? trace)
    {
        if (trace is null)
            return T("Source inconnue");
        var parts = new List<string>();
        if (trace.Sources.Count > 0)
            parts.Add(T("Source : {0}", string.Join(", ", trace.Sources.Select(SourceLabel))));
        if (trace.From is { } from && trace.To is { } to)
            parts.Add(from == to
                ? T("instant : {0} ({1})", LoadReportDisplay.At(from), LoadReportDisplay.ZoneLabel())
                : T("période : {0} à {1} ({2})", LoadReportDisplay.At(from), LoadReportDisplay.At(to), LoadReportDisplay.ZoneLabel()));
        if (trace.StepSeconds is { } step && step > 0)
            parts.Add(T("pas : {0}", LoadReportDisplay.Span(step)));
        if (!string.IsNullOrEmpty(trace.Cf))
            parts.Add(T("valeur : {0}", LoadReportDisplay.CfLabel(trace.Cf)));
        return parts.Count == 0 ? T("Source inconnue") : string.Join(Words.Semicolon, parts);
    }

    /// <summary>Tooltip of a gauge or of a bar: the explained figure (p95, average, peak) then its traceability.</summary>
    public static string FillTip(LoadFillDto fill)
    {
        ArgumentNullException.ThrowIfNull(fill);
        var decimals = fill.Axis == LoadAxis.Iowait ? 1 : 0;
        return T("{0} : p95 {1}, {2}. {3}", AxisLabel(fill.Axis), Pct(fill.P95, decimals), AverageAndPeak(fill), TraceTip(fill.Trace));
    }

    /// <summary>Tooltip of the verdict of a tile: what "Enough storage" or "Slow disks" means, with the configured threshold.</summary>
    public static string VerdictTip(LoadFillDto fill, LoadCapacityThresholds thresholds)
    {
        ArgumentNullException.ThrowIfNull(fill);
        ArgumentNullException.ThrowIfNull(thresholds);
        var threshold = LoadReportDisplay.Number(Threshold(fill.Axis, thresholds), fill.Axis == LoadAxis.Iowait ? 1 : 0);
        return (fill.Axis, fill.Verdict) switch
        {
            (LoadAxis.Iowait, LoadVerdict.Short) => T("Les disques font trop attendre les machines : l'attente de disque (IOwait, p95) dépasse {0} %.", threshold),
            (LoadAxis.Iowait, LoadVerdict.Enough) => T("Les disques répondent assez vite : l'attente de disque (IOwait, p95) reste sous {0} %.", threshold),
            (_, LoadVerdict.Short) => T("Il en manque : le p95 de la période dépasse {0} %.", threshold),
            (_, LoadVerdict.Enough) => T("Il y en a assez : le p95 de la période reste sous {0} %.", threshold),
            _ => T("Pas assez de mesures pour conclure.")
        };
    }

    /// <summary>"41 GB short of getting back under 70%"; null if nothing is short (or no quantified shortage, IOwait).</summary>
    public static string? MissingText(LoadFillDto fill, LoadCapacityThresholds thresholds)
    {
        ArgumentNullException.ThrowIfNull(fill);
        ArgumentNullException.ThrowIfNull(thresholds);
        if (fill.Missing is not { } missing || missing <= 0 || fill.Axis == LoadAxis.Iowait)
            return null;
        var amount = fill.Axis == LoadAxis.Cpu
            ? T("{0} threads", LoadReportDisplay.Number(Math.Ceiling(missing), 0))
            : DisplayFormat.Amount((long)Math.Ceiling(missing));
        return T("Manque {0} pour repasser sous {1} %", amount, thresholds.TargetPercent);
    }

    /// <summary>A bar of "If a node goes down".</summary>
    public sealed record N1Bar(string Label, double Fraction, string Text, string Tone, string Tip);

    /// <summary>"Holds" / "Does not hold".</summary>
    public static string N1State(LoadN1Dto n1) => n1.Fits ? T("Tient") : T("Ne tient pas");

    /// <summary>"Without paris-02, the biggest node".</summary>
    public static string N1Sub(LoadN1Dto n1) => T("Sans {0}, le plus gros nœud", n1.Node);

    /// <summary>"With the target CPU: 38%, 12 threads of margin" (or "4 threads short"); null without a projection.</summary>
    public static string? CpuProjectionLine(LoadCpuProjectionDto? projection)
    {
        if (projection?.TargetPercent is not { } percent)
            return null;
        var margin = projection.Margin is { } m
            ? m >= 0 ? T(", marge {0} threads", LoadReportDisplay.Number(m, 0)) : T(", manque {0} threads", LoadReportDisplay.Number(Math.Ceiling(-m), 0))
            : "";
        return T("Avec le CPU cible : {0}", Pct(percent)) + margin;
    }

    /// <summary>"Without pve2 with the target CPU: 52%, holds"; null without an N-1 projection.</summary>
    public static string? N1ProjectionLine(LoadCpuProjectionDto? projection) =>
        projection is { N1Node: { } node, N1Percent: { } percent }
            ? T("Sans {0} avec le CPU cible : {1}, {2}", node, Pct(percent), projection.N1Fits == false ? T("Ne tient pas").ToLowerInvariant() : T("tient"))
            : null;

    /// <summary>Tooltip of the two projection lines: where the figure comes from.</summary>
    public static string ProjectionTip() =>
        T("Projection : threads utilisés au p95 par les hôtes (historique des nœuds) sur les threads des CPU cibles saisis ; un nœud sans cible garde ses threads actuels.");

    /// <summary>The two bars: CPU (threads used at p95 over those that remain) and RAM (allocated running over that which remains); "short" when it does not hold.</summary>
    public static IReadOnlyList<N1Bar> N1Bars(LoadN1Dto n1, LoadCapacityThresholds thresholds)
    {
        ArgumentNullException.ThrowIfNull(n1);
        ArgumentNullException.ThrowIfNull(thresholds);
        var trace = TraceTip(n1.Trace);
        var cpuTip = T("CPU sans {0} : {1} threads utilisés au p95 pour {2} restants. {3}", n1.Node, LoadReportDisplay.Number(n1.CpuUsedP95, 1), LoadReportDisplay.Number(n1.ThreadsLeft, 0), trace);
        var ramTip = T("RAM sans {0} : {1} utilisée par les hôtes pour {2} restants. {3}", n1.Node, DisplayFormat.Amount((long)n1.RamAllocatedRunning), DisplayFormat.Amount((long)Math.Max(0, n1.RamLeft)), trace);
        N1Bar cpu = n1.CpuMissing is { } cpuMissing && cpuMissing > 0
            ? new N1Bar(T("CPU"), 1, T("manque {0} threads", LoadReportDisplay.Number(Math.Ceiling(cpuMissing), 0)), "bad", cpuTip)
            : new N1Bar(T("CPU"), Fraction(n1.CpuPercent, 100), Pct(n1.CpuPercent), n1.CpuPercent is { } c && c > thresholds.CpuPercent ? "warn" : n1.CpuPercent is null ? "muted" : "ok", cpuTip);
        N1Bar ram = n1.RamMissing is { } ramMissing && ramMissing > 0
            ? new N1Bar(T("RAM"), 1, T("manque {0}", DisplayFormat.Amount((long)Math.Ceiling(ramMissing))), "bad", ramTip)
            : new N1Bar(T("RAM"), Fraction(n1.RamPercent, 100), Pct(n1.RamPercent), n1.RamPercent is { } r && r > thresholds.RamPercent ? "warn" : n1.RamPercent is null ? "muted" : "ok", ramTip);
        return [cpu, ram];
    }

    /// <summary>
    ///     Filter of the limiting factors: "When" and node, each a list of checked badges; empty = all. An item without a node
    ///     (VM, cluster) stays visible as long as no node is checked, and disappears as soon as one that does not concern it is checked.
    /// </summary>
    public static IReadOnlyList<LoadLimitDto> FilterLimits(IReadOnlyList<LoadLimitDto> limits, IReadOnlySet<LoadWhen> whens, IReadOnlySet<string> nodes)
    {
        ArgumentNullException.ThrowIfNull(limits);
        ArgumentNullException.ThrowIfNull(whens);
        ArgumentNullException.ThrowIfNull(nodes);
        return limits
            .Where(l => whens.Count == 0 || whens.Contains(l.When))
            .Where(l => nodes.Count == 0 || l.Nodes.Any(nodes.Contains))
            .ToList();
    }

    /// <summary>"12.5%", "120 MiB", "8 h": number with at most one decimal, unit attached with a space.</summary>
    public static string MeasureText(double value, string unit)
    {
        var number = value.ToString("0.#", _Culture);
        // "MiB" is the neutral unit of the limit: "Mio" in French.
        return unit == "%" ? number + DisplayFormat.PercentSign : string.IsNullOrEmpty(unit) ? number : $"{number} {(unit == "MiB" ? T("Mio") : unit)}";
    }

    /// <summary>An indicator of a node.</summary>
    public sealed record Lamp(string Label, LoadLight Light, string? Hint = null);

    /// <summary>"N-1: Bad. The cluster can lose a node…": the state then the sentence that says what the indicator measures.</summary>
    public static string LampTip(Lamp lamp)
    {
        ArgumentNullException.ThrowIfNull(lamp);
        var state = $"{lamp.Label} : {LightLabel(lamp.Light)}";
        return string.IsNullOrWhiteSpace(lamp.Hint) ? state : $"{state}. {lamp.Hint}";
    }

    /// <summary>The six indicators in order: CPU, contention, RAM, disk, power supply, N-1.</summary>
    public static IReadOnlyList<Lamp> Lamps(LoadNodeHealthDto health)
    {
        ArgumentNullException.ThrowIfNull(health);
        return
        [
            new Lamp(T("CPU"), health.Cpu, T("Part des threads du nœud utilisée au pic (p95).")),
            new Lamp(T("Contention"), health.Contention, T("Temps où des tâches attendent un cœur CPU libre (pression CPU au p95) : élevé, les VM ralentissent.")),
            new Lamp(T("RAM"), health.Ram, T("RAM utilisée au pic (p95), swap et RAM allouée comprises.")),
            new Lamp(T("Disque"), health.Disk, T("Part du temps où le CPU attend le disque (iowait au p95).")),
            new Lamp(T("Alim."), health.Power, T("Puissance consommée au pic, lue sur la carte de gestion (BMC), par rapport à la puissance des alimentations ; gris si non lue.")),
            new Lamp(T("N-1"), health.N1, T("Le cluster peut perdre un nœud et héberger encore toutes les VM (vérifié pour chaque nœud retiré)."))
        ];
    }

    /// <summary>"Xeon Gold 6330 → Xeon Gold 6430" when the target exists, the model alone otherwise; null without a read model.</summary>
    public static string? CpuLine(LoadNodeHealthDto health)
    {
        ArgumentNullException.ThrowIfNull(health);
        var model = LoadReportDisplay.ShortCpuModel(health.CpuModel);
        if (string.IsNullOrWhiteSpace(health.CpuTarget))
            return model;
        return T("{0} → {1}", model ?? "—", LoadReportDisplay.ShortCpuModel(health.CpuTarget) ?? health.CpuTarget);
    }

    /// <summary>Curve of a series (in % of the scale) for a small 300 x 56 area: the line and the area, points as "x,y".</summary>
    public static (string Line, string Area) Spark(IReadOnlyList<LoadPointDto> points, double scaleMax, double width = 300, double height = 56)
    {
        ArgumentNullException.ThrowIfNull(points);
        if (points.Count == 0 || scaleMax <= 0)
            return ("", "");
        var step = points.Count > 1 ? width / (points.Count - 1) : 0;
        var coords = points.Select((p, i) => FormattableString.Invariant($"{i * step:0.#},{height - Fraction(p.Value, scaleMax) * (height - 2) - 1:0.#}")).ToList();
        var line = string.Join(' ', coords);
        var area = FormattableString.Invariant($"0,{height:0.#} {line} {width:0.#},{height:0.#}");
        return (line, area);
    }

    /// <summary>Height (in curve units) of the threshold line on the scale.</summary>
    public static double ThresholdY(double threshold, double scaleMax, double height = 56) =>
        height - Fraction(threshold, scaleMax) * (height - 2) - 1;
}
