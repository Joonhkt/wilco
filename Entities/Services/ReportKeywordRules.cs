using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Validation;

namespace Entities.Services;

/// <summary>
///     Keywords of the report mail, pure and tested core: those provided by wilco and those
///     created (measure, place, calculation, period, display), their value on the last figures read and their replacement in a text.
/// </summary>
public static partial class ReportKeywordRules
{
    public const string Periode = "periode";
    public const string Date = "date";
    public const string NbVm = "nb_vm";
    public const string NbDatacenters = "nb_datacenters";
    public const string NbPbs = "nb_pbs";
    public const string NbNoeuds = "nb_noeuds";
    public const string EnLigne = "en_ligne";
    public const string TauxSauvegardes = "taux_sauvegardes";
    public const string SauvegardesReussies = "sauvegardes_reussies";
    public const string SauvegardesAvertissements = "sauvegardes_avertissements";
    public const string SauvegardesEchecs = "sauvegardes_echecs";
    public const string SauvegardesNonLancees = "sauvegardes_non_lancees";
    public const string SansSauvegarde = "sans_sauvegarde";
    public const string RemplissageMoyen = "remplissage_moyen";
    public const string Stockage = "stockage";
    public const string Cpu = "cpu";
    public const string Ram = "ram";
    public const string Depassements = "depassements";
    public const string PointsAVoir = "points_a_voir";
    public const string Recommandation = "recommandation";
    public const string Operations = "operations";
    public const string Operateurs = "operateurs";
    public const string Paquets = "paquets";
    public const string Certificats = "certificats";
    public const string LaboExpire = "labo_expire";

    /// <summary>Maximum length of a keyword name and maximum number of created keywords.</summary>
    public const int MaxName = 40;

    public const int MaxCreated = 50;

    private static CultureInfo _Culture => ReportMailRules.Culture;
    private static readonly HashSet<ReportStorageKind> _AllStorages = [ReportStorageKind.Proxmox, ReportStorageKind.Ceph, ReportStorageKind.Pbs];
    private static readonly HashSet<ReportStorageKind> _PveStorages = [ReportStorageKind.Proxmox, ReportStorageKind.Ceph];

    /// <summary>Provided keywords, in page order, with what they give.</summary>
    public static IReadOnlyList<(string Name, string Description)> Provided => _Provided.Value;

    private static readonly PerLanguage<IReadOnlyList<(string Name, string Description)>> _Provided = new(() =>
    [
        (PointsAVoir, Messages.Rapport_Mot_PointsAVoir), (EnLigne, Messages.Rapport_Mot_EnLigne), (TauxSauvegardes, Messages.Rapport_Mot_TauxSauvegardes),
        (RemplissageMoyen, Messages.Rapport_Mot_RemplissageMoyen), (Depassements, Messages.Rapport_Mot_Depassements),
        (Recommandation, Messages.Rapport_Mot_Recommandation), (Cpu, Messages.Rapport_Mot_Cpu), (Ram, Messages.Rapport_Mot_Ram),
        (Stockage, Messages.Rapport_Mot_Stockage), (Paquets, Messages.Rapport_Mot_Paquets), (Operations, Messages.Rapport_Mot_Operations),
        (Operateurs, Messages.Rapport_Mot_Operateurs), (Periode, Messages.Rapport_Mot_Periode), (Date, Messages.Rapport_Mot_Date),
        (NbVm, Messages.Rapport_Mot_NbVm), (NbDatacenters, Messages.Rapport_Mot_NbDatacenters), (NbPbs, Messages.Rapport_Mot_NbPbs),
        (NbNoeuds, Messages.Rapport_Mot_NbNoeuds), (SauvegardesReussies, Messages.Rapport_Mot_SauvegardesReussies),
        (SauvegardesAvertissements, Messages.Rapport_Mot_SauvegardesAvertissements), (SauvegardesEchecs, Messages.Rapport_Mot_SauvegardesEchecs),
        (SauvegardesNonLancees, Messages.Rapport_Mot_SauvegardesNonLancees), (SansSauvegarde, Messages.Rapport_Mot_SansSauvegarde),
        (Certificats, Messages.Rapport_Mot_Certificats), (LaboExpire, Messages.Rapport_Mot_LaboExpire)
    ]);

    /// <summary>Provided keywords shown by default in the tab; the others are collapsed.</summary>
    public static IReadOnlySet<string> Main { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        PointsAVoir, EnLigne, TauxSauvegardes, RemplissageMoyen, Depassements, Recommandation, Cpu, Ram, Stockage, Paquets, Operations
    };

    [GeneratedRegex(@"^[a-z][a-z0-9_]*$")]
    private static partial Regex NameFormat();

    [GeneratedRegex(@"\{\{\s*(?<name>[a-z0-9_]+)\s*\}\}")]
    private static partial Regex Token();

    /// <summary>Refusal in plain words of a created keyword: name (lowercase, digits, "_"), not that of a provided one or of another created one.</summary>
    public static string? Refusal(ReportKeywordDto keyword, IEnumerable<string> others)
    {
        ArgumentNullException.ThrowIfNull(keyword);
        ArgumentNullException.ThrowIfNull(others);
        var name = keyword.Name;
        if (string.IsNullOrEmpty(name) || name.Length > MaxName || !NameFormat().IsMatch(name))
            return string.Format(_Culture, Messages.Rapport_Refus_NomMotCle, MaxName);
        if (Provided.Any(p => p.Name == name))
            return string.Format(_Culture, Messages.Rapport_Refus_MotCleFourni, name);
        if (others.Contains(name, StringComparer.Ordinal))
            return string.Format(_Culture, Messages.Rapport_Refus_MotCleEnDouble, name);
        if (keyword.Where is { Length: > 64 })
            return Messages.Rapport_Refus_Lieu;
        if (HiddenCharacters.In(keyword.Where ?? ""))
            return Messages.Rapport_Refus_CaracteresCaches;
        return null;
    }

    /// <summary>Keywords without refusal (a null or refused item is left out, the others stay), never an exception.</summary>
    public static IReadOnlyList<ReportKeywordDto> ValidKeywords(IReadOnlyList<ReportKeywordDto?>? keywords)
    {
        var all = keywords ?? [];
        return [.. all.Where((k, i) => k is not null && Refusal(k, all.Take(i).OfType<ReportKeywordDto>().Select(o => o.Name)) is null).OfType<ReportKeywordDto>()];
    }

    /// <summary>Names of the keywords written in a text ("{{cpu}}").</summary>
    public static IReadOnlyList<string> Used(string? text) =>
        string.IsNullOrEmpty(text) ? [] : [.. Token().Matches(text).Select(m => m.Groups["name"].Value).Distinct(StringComparer.Ordinal)];

    /// <summary>Replaces each known keyword by its value (passed through <paramref name="encode" />); an unknown one stays as is.</summary>
    public static string Replace(string text, IReadOnlyDictionary<string, string> values, Func<string, string> encode)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(encode);
        return Token().Replace(text, m => values.TryGetValue(m.Groups["name"].Value, out var value) ? encode(value) : m.Value);
    }

    /// <summary>Values of all keywords (provided then created) on the view.</summary>
    public static IReadOnlyList<ReportKeywordValueDto> Evaluate(ReportView view, IReadOnlyList<ReportKeywordDto> created, int threshold)
    {
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(created);
        var data = view.Data;
        var values = new List<ReportKeywordValueDto>();
        var descriptions = Provided.ToDictionary(p => p.Name, p => p.Description, StringComparer.Ordinal);

        void Add(string name, string text, double? number = null, double? fraction = null, string? detail = null, bool better = false, string? link = null) =>
            values.Add(new ReportKeywordValueDto
            {
                Name = name, Description = descriptions[name], Text = text, Number = number, Fraction = fraction, Detail = detail, Provided = true,
                HigherIsBetter = better, Link = link
            });

        var (online, nodes, restarted) = ReportMailRules.NodesOnline(data);
        var stats = ReportMailRules.Backups(data, ReportPeriod.Week, view.Now);
        var fill = ReportMailRules.Fill(data, _AllStorages);
        var fillChange = ReportMailRules.Change(ReportMailRules.FillSeries(data, _AllStorages, null, ReportPeriod.Week, view.Now));
        var noBackup = ReportMailRules.NoBackup(view).Count;
        var findings = data.Findings.Count(f => f.Severity is HealthSeverity.Critical or HealthSeverity.Warning);
        var cpu = ReportMailRules.Average(ReportMailRules.NodeSeries(data, false, null, ReportPeriod.Week, view.Now));
        var ram = ReportMailRules.Average(ReportMailRules.NodeSeries(data, true, null, ReportPeriod.Week, view.Now));
        var storage = ReportMailRules.Fill(data, _PveStorages);
        var vms = data.GuestCounts.Values.Sum();
        var labo = data.Labo.Count(l => l.ExpiresAt <= view.Now + ReportMailRules.Length(ReportPeriod.Week));

        Add(PointsAVoir, Count(findings), findings, link: "/health");
        Add(EnLigne, nodes == 0 ? "—" : ReportMailRules.Percent((double)online / nodes), nodes == 0 ? null : 100d * online / nodes,
            nodes == 0 ? null : (double)online / nodes, OnlineDetail(online, nodes, restarted), true, AppLinks.Datacenters);
        if (data.Protection is { Guests: > 0 } p)
            Add(TauxSauvegardes, ReportMailRules.Percent((double)p.Protected / p.Guests), 100d * p.Protected / p.Guests, (double)p.Protected / p.Guests,
                BackupProtectionRules.Text(p), true, AppLinks.BackupPlanner());
        else
            Add(TauxSauvegardes, stats.Total == 0 ? "—" : ReportMailRules.Percent((double)stats.Ok / stats.Total), stats.Total == 0 ? null : 100d * stats.Ok / stats.Total,
                stats.Total == 0 ? null : (double)stats.Ok / stats.Total,
                stats.Total == 0 ? Messages.Rapport_Detail_AucunPassage : string.Format(_Culture, Messages.Rapport_Detail_Passages, stats.Ok, stats.Total), true,
                AppLinks.BackupPlanner());
        Add(RemplissageMoyen, fill is { } f ? ReportMailRules.Percent(f) : "—", fill * 100, fill,
            fillChange is { } c ? string.Format(_Culture, Messages.Rapport_Detail_Remplissage, Points(c)) : Messages.Rapport_Detail_RemplissageSansEcart,
            link: "/reports/pra");
        Add(Depassements, Count(ReportMailRules.AboveThreshold(view, threshold).Count), ReportMailRules.AboveThreshold(view, threshold).Count, link: "/health");
        Add(Recommandation, ReportMailRules.Recommendation(view).Text);
        Add(Cpu, cpu is { } cp ? ReportMailRules.Percent(cp) : "—", cpu * 100, cpu, link: AppLinks.Datacenters);
        Add(Ram, ram is { } r ? ReportMailRules.Percent(r) : "—", ram * 100, ram, link: AppLinks.Datacenters);
        Add(Stockage, storage is { } s ? ReportMailRules.Percent(s) : "—", storage * 100, storage, link: "/reports/pra");
        Add(Paquets, ReportMailRules.PackagesKnown(data) ? Count(data.Packages) : "—", ReportMailRules.PackagesKnown(data) ? data.Packages : null, link: "/reports/updates");
        Add(Operations, Count(data.Operations), data.Operations,
            detail: Words.Format(data.Operators, Messages.Rapport_Detail_UnePersonne, Messages.Rapport_Detail_Personnes),
            link: AppLinks.Audit());
        Add(Operateurs, Count(data.Operators), data.Operators, link: AppLinks.Audit());
        Add(Periode, ReportMailRules.PeriodText(view.Now, view.Zone));
        Add(Date, TimeZoneInfo.ConvertTime(view.Now, view.Zone).ToString("dddd dd/MM", _Culture).Replace(" 0", " ", StringComparison.Ordinal));
        Add(NbVm, Count(vms), vms, link: "/inventory");
        Add(NbDatacenters, Count(data.Datacenters.Count), data.Datacenters.Count, link: AppLinks.Datacenters);
        Add(NbPbs, Count(data.PbsServers.Count), data.PbsServers.Count, link: "/pbs");
        Add(NbNoeuds, Count(nodes), nodes, link: AppLinks.Datacenters);
        Add(SauvegardesReussies, Count(stats.Ok), stats.Ok, link: AppLinks.BackupPlanner());
        Add(SauvegardesAvertissements, Count(stats.Warnings), stats.Warnings, link: AppLinks.BackupPlanner());
        Add(SauvegardesEchecs, Count(stats.Failed), stats.Failed, link: AppLinks.BackupPlanner());
        Add(SauvegardesNonLancees, Count(stats.Missed), stats.Missed, link: AppLinks.BackupPlanner());
        Add(SansSauvegarde, Count(noBackup), noBackup, link: "/inventory");
        var certificates = data.Findings.Count(f => f.Check == "certificate");
        Add(Certificats, Count(certificates), certificates, link: "/health");
        Add(LaboExpire, Count(labo), labo, link: "/lab");

        values.AddRange(created.Select(k => Created(view, k)));
        return values;
    }

    /// <summary>Value of a created keyword.</summary>
    public static ReportKeywordValueDto Created(ReportView view, ReportKeywordDto keyword)
    {
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(keyword);
        var data = view.Data;
        var place = string.IsNullOrWhiteSpace(keyword.Where) ? null : keyword.Where;
        var description = Describe(keyword, data);
        ReportKeywordValueDto Value(string text, double? number, double? fraction) => new()
        {
            Name = keyword.Name, Description = description, Text = text, Number = number, Fraction = fraction
        };

        switch (keyword.Measure)
        {
            case ReportMeasure.Cpu or ReportMeasure.Ram:
            {
                var series = ReportMailRules.NodeSeries(data, keyword.Measure == ReportMeasure.Ram, place, keyword.Period, view.Now);
                var ramTotal = data.Nodes.Where(n => place is null || n.DatacenterId == place)
                    .Sum(n => n.Usage.GetValueOrDefault(keyword.Period)?.MemTotal ?? 0);
                return FromSeries(series, keyword, keyword.Measure == ReportMeasure.Ram ? ramTotal : null, Value);
            }
            case ReportMeasure.Storage or ReportMeasure.Ceph or ReportMeasure.Pbs:
            {
                IReadOnlySet<ReportStorageKind> kinds = keyword.Measure switch
                {
                    ReportMeasure.Ceph => new HashSet<ReportStorageKind> { ReportStorageKind.Ceph },
                    ReportMeasure.Pbs => new HashSet<ReportStorageKind> { ReportStorageKind.Pbs },
                    _ => _PveStorages
                };
                var total = data.Storages.Where(s => kinds.Contains(s.Kind) && (place is null || s.PlaceId == place)).Sum(s => s.Total);
                var weighted = true;
                return FromSeries(ReportMailRules.FillSeries(data, kinds, place, keyword.Period, view.Now, weighted), keyword, weighted ? total : null, Value);
            }
            case ReportMeasure.Backups:
            {
                var scoped = place is null ? data : data with { Runs = [.. data.Runs.Where(r => r.DatacenterId == place)] };
                var stats = ReportMailRules.Backups(scoped, keyword.Period, view.Now);
                if (keyword.Display == ReportDisplay.Number)
                    return Value(Count(stats.Total), stats.Total, null);
                return stats.Total == 0 ? Value("—", null, null) : Value(ReportMailRules.Percent((double)stats.Ok / stats.Total), 100d * stats.Ok / stats.Total, (double)stats.Ok / stats.Total);
            }
            case ReportMeasure.Alerts:
            {
                var name = place is null ? null : data.Datacenters.FirstOrDefault(d => d.Id == place)?.Name;
                // Place set but absent from the data (unticked, deleted): "—" like CPU and RAM, never all the alerts under its name.
                if (place is not null && name is null)
                    return Value("—", null, null);
                var count = data.Findings.Count(f => f.Severity is HealthSeverity.Critical or HealthSeverity.Warning && (name is null || f.DatacenterName == name));
                return Value(Count(count), count, null);
            }
            case ReportMeasure.Operations:
            {
                var count = data.OperationsByPeriod.GetValueOrDefault(keyword.Period, data.Operations);
                return Value(Count(count), count, null);
            }
            default:
            {
                // A chosen datacenter: its packages alone, "—" if they have not been read.
                if (place is not null)
                    return data.PackagesByDatacenter.TryGetValue(place, out var packages) ? Value(Count(packages), packages, null) : Value("—", null, null);
                return ReportMailRules.PackagesKnown(data) ? Value(Count(data.Packages), data.Packages, null) : Value("—", null, null);
            }
        }
    }

    /// <summary>The place ("Where") counts for this measure; the operations log is that of the whole estate, without a place.</summary>
    public static bool UsesPlace(ReportMeasure measure) => measure != ReportMeasure.Operations;

    /// <summary>"RAM des nœuds de Paris au pic de la semaine".</summary>
    public static string Describe(ReportKeywordDto keyword, ReportDataDto data)
    {
        ArgumentNullException.ThrowIfNull(keyword);
        ArgumentNullException.ThrowIfNull(data);
        var measure = keyword.Measure switch
        {
            ReportMeasure.Cpu => Messages.Rapport_Mesure_Cpu,
            ReportMeasure.Ram => Messages.Rapport_Mesure_Ram,
            ReportMeasure.Storage => Messages.Rapport_Mesure_Stockage,
            ReportMeasure.Ceph => Messages.Rapport_Mesure_Ceph,
            ReportMeasure.Pbs => Messages.Rapport_Mesure_Pbs,
            ReportMeasure.Backups => Messages.Rapport_Mesure_Sauvegardes,
            ReportMeasure.Alerts => Messages.Rapport_Mesure_Alertes,
            ReportMeasure.Operations => Messages.Rapport_Mesure_Operations,
            _ => Messages.Rapport_Mesure_Paquets
        };
        var where = string.IsNullOrWhiteSpace(keyword.Where) || !UsesPlace(keyword.Measure)
            ? Messages.Rapport_Lieu_Parc
            : data.Datacenters.Concat(data.PbsServers).FirstOrDefault(p => p.Id == keyword.Where)?.Name ?? keyword.Where;
        var calc = keyword.Calc switch
        {
            ReportCalc.Peak => Messages.Rapport_Calcul_Pic,
            ReportCalc.Change => Messages.Rapport_Calcul_Ecart,
            ReportCalc.DaysToFull => Messages.Rapport_Calcul_JoursAvantPlein,
            _ => Messages.Rapport_Calcul_Moyenne
        };
        var period = keyword.Period switch
        {
            ReportPeriod.Day => Messages.Rapport_Periode_Jour,
            ReportPeriod.Month => Messages.Rapport_Periode_Mois,
            _ => Messages.Rapport_Periode_Semaine
        };
        return string.Format(_Culture, Messages.Rapport_Description, measure, where, calc, period);
    }

    /// <summary>Values to replace in a text: name → displayed text.</summary>
    public static IReadOnlyDictionary<string, string> Texts(IEnumerable<ReportKeywordValueDto> values) =>
        values.GroupBy(v => v.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Text, StringComparer.Ordinal);

    private static ReportKeywordValueDto FromSeries(IReadOnlyList<ReportSample> series, ReportKeywordDto keyword, double? total,
        Func<string, double?, double?, ReportKeywordValueDto> value)
    {
        switch (keyword.Calc)
        {
            case ReportCalc.DaysToFull:
            {
                var days = ReportMailRules.DaysToFull(series);
                return days is { } d ? value(Text.T("{0} j", Math.Round(d)), Math.Round(d), null) : value("—", null, null);
            }
            case ReportCalc.Change:
            {
                var change = ReportMailRules.Change(series);
                if (change is not { } c)
                    return value("—", null, null);
                return keyword.Display == ReportDisplay.Gigabytes && total is > 0
                    ? value(Signed(c * total.Value / (double)ByteUnits.Gib, " " + Text.T("Go")), c * total.Value, null)
                    : value(Points(c), Math.Round(c * 100), null);
            }
            default:
            {
                var fraction = keyword.Calc == ReportCalc.Peak ? ReportMailRules.Peak(series) : ReportMailRules.Average(series);
                if (fraction is not { } f)
                    return value("—", null, null);
                return keyword.Display switch
                {
                    ReportDisplay.Gigabytes when total is > 0 => value(ReportMailRules.Gigabytes(f * total.Value) + " " + Text.T("Go"), f * total.Value, f),
                    ReportDisplay.Number => value(Math.Round(f * 100).ToString("0", _Culture), Math.Round(f * 100), f),
                    _ => value(ReportMailRules.Percent(f), Math.Round(f * 100), f)
                };
            }
        }
    }

    private static string OnlineDetail(int online, int total, int restarted) => total == 0
        ? Messages.Rapport_Detail_AucunNoeud
        : online == total && restarted == 0
            ? string.Format(_Culture, Messages.Rapport_Detail_EnLigneSemaine, online, total)
            : restarted > 0
                ? string.Format(_Culture, Words.Of(restarted, Messages.Rapport_Detail_EnLigneUnRedemarre, Messages.Rapport_Detail_EnLigneRedemarres), online, total, restarted)
                : string.Format(_Culture, Messages.Rapport_Detail_EnLigne, online, total);

    /// <summary>"+2 points", "−1 point", "stable".</summary>
    public static string Points(double change)
    {
        var points = (int)Math.Round(change * 100);
        return points switch
        {
            0 => Messages.Rapport_Stable,
            1 or -1 => string.Format(_Culture, Messages.Rapport_Point, Sign(points)),
            _ => string.Format(_Culture, Messages.Rapport_Points, Sign(points))
        };
    }

    private static string Signed(double value, string unit) => (value >= 0 ? "+" : "−") + Math.Abs(value).ToString("0.0", _Culture) + unit;

    private static string Sign(int value) => (value > 0 ? "+" : "−") + Math.Abs(value).ToString(_Culture);

    private static string Count(int value) => value.ToString("N0", _Culture);
}
