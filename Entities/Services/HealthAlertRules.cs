using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>Decision that ends when the decisions are applied: expired, or lifted because the alert gets worse (with the reason).</summary>
public sealed record HealthDecisionClosure(HealthDecisionDto Decision, HealthDecisionEnd End, string Note);

/// <summary>
///     Result of the decisions applied to the last result: blocks without the ignored points (counters, levels and badge follow from them),
///     ongoing decisions with their points, decisions that end.
/// </summary>
public sealed record HealthDecisionOutcome(
    IReadOnlyList<HealthSectionDto> Sections,
    IReadOnlyList<HealthIgnoredDto> Ignored,
    IReadOnlyList<HealthDecisionClosure> Closures);

/// <summary>
///     Ignored Health alerts (pure core): stable key of an alert, and effective state of the points against the memorized decisions.
///     <list type="bullet">
///         <item>key = block (datacenter or PBS server) + check + object, independent of the displayed text (figures, dates);</item>
///         <item>a "this alert" decision targets a key; "this type of check everywhere" targets all the alerts of the check;</item>
///         <item>it ends at its deadline, or if the alert gets worse: severity higher than at the time of the decision (both
///         scopes), new item concerned ("this alert" only: a decision by type covers all objects);</item>
///         <item>an alert covered by an ongoing decision leaves the blocks (counters) and goes into "Ignored".</item>
///     </list>
/// </summary>
public static class HealthAlertRules
{
    /// <summary>Maximum length of a key (database column, request validation).</summary>
    public const int MaxKeyLength = 400;

    /// <summary>Maximum number of new items mentioned in the reason for lifting.</summary>
    private const int NamedItems = 3;

    /// <summary>"dc-1/node-ram/pve1", "dc-1/dc-quorum" (without object). The key is truncated to <see cref="MaxKeyLength" /> characters.</summary>
    public static string Key(string sectionId, string check, string? subject)
    {
        var key = string.IsNullOrEmpty(subject) ? $"{sectionId}/{check}" : $"{sectionId}/{check}/{subject}";
        return key.Length <= MaxKeyLength ? key : key[..MaxKeyLength];
    }

    /// <summary>Is the point targeted by the decision (same key, or same check for an "everywhere" decision)?</summary>
    public static bool Matches(HealthDecisionDto decision, HealthFindingDto finding) =>
        finding is { Key: not null, Check: not null }
        && (decision.Scope == HealthIgnoreScope.Check
            ? string.Equals(decision.Check, finding.Check, StringComparison.Ordinal)
            : string.Equals(decision.Key, finding.Key, StringComparison.Ordinal));

    /// <summary>
    ///     Reason to lift the decision against this point, null if it does not get worse: severity higher than at the time of the decision, or
    ///     ("this alert" scope) item concerned that was absent at the time of the decision.
    /// </summary>
    public static string? Aggravation(HealthDecisionDto decision, HealthFindingDto finding)
    {
        if (finding.Severity > decision.Severity)
            return string.Format(CultureInfo.CurrentCulture, Messages.HealthDecision_Note_Severity, SeverityLabel(decision.Severity), SeverityLabel(finding.Severity));
        if (decision.Scope != HealthIgnoreScope.Alert || EndsWithItsCause(decision.Check))
            return null;
        var known = decision.Items.ToHashSet(StringComparer.Ordinal);
        var added = finding.Items.Select(i => i.Label).Where(l => !known.Contains(l)).Distinct(StringComparer.Ordinal).ToList();
        if (added.Count == 0)
            return null;
        var named = string.Join(", ", added.Take(NamedItems)) + (added.Count > NamedItems ? "…" : "");
        return string.Format(CultureInfo.CurrentCulture, Messages.HealthDecision_Note_NewItems, named);
    }

    /// <summary>
    ///     Alert whose items illustrate the cause without defining it ("Promised RAM" of a node: its biggest VMs of the moment): one more VM
    ///     in the list does not lift the decision; it ends when the alert disappears from a checked block (cause solved).
    /// </summary>
    public static bool EndsWithItsCause(string check) => check == RamAssignedRules.HealthCheck;

    /// <summary>
    ///     Decision as its reader may see it: an "everywhere" one keeps the title of the alert where it was taken, which may name a node or a VM of a
    ///     datacenter that a restricted account does not see; it then reads the family instead, as the page shows it.
    /// </summary>
    public static HealthDecisionDto SeenBy(HealthDecisionDto decision, bool everything)
    {
        ArgumentNullException.ThrowIfNull(decision);
        return everything || decision.Scope != HealthIgnoreScope.Check ? decision : decision with { Title = decision.Category };
    }

    /// <summary>Deadline of a decision made at <paramref name="now" />: null for "until further notice".</summary>
    public static DateTimeOffset? ExpiresAt(DateTimeOffset now, int? days) => days is { } d ? now.AddDays(d) : null;

    /// <summary>
    ///     Applies the ongoing decisions (<paramref name="open" />) to the last result: passed deadlines, worsenings (a lifted decision no
    ///     longer covers any point, even those that do not get worse), then points removed from the blocks. A "this alert" decision takes
    ///     precedence over an "everywhere" decision that would target the same point.
    /// </summary>
    public static HealthDecisionOutcome Apply(IReadOnlyList<HealthSectionDto> sections, IReadOnlyList<HealthDecisionDto> open, DateTimeOffset now)
    {
        var closures = new List<HealthDecisionClosure>();
        var ended = new HashSet<long>();
        foreach (var decision in open.Where(d => d.ExpiresAt is { } at && at <= now))
        {
            closures.Add(new HealthDecisionClosure(decision, HealthDecisionEnd.Expired, Messages.HealthDecision_Note_Expired));
            ended.Add(decision.Id);
        }

        var findings = sections.SelectMany(s => s.Findings).ToList();
        // "Set": until the next check of its block (started after the decision, readable); alert absent: solved, still there: it comes back.
        foreach (var decision in open.Where(d => !ended.Contains(d.Id) && d.Reason == HealthIgnoreReason.Resolved
                                                 && sections.Any(s => s.Id == d.SectionId && s.Error is null && s.StartedAt > d.CreatedAt)))
        {
            var back = findings.Any(f => Matches(decision, f));
            closures.Add(back
                ? new HealthDecisionClosure(decision, HealthDecisionEnd.Expired, Messages.HealthDecision_Note_StillThere)
                : new HealthDecisionClosure(decision, HealthDecisionEnd.Resolved, Messages.HealthDecision_Note_Resolved));
            ended.Add(decision.Id);
        }

        // Cause solved: the alert is no longer in its block, which was checked (a block that cannot be read says nothing).
        foreach (var decision in open.Where(d => !ended.Contains(d.Id) && d.Scope == HealthIgnoreScope.Alert && EndsWithItsCause(d.Check)
                                                 && sections.Any(s => s.Id == d.SectionId && s.Error is null)
                                                 && !findings.Any(f => Matches(d, f))))
        {
            closures.Add(new HealthDecisionClosure(decision, HealthDecisionEnd.Resolved, Messages.HealthDecision_Note_Resolved));
            ended.Add(decision.Id);
        }

        foreach (var decision in open.Where(d => !ended.Contains(d.Id)))
        {
            foreach (var finding in findings.Where(f => Matches(decision, f)))
            {
                if (Aggravation(decision, finding) is not { } note)
                    continue;
                closures.Add(new HealthDecisionClosure(decision, HealthDecisionEnd.Aggravated, note));
                ended.Add(decision.Id);
                break;
            }
        }

        var active = open.Where(d => !ended.Contains(d.Id))
            .OrderBy(d => d.Scope == HealthIgnoreScope.Alert ? 0 : 1)
            .ThenBy(d => d.CreatedAt)
            .ToList();
        var covered = active.ToDictionary(d => d.Id, _ => new List<HealthFindingDto>());
        var kept = sections.Select(section => section with
        {
            Findings = section.Findings.Where(f =>
            {
                if (active.FirstOrDefault(d => Matches(d, f)) is not { } decision)
                    return true;
                covered[decision.Id].Add(f);
                return false;
            }).ToList()
        }).ToList();

        var ignored = active.OrderByDescending(d => d.CreatedAt).Select(d => new HealthIgnoredDto { Decision = d, Findings = covered[d.Id] }).ToList();
        return new HealthDecisionOutcome(kept, ignored, closures);
    }

    /// <summary>"critical", "warning", "information" (reason for lifting).</summary>
    public static string SeverityLabel(HealthSeverity severity) => severity switch
    {
        HealthSeverity.Critical => Messages.HealthDecision_Severity_Critical,
        HealthSeverity.Warning => Messages.HealthDecision_Severity_Warning,
        _ => Messages.HealthDecision_Severity_Info
    };

    /// <summary>Label of a reason (squares of the window, "Ignored" section, audit).</summary>
    public static string ReasonLabel(HealthIgnoreReason reason) => reason switch
    {
        HealthIgnoreReason.FalsePositive => Messages.HealthDecision_Reason_FalsePositive,
        HealthIgnoreReason.AcceptedRisk => Messages.HealthDecision_Reason_AcceptedRisk,
        HealthIgnoreReason.Planned => Messages.HealthDecision_Reason_Planned,
        HealthIgnoreReason.Resolved => Messages.HealthDecision_Reason_Resolved,
        _ => Messages.HealthDecision_Reason_NotApplicable
    };

    /// <summary>"until …", "until further notice", or "until the next check" for an alert marked "Set".</summary>
    public static string DecisionUntil(HealthDecisionDto decision)
    {
        ArgumentNullException.ThrowIfNull(decision);
        return decision.Reason == HealthIgnoreReason.Resolved ? Messages.HealthDecision_UntilNextCheck : Until(decision.ExpiresAt);
    }

    /// <summary>
    ///     Detail of a decision of the "Ignored" section without an alert in the last result: a risk accepted on DR capacity is not a Health
    ///     alert ("applies to DR capacity"), the others are "missing from the last result"; null if the alert is there.
    /// </summary>
    public static string? IgnoredNote(HealthDecisionDto decision, int findings)
    {
        ArgumentNullException.ThrowIfNull(decision);
        return findings > 0 ? null : decision.Check == PraView.Check ? Messages.HealthDecision_PraNote : Messages.HealthDecision_NotInLastResult;
    }

    /// <summary>"Alert ignored since 13/10/2026 23:07, by admin": what Health and the Ceph page say of an ongoing rule.</summary>
    public static string IgnoredSince(HealthDecisionDto decision)
    {
        ArgumentNullException.ThrowIfNull(decision);
        return string.Format(CultureInfo.CurrentCulture, Messages.HealthDecision_IgnoredSince, DisplayFormat.DateAt(decision.CreatedAt), decision.CreatedBy);
    }

    /// <summary>
    ///     Ceph page: "Ignored in wilco's Health since …: Ceph still reports it" (the alert stays active on the Ceph side), or "Ceph is not
    ///     reporting it at the moment" when Ceph says nothing of what the rule removes (<paramref name="reported" /> false).
    /// </summary>
    public static string IgnoredOnCeph(HealthDecisionDto decision, bool reported = true)
    {
        ArgumentNullException.ThrowIfNull(decision);
        return string.Format(CultureInfo.CurrentCulture, reported ? Messages.HealthDecision_IgnoredOnCeph : Messages.HealthDecision_IgnoredOnCephQuiet,
            DisplayFormat.DateAt(decision.CreatedAt), decision.CreatedBy);
    }

    /// <summary>Does Ceph still report what the rule removes from Health? <paramref name="codes" />: active Ceph checks (not muted); <paramref name="flags" />: flags set.</summary>
    public static bool CephReports(string check, IReadOnlyCollection<string> codes, int flags)
    {
        ArgumentNullException.ThrowIfNull(check);
        ArgumentNullException.ThrowIfNull(codes);
        if (check.StartsWith("ceph.", StringComparison.Ordinal))
            return codes.Any(c => "ceph." + c.ToLowerInvariant() == check);
        return check switch
        {
            "ceph-noout" or "ceph-noout-old" or "ceph-flags" => flags > 0,
            // ceph-status and wilco's own checks (osd, capacity, sites…): "nothing of the sort" only when Ceph reports nothing.
            _ => codes.Count > 0 || flags > 0
        };
    }

    /// <summary>
    ///     Ongoing rules that remove from Health a Ceph alert of this datacenter: "everywhere" (check type) or on this datacenter. The Ceph
    ///     page shows the state of Ceph itself: without this, it says "To watch" when Health is silent.
    /// </summary>
    public static IReadOnlyList<HealthDecisionDto> CephIgnored(IEnumerable<HealthDecisionDto> decisions, string datacenterId)
    {
        ArgumentNullException.ThrowIfNull(decisions);
        return decisions.Where(d => d.Active && IsCephCheck(d.Check) && (d.Scope == HealthIgnoreScope.Check || d.SectionId == datacenterId))
            .OrderByDescending(d => d.CreatedAt).ToList();
    }

    /// <summary>The Ceph check of this code ("OSD_DOWN") is removed from Health by one of these rules (<see cref="CephIgnored" />): the Ceph page does not count it among the active alerts.</summary>
    public static bool IsCephCheckIgnored(IEnumerable<HealthDecisionDto> rules, string code)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(code);
        var check = "ceph." + code.ToLowerInvariant();
        return rules.Any(r => string.Equals(r.Check, check, StringComparison.Ordinal));
    }

    private static bool IsCephCheck(string check) => check.StartsWith("ceph-", StringComparison.Ordinal) || check.StartsWith("ceph.", StringComparison.Ordinal);

    /// <summary>Health address that opens "Ignored" on the rule.</summary>
    public static string RuleLink(long decisionId) => $"/health?rule={decisionId.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>Number of days "until further notice" lasts before offering to review the rule.</summary>
    public const int ReviewAfterDays = 14;

    /// <summary>"18 days", "1 day", "less than a day": the age of a rule (an old rule hides a real problem for weeks).</summary>
    public static string Age(HealthDecisionDto decision, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(decision);
        var days = (int)Math.Max(0, (now - decision.CreatedAt).TotalDays);
        return days == 0 ? Messages.HealthDecision_AgeToday : Words.N(days, Messages.Words_Day, Messages.Words_Days);
    }

    /// <summary>"for 18 days".</summary>
    public static string AgeText(HealthDecisionDto decision, DateTimeOffset now) =>
        string.Format(CultureInfo.CurrentCulture, Messages.HealthDecision_Age, Age(decision, now));

    /// <summary>An "until further notice" rule that has lasted <see cref="ReviewAfterDays" /> days or more: the "Review" button is offered to it.</summary>
    public static bool NeedsReview(HealthDecisionDto decision, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(decision);
        return decision.ExpiresAt is null && now - decision.CreatedAt >= TimeSpan.FromDays(ReviewAfterDays);
    }

    /// <summary>"until 14/10/2026 18:00", "until further notice".</summary>
    public static string Until(DateTimeOffset? expiresAt) => expiresAt is { } at
        ? string.Format(CultureInfo.CurrentCulture, Messages.HealthDecision_Until, DisplayFormat.DateAt(at))
        : Messages.HealthDecision_UntilFurtherNotice;
}
