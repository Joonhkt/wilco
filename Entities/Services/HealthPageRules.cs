using System.Globalization;
using Entities.Localization;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Pure core of the Health page (code-behind <c>HealthPage.razor.cs</c>): class, icon and names of a severity, ring of a block, link and
///     title of a block, points of the chosen block, search, busy button, name of the author of a rerun. Tested.
/// </summary>
public static class HealthPageRules
{
    /// <summary>Radius of the SVG circle of a ring (viewBox 84).</summary>
    public const double RingRadius = 34;

    /// <summary>Gap between two arcs of a ring.</summary>
    public const double RingGap = 2;

    /// <summary>Circumference of the circle of a ring.</summary>
    public static readonly double Circumference = 2 * Math.PI * RingRadius;

    /// <summary>Tint class of a severity (<c>sev-…</c>).</summary>
    public static string SeverityCss(HealthSeverity severity) => severity switch
    {
        HealthSeverity.Critical => "critical",
        HealthSeverity.Warning => "warning",
        _ => "info"
    };

    /// <summary>Bootstrap icon of a severity.</summary>
    public static string SeverityIcon(HealthSeverity severity) => severity switch
    {
        HealthSeverity.Critical => "bi-x-octagon-fill",
        HealthSeverity.Warning => "bi-exclamation-triangle-fill",
        _ => "bi-info-circle-fill"
    };

    /// <summary>Name of a severity in the plural.</summary>
    public static string SeverityPlural(HealthSeverity severity) => severity switch
    {
        HealthSeverity.Critical => Text.T("Critiques"),
        HealthSeverity.Warning => Text.T("Avertissements"),
        _ => Text.T("Informations")
    };

    /// <summary>Name of a severity in the singular.</summary>
    public static string SeveritySingular(HealthSeverity severity) => severity switch
    {
        HealthSeverity.Critical => Text.T("Critique"),
        HealthSeverity.Warning => Text.T("Avertissement"),
        _ => Text.T("Information")
    };

    /// <summary>Number of an SVG attribute: two decimals at most, decimal point.</summary>
    public static string Number(double value) => InvariantNumber.Hundredths(value);

    /// <summary>HTML identifier of the "Ignore" rule ("See the rule" link of the Ceph page).</summary>
    public static string RuleAnchor(string id) => "health-ignored-" + id;

    /// <summary>HTML identifier of the "Ignore" rule of a numeric identifier.</summary>
    public static string RuleAnchor(long id) => RuleAnchor(id.ToString(CultureInfo.InvariantCulture));

    /// <summary>List limited to a block (shareable link, like those of the dashboard and of the Datacenters page).</summary>
    public static string BlockLink(string id) => $"/health?dc={AppLinks.Dc(id)}";

    /// <summary>"Paris DC1: 1 critical, 4 warnings · 1 check not done", "Metz: check impossible".</summary>
    public static string BlockTitle(HealthSectionDto section)
    {
        ArgumentNullException.ThrowIfNull(section);
        var result = section.Error is not null ? Text.T("vérification impossible") : HealthText.Counts(section.Critical, section.Warnings, section.Infos);
        var skipped = section.Skipped.Count switch
        {
            0 => "",
            1 => Text.T(" · 1 vérification non faite"),
            var n => Text.T(" · {0} vérifications non faites", n)
        };
        return Text.T("{0} ({1}) : {2}", section.Name, KindName(section.Kind), result + skipped);
    }

    /// <summary>The requested block ("?dc=") does not exist in the result: neither a datacenter nor a PBS server of that name (no block requested: no).</summary>
    public static bool UnknownBlock(HealthReportDto report, string? datacenterId)
    {
        ArgumentNullException.ThrowIfNull(report);
        return datacenterId is not null && report.Sections.Count > 0 && report.Sections.All(s => s.Id != datacenterId);
    }

    /// <summary>Points of the chosen block, otherwise of all blocks (already sorted by the API).</summary>
    public static IEnumerable<HealthFindingDto> Scoped(HealthReportDto report, string? datacenterId)
    {
        ArgumentNullException.ThrowIfNull(report);
        return datacenterId is null ? report.Findings : report.Sections.Where(s => s.Id == datacenterId).SelectMany(s => s.Findings);
    }

    /// <summary>Bootstrap icon of the kind of a block: the same as Infrastructure (datacenters: buildings, PBS servers: archive).</summary>
    public static string KindIcon(HealthSectionKind kind) => kind == HealthSectionKind.Pbs ? "bi-archive" : "bi-buildings";

    /// <summary>Name of the kind of a block (tooltip and label of the icon): a datacenter and a PBS server with the same name are told apart.</summary>
    public static string KindName(HealthSectionKind kind) => kind == HealthSectionKind.Pbs ? Text.T("Serveur PBS") : Text.T("Datacenter Proxmox");

    /// <summary>The point belongs to the block: its stable key starts with the block identifier (<see cref="HealthAlertRules.Key" />).</summary>
    private static bool InBlock(HealthFindingDto finding, string datacenterId) =>
        finding.Key?.StartsWith(datacenterId + "/", StringComparison.Ordinal) == true;

    /// <summary>
    ///     "Ignored" decisions shown with the same filters as the list: block (an "all blocks" decision stays, its points are those of the
    ///     block), severity, family (a family without a box is never hidden) and search. The rule opened by a link (<paramref name="focusedRule" />)
    ///     always stays. Source of the count and of the list of the section.
    /// </summary>
    public static IReadOnlyList<HealthIgnoredDto> IgnoredShown(HealthReportDto report, string? datacenterId, IReadOnlySet<HealthSeverity> severities,
        IReadOnlySet<string> categories, IReadOnlyCollection<string> familyOptions, string? search, string? focusedRule)
    {
        ArgumentNullException.ThrowIfNull(report);
        var shown = new List<HealthIgnoredDto>();
        foreach (var ignored in report.Ignored)
        {
            var decision = ignored.Decision;
            if (focusedRule is not null && decision.Id.ToString(CultureInfo.InvariantCulture) == focusedRule)
            {
                shown.Add(ignored);
                continue;
            }

            if (datacenterId is not null && decision.SectionId is { } section && section != datacenterId)
                continue;
            var findings = datacenterId is not null && decision.SectionId is null ? [.. ignored.Findings.Where(f => InBlock(f, datacenterId))] : ignored.Findings;
            var category = findings.Count > 0 ? findings[0].Category : decision.Category;
            var title = findings.Count == 1 ? findings[0].Title : decision.Title;
            if (!SelectionRules.Matches(severities, decision.Severity)
                || (familyOptions.Contains(category) && !SelectionRules.Matches(categories, category))
                || (!string.IsNullOrWhiteSpace(search)
                    && !$"{category} {title} {decision.SectionName}".Contains(search.Trim(), StringComparison.OrdinalIgnoreCase)))
                continue;
            shown.Add(findings == ignored.Findings ? ignored : ignored with { Findings = findings });
        }

        return shown;
    }

    /// <summary>Checks not done of the chosen block, otherwise of all blocks.</summary>
    public static IEnumerable<string> ScopedSkipped(HealthReportDto report, string? datacenterId)
    {
        ArgumentNullException.ThrowIfNull(report);
        return datacenterId is null ? report.Skipped : report.Sections.Where(s => s.Id == datacenterId).SelectMany(s => s.Skipped);
    }

    /// <summary>Free search: family, title, detail, datacenter or label of an object contains the text (case-insensitive); an empty text retains everything.</summary>
    public static bool MatchesSearch(HealthFindingDto finding, string? search)
    {
        ArgumentNullException.ThrowIfNull(finding);
        return string.IsNullOrWhiteSpace(search)
               || $"{finding.Category} {finding.Title} {finding.Detail} {finding.DatacenterName} {string.Join(' ', finding.Items.Select(i => i.Label))}"
                   .Contains(search.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Points retained by the free search: the common source of the top counters, of "To handle first" and of the list (empty text: all).</summary>
    public static List<HealthFindingDto> Searched(IEnumerable<HealthFindingDto> findings, string? search)
    {
        ArgumentNullException.ThrowIfNull(findings);
        return findings.Where(f => MatchesSearch(f, search)).ToList();
    }

    /// <summary>
    ///     Nothing to rerun: the person only sees datacenter blocks reduced to their VMs, no whole datacenter or PBS, nor a whole datacenter
    ///     pending: the API would return the last report without rerunning anything.
    /// </summary>
    public static bool NothingToRefresh(HealthReportDto? report, Func<string, bool> readsWholeDatacenter)
    {
        ArgumentNullException.ThrowIfNull(readsWholeDatacenter);
        return report is { Sections.Count: > 0 }
               && report.Sections.All(s => s.Kind == HealthSectionKind.Datacenter && !readsWholeDatacenter(s.Id))
               && report.NotChecked.All(t => t.Kind == HealthSectionKind.Datacenter && !readsWholeDatacenter(t.Id));
    }

    /// <summary>
    ///     Busy button: rerun requested here (<paramref name="pending" />, "*" for all), or a run in progress that covers this block
    ///     (<paramref name="targetId" /> null: all checks).
    /// </summary>
    public static bool IsBusy(IReadOnlySet<string> pending, HealthRunDto? current, string? targetId)
    {
        ArgumentNullException.ThrowIfNull(pending);
        return pending.Contains("*") || (targetId is not null && pending.Contains(targetId))
                                     || (current is { } run && (targetId is null || run.Targets is null || run.Targets.Any(t => t.Id == targetId)));
    }

    /// <summary>
    ///     Time of the last check shown at the top: the most recent between the last full check and that of each block (a rerun of a single
    ///     block is more recent than the full one). <c>FromFull</c>: it is the full one (its duration is the one displayed).
    /// </summary>
    public static (DateTimeOffset At, bool FromFull)? LastChecked(DateTimeOffset? lastFull, IEnumerable<HealthSectionDto>? sections)
    {
        var newest = sections?.Select(s => s.FinishedAt).DefaultIfEmpty().Max() ?? default;
        if (lastFull is { } full && (newest == default || full >= newest))
            return (full, true);
        return newest == default ? null : (newest, false);
    }

    /// <summary>The name of whoever launched the check is shown: to those who see accounts, to oneself, and for an automatic rerun.</summary>
    public static bool MayName(bool seesAccounts, string? me, string? requestedBy) =>
        seesAccounts || string.IsNullOrEmpty(requestedBy) || string.Equals(requestedBy, me, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    ///     Who reads, for <see cref="MayName" />: in "view as", the viewed person (their rights: <paramref name="ui" /> carries them, their
    ///     name if it is an address), never the admin's session; otherwise the session. Same masking as a real sign-in of this person.
    /// </summary>
    public static (bool SeesAccounts, string? Me) Reader(UiAccess ui, string? sessionName, string? viewedName)
    {
        ArgumentNullException.ThrowIfNull(ui);
        var me = !ui.ViewingAs ? sessionName : viewedName is { } name && name.Contains('@', StringComparison.Ordinal) ? name : null;
        return (ui.InAny(Constants.UserRoles.ReadAudit), me);
    }
}
