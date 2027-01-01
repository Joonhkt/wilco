using Entities.Models;
using Entities.Resources;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>Measurements of a connection check (pure core: no network, no clock).</summary>
public sealed record ConnectivityCheck
{
    /// <summary>At least one entry node answered.</summary>
    public bool Reachable { get; init; } = true;

    /// <summary>Why the active URL did not answer (unreachable only).</summary>
    public ProbeFailure Failure { get; init; }

    /// <summary>Consecutive failed checks (this one included).</summary>
    public int Failures { get; init; }

    /// <summary>Reason of the check failure.</summary>
    public string? Error { get; init; }

    /// <summary>Response time of the active URL, if it answered.</summary>
    public long? LatencyMs { get; init; }

    /// <summary>Checks looked at for losses (the configured window, or fewer at startup), this one included.</summary>
    public int RecentChecks { get; init; }

    /// <summary>Losses among <see cref="RecentChecks" />: isolated failures, excluding real outages (see <see cref="ConnectivityRules.Losses" />).</summary>
    public int RecentFailures { get; init; }

    /// <summary>A fallback URL is serving the requests.</summary>
    public bool FallbackInUse { get; init; }

    /// <summary>Entry nodes that did not answer (out of several).</summary>
    public int EntriesDown { get; init; }

    /// <summary>Cluster quorum (PVE), null if unknown or not applicable (PBS).</summary>
    public bool? Quorate { get; init; }

    /// <summary>Nodes online (PVE).</summary>
    public int NodesOnline { get; init; }

    /// <summary>Cluster nodes (PVE), 0 if unknown.</summary>
    public int NodesTotal { get; init; }

    /// <summary>How far ahead (positive) or behind the server clock is, in seconds; null if the Date header is missing.</summary>
    public int? ClockSkewSeconds { get; init; }

    /// <summary>Versions reported by the entry nodes that answered.</summary>
    public IReadOnlyList<string> Versions { get; init; } = [];

    /// <summary>PVE: the cluster status is refused to the token (403).</summary>
    public bool ClusterStatusRefused { get; init; }

    /// <summary>PBS: the datastore list is empty (token with no right on any datastore).</summary>
    public bool NoDatastoreVisible { get; init; }
}

/// <summary>Configured thresholds (Settings page) that color the badges.</summary>
/// <param name="SlowMs">Above this, the badge turns orange; 0: latency does not count.</param>
/// <param name="FailuresBeforeDown">Consecutive failures before red (before that: orange).</param>
/// <param name="LossFailures">Failures among the latest checks from which responses are called intermittent; 0: ignored.</param>
/// <param name="ClockSkewSeconds">Tolerated clock skew; 0: ignored.</param>
public sealed record ConnectivityThresholds(long SlowMs, int FailuresBeforeDown, int LossFailures = 0, int ClockSkewSeconds = 0);

/// <summary>Result of a check: the state and the problems, worst first.</summary>
public sealed record ConnectivityEvaluation(InfraState State, IReadOnlyList<ConnectivityIssueDto> Issues)
{
    /// <summary>Detail of all the problems, null if all is well.</summary>
    public string? Reason => Issues.Count == 0 ? null : string.Join(Words.Semicolon, Issues.Select(i => i.Detail ?? i.Text));
}

/// <summary>Badge of an infrastructure family (Proxmox VE, PBS): counter, color, infrastructures sorted problems first.</summary>
/// <param name="Kind">Family.</param>
/// <param name="Reachable">Infrastructures that answer (green or orange, unless a failure is ongoing).</param>
/// <param name="State">Worst state of the family (color of the badge).</param>
/// <param name="Items">Infrastructures, problems first (red, orange, grey, green), the worst at the top.</param>
public sealed record ConnectivityFamily(EndpointKind Kind, int Reachable, InfraState State, IReadOnlyList<InfraStatusDto> Items)
{
    public int Total => Items.Count;

    /// <summary>Infrastructure named in the badge (the worst), null if none has a problem.</summary>
    public InfraStatusDto? Headline => Items.FirstOrDefault(ConnectivityRules.HasProblem);

    /// <summary>Other infrastructures with a problem ("+1").</summary>
    public int OtherProblems => Math.Max(0, Items.Count(ConnectivityRules.HasProblem) - 1);
}

/// <summary>
///     Pure core of the header connection badges: state and problems of an infrastructure from its latest check and the configured
///     thresholds, losses over the latest checks, clock skew, rolling average of the ping; grouping by family
///     ("2/3" counter, worst problem first, screen reader announcement).
/// </summary>
public static class ConnectivityRules
{
    /// <summary>
    ///     Red: token or certificate refused (immediately), unreachable or invalid response for
    ///     <see cref="ConnectivityThresholds.FailuresBeforeDown" /> checks. Orange: a failure not yet repeated enough, quorum lost,
    ///     a node offline, a fallback URL in use, a silent entry node, intermittent responses, latency above the
    ///     threshold, a skewed clock, incomplete token rights, different versions between entry nodes. Green otherwise.
    /// </summary>
    public static ConnectivityEvaluation Evaluate(ConnectivityCheck check, ConnectivityThresholds thresholds)
    {
        var issues = check.Reachable ? Degradations(check, thresholds) : [Failure(check, thresholds)];
        var ordered = issues.OrderByDescending(i => i.Severity == InfraState.Down).ThenBy(i => i.Kind).ToList();
        var state = ordered.Count == 0 ? InfraState.Up : ordered.Any(i => i.Severity == InfraState.Down) ? InfraState.Down : InfraState.Degraded;
        return new ConnectivityEvaluation(state, ordered);
    }

    private static ConnectivityIssueDto Failure(ConnectivityCheck check, ConnectivityThresholds thresholds)
    {
        var error = check.Error ?? Messages.Connectivity_NoAnswer;
        switch (check.Failure)
        {
            case ProbeFailure.Token:
                return Issue(ConnectivityIssueKind.TokenRefused, InfraState.Down, Messages.Connectivity_Short_TokenRefused,
                    F(Messages.Connectivity_TokenRefused, error));
            case ProbeFailure.Certificate:
                return Issue(ConnectivityIssueKind.CertificateRefused, InfraState.Down, Messages.Connectivity_Short_CertificateRefused,
                    F(Messages.Connectivity_CertificateRefused, error));
        }

        if (check.Failures < Math.Max(1, thresholds.FailuresBeforeDown))
        {
            return Issue(ConnectivityIssueKind.FailedOnce, InfraState.Degraded, Messages.Connectivity_Short_FailedOnce,
                F(Messages.Connectivity_FailedOnce, check.Failures, error));
        }

        return check.Failure switch
        {
            ProbeFailure.BadAnswer => Issue(ConnectivityIssueKind.BadAnswer, InfraState.Down, Messages.Connectivity_Short_BadAnswer,
                F(Messages.Connectivity_BadAnswer, check.Failures, error)),
            ProbeFailure.Module => Issue(ConnectivityIssueKind.ModuleUnreachable, InfraState.Down, Messages.Connectivity_Short_ModuleUnreachable,
                F(Messages.Connectivity_ModuleUnreachable, check.Failures, error)),
            _ => Issue(ConnectivityIssueKind.Unreachable, InfraState.Down, Messages.Connectivity_Short_Unreachable, F(Messages.Connectivity_Down, check.Failures, error))
        };
    }

    private static List<ConnectivityIssueDto> Degradations(ConnectivityCheck check, ConnectivityThresholds thresholds)
    {
        var issues = new List<ConnectivityIssueDto>();
        if (check.Quorate == false)
            issues.Add(Issue(ConnectivityIssueKind.QuorumLost, InfraState.Degraded, Messages.Connectivity_Short_QuorumLost, Messages.Connectivity_NoQuorum));
        if (check.NodesTotal > 0 && check.NodesOnline < check.NodesTotal)
        {
            var offline = check.NodesTotal - check.NodesOnline;
            issues.Add(Issue(ConnectivityIssueKind.NodesOffline, InfraState.Degraded, F(Messages.Connectivity_Short_NodesOffline, offline),
                F(Messages.Connectivity_NodesOffline, offline, check.NodesTotal)));
        }

        if (check.FallbackInUse)
            issues.Add(Issue(ConnectivityIssueKind.Fallback, InfraState.Degraded, Messages.Connectivity_Short_Fallback, Messages.Connectivity_Fallback));
        else if (check.EntriesDown > 0)
        {
            issues.Add(Issue(ConnectivityIssueKind.EntriesDown, InfraState.Degraded, F(Messages.Connectivity_Short_EntriesDown, check.EntriesDown),
                F(Messages.Connectivity_EntriesDown, check.EntriesDown)));
        }

        if (thresholds.LossFailures > 0 && check.RecentFailures >= thresholds.LossFailures)
        {
            issues.Add(Issue(ConnectivityIssueKind.Intermittent, InfraState.Degraded,
                F(Messages.Connectivity_Short_Intermittent, check.RecentFailures, check.RecentChecks),
                F(Messages.Connectivity_Intermittent, check.RecentFailures, check.RecentChecks)));
        }

        if (thresholds.SlowMs > 0 && check.LatencyMs > thresholds.SlowMs)
        {
            issues.Add(Issue(ConnectivityIssueKind.Slow, InfraState.Degraded, F(Messages.Connectivity_Short_Slow, check.LatencyMs),
                F(Messages.Connectivity_Slow, check.LatencyMs, thresholds.SlowMs)));
        }

        if (thresholds.ClockSkewSeconds > 0 && check.ClockSkewSeconds is { } skew && Math.Abs(skew) > thresholds.ClockSkewSeconds)
        {
            issues.Add(Issue(ConnectivityIssueKind.ClockSkew, InfraState.Degraded, F(Messages.Connectivity_Short_ClockSkew, Math.Abs(skew)),
                F(skew > 0 ? Messages.Connectivity_ClockAhead : Messages.Connectivity_ClockBehind, Math.Abs(skew), thresholds.ClockSkewSeconds)));
        }

        if (check.ClusterStatusRefused || check.NoDatastoreVisible)
        {
            issues.Add(Issue(ConnectivityIssueKind.RightsIncomplete, InfraState.Degraded, Messages.Connectivity_Short_RightsIncomplete,
                check.ClusterStatusRefused ? Messages.Connectivity_ClusterStatusRefused : Messages.Connectivity_NoDatastore));
        }

        var versions = check.Versions.Where(v => !string.IsNullOrWhiteSpace(v)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        if (versions.Count > 1)
        {
            issues.Add(Issue(ConnectivityIssueKind.VersionMismatch, InfraState.Degraded, Messages.Connectivity_Short_VersionMismatch,
                F(Messages.Connectivity_VersionMismatch, string.Join(", ", versions))));
        }

        return issues;
    }

    /// <summary>
    ///     Outcomes of the previous checks followed by this one's (true: answered), kept over the last <paramref name="window" />: the
    ///     loss window.
    /// </summary>
    public static IReadOnlyList<bool> Remember(IReadOnlyList<bool> outcomes, bool answered, int window) =>
        [.. outcomes.Append(answered).TakeLast(Math.Max(1, window))];

    /// <summary>
    ///     Losses of the window: isolated failures, those of failure runs shorter than <paramref name="failuresBeforeDown" /> (which did not
    ///     turn the badge red). A real outage, red while it lasts, counts for none: once back, the infrastructure turns green again.
    ///     A failure run still ongoing does not count either (it is already the ongoing failure).
    /// </summary>
    public static int Losses(IReadOnlyList<bool> outcomes, int failuresBeforeDown)
    {
        var losses = 0;
        var run = 0;
        foreach (var answered in outcomes)
        {
            if (!answered)
            {
                run++;
                continue;
            }

            if (run < Math.Max(1, failuresBeforeDown))
                losses += run;
            run = 0;
        }

        return losses;
    }

    /// <summary>
    ///     How far ahead (positive) or behind the server clock is, in whole seconds, from the Date header of its response (to the second)
    ///     and the application time on reception; null without the header.
    /// </summary>
    public static int? ClockSkew(DateTimeOffset? serverDate, DateTimeOffset receivedAt) =>
        serverDate is { } date ? (int)Math.Round((date - receivedAt).TotalSeconds, MidpointRounding.AwayFromZero) : null;

    /// <summary>
    ///     Pings kept for the maximum over a long period (24 h): only one per minute, the highest, and nothing older than
    ///     <paramref name="window" />; at most one measurement per minute of the period, whatever the frequency of the checks.
    /// </summary>
    public static IReadOnlyList<(DateTimeOffset At, long Ms)> RememberPeak(IEnumerable<(DateTimeOffset At, long Ms)> peaks, DateTimeOffset now, long? ms,
        TimeSpan window)
    {
        ArgumentNullException.ThrowIfNull(peaks);
        var kept = peaks.Where(p => p.At > now - window).ToList();
        if (ms is not { } value)
            return kept;
        var minute = new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, now.Minute, 0, now.Offset);
        var index = kept.FindIndex(p => p.At == minute);
        if (index >= 0)
            kept[index] = (minute, Math.Max(kept[index].Ms, value));
        else
            kept.Add((minute, value));
        return kept;
    }

    /// <summary>Highest ping of the kept measurements; null if there is none.</summary>
    public static long? Peak(IEnumerable<(DateTimeOffset At, long Ms)> peaks)
    {
        ArgumentNullException.ThrowIfNull(peaks);
        var all = peaks.Select(p => p.Ms).ToList();
        return all.Count == 0 ? null : all.Max();
    }

    /// <summary>
    ///     Color of the "nodes online" badge of the connection list: green when all answer, orange when some are
    ///     offline, red when none answers; unknown when no node was read.
    /// </summary>
    public static InfraState NodesState(int online, int total) => total <= 0 ? InfraState.Unknown
        : online >= total ? InfraState.Up
        : online <= 0 ? InfraState.Down
        : InfraState.Degraded;

    /// <summary>Rounded average of the measurements taken since <paramref name="since" />; null if there is none.</summary>
    public static long? Average(IEnumerable<(DateTimeOffset At, long Ms)> samples, DateTimeOffset since)
    {
        var recent = samples.Where(s => s.At >= since).Select(s => s.Ms).ToList();
        return recent.Count == 0 ? null : (long)Math.Round(recent.Average(), MidpointRounding.AwayFromZero);
    }

    /// <summary>Worst state of a group (color of a family badge): unreachable, then degraded, then unknown, then reachable.</summary>
    public static InfraState Worst(IEnumerable<InfraState> states)
    {
        var all = states.ToList();
        if (all.Contains(InfraState.Down))
            return InfraState.Down;
        if (all.Contains(InfraState.Degraded))
            return InfraState.Degraded;
        return all.Count == 0 || all.Contains(InfraState.Unknown) ? InfraState.Unknown : InfraState.Up;
    }

    /// <summary>Red or orange.</summary>
    public static bool HasProblem(InfraStatusDto status) => status.State is InfraState.Down or InfraState.Degraded;

    /// <summary>The infrastructure answers: green, or orange without an ongoing failure (an isolated failure does not count as reachable).</summary>
    public static bool IsReachable(InfraStatusDto status) =>
        status.State == InfraState.Up || (status.State == InfraState.Degraded && status.Issues.All(i => i.Kind != ConnectivityIssueKind.FailedOnce));

    /// <summary>
    ///     One badge per family present (Proxmox VE, then PBS; none for a family without infrastructure): reachable out of total,
    ///     worst state, infrastructures sorted red, orange, grey, green, then by severity of the first problem, then by name.
    /// </summary>
    public static IReadOnlyList<ConnectivityFamily> Families(IEnumerable<InfraStatusDto> statuses) =>
        statuses.GroupBy(s => s.Kind).OrderBy(g => g.Key).Select(g =>
        {
            var items = g.OrderBy(s => Rank(s.State))
                .ThenBy(s => s.Issues.Count == 0 ? int.MaxValue : (int)s.Issues[0].Kind)
                .ThenBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
            return new ConnectivityFamily(g.Key, items.Count(IsReachable), Worst(items.Select(s => s.State)), items);
        }).ToList();

    /// <summary>Name and main problem of an infrastructure: "Datacenter A unreachable", "Paris slow: 1450 ms".</summary>
    public static string ProblemText(InfraStatusDto status) =>
        F(Messages.Connectivity_Headline, status.Name, status.Issues.Count > 0 ? status.Issues[0].Text : Label(status.State));

    /// <summary>
    ///     Bootstrap Icons glyph of the small badge placed in the corner of a badge icon: the cause of a problem, the color (red,
    ///     orange) giving its severity. Cross: no more response; key: token (refused or incomplete rights); shield: certificate refused;
    ///     "!": invalid response, quorum lost; dash: nodes offline or silent entry nodes; and a specific glyph for slowness, losses,
    ///     the fallback URL, the clock and the versions.
    /// </summary>
    public static string IssueGlyph(ConnectivityIssueKind kind) => kind switch
    {
        ConnectivityIssueKind.TokenRefused or ConnectivityIssueKind.RightsIncomplete => "bi-key-fill",
        ConnectivityIssueKind.CertificateRefused => "bi-shield-fill-x",
        ConnectivityIssueKind.Unreachable or ConnectivityIssueKind.ModuleUnreachable or ConnectivityIssueKind.FailedOnce => "bi-x-lg",
        ConnectivityIssueKind.BadAnswer or ConnectivityIssueKind.QuorumLost => "bi-exclamation-lg",
        ConnectivityIssueKind.NodesOffline or ConnectivityIssueKind.EntriesDown => "bi-dash-lg",
        ConnectivityIssueKind.Fallback => "bi-signpost-split-fill",
        ConnectivityIssueKind.Intermittent => "bi-reception-2",
        ConnectivityIssueKind.Slow => "bi-speedometer",
        ConnectivityIssueKind.ClockSkew => "bi-clock-fill",
        ConnectivityIssueKind.VersionMismatch => "bi-layers-fill",
        _ => "bi-exclamation-lg"
    };

    /// <summary>
    ///     Badge glyph of an infrastructure: that of its worst problem; null if it has none (green, or not yet checked), the icon
    ///     then stays without a badge.
    /// </summary>
    public static string? StatusGlyph(InfraStatusDto status)
    {
        if (!HasProblem(status))
            return null;
        if (status.Issues.Count > 0)
            return IssueGlyph(status.Issues[0].Kind);
        return status.State == InfraState.Down ? "bi-x-lg" : "bi-exclamation-lg";
    }

    /// <summary>
    ///     Badge of a Lab account with no right on the infrastructure: only the state (reachable or not) under the name "Lab", without
    ///     infrastructure name, ping, nodes, quorum, version, clock or problems.
    /// </summary>
    public static InfraStatusDto StateOnly(InfraStatusDto status) => new()
    {
        Id = status.Id, Name = Messages.FunctionGroup_Labo, Kind = status.Kind, State = status.State, CheckedAt = status.CheckedAt, StateOnly = true
    };

    /// <summary>
    ///     Outside the infrastructure team: the state and the short text of the problems (no URL, no detail, which may quote an internal address).
    ///     <paramref name="partial" />: seen through a pool or a VM only, the number of nodes but neither their names, the cluster nor its version.
    /// </summary>
    public static InfraStatusDto Reduced(InfraStatusDto status, bool partial)
    {
        ArgumentNullException.ThrowIfNull(status);
        var reduced = status with { ActiveUrl = null, Entries = [], Link = null, Reason = null, Issues = [.. status.Issues.Select(i => i with { Detail = null })] };
        return partial ? reduced with { ClusterName = null, Version = null, NodesOffline = [] } : reduced;
    }

    /// <summary>
    ///     Lab account: its only rights are those of the Lab (use, extensions). Only such an account sees the state of the lab datacenter
    ///     without the Infrastructure right; a support or consultant account, which also has the Lab, has no infrastructure badge.
    /// </summary>
    public static bool IsLaboAccount(IEnumerable<string> capabilities)
    {
        ArgumentNullException.ThrowIfNull(capabilities);
        var all = capabilities.ToList();
        return all.Count > 0 && all.All(c => c is Constants.Capabilities.LaboUse or Constants.Capabilities.LaboExtensions);
    }

    /// <summary>Name of a family: "Proxmox VE", "PBS".</summary>
    public static string FamilyLabel(EndpointKind kind) => kind == EndpointKind.Pbs ? Messages.Connectivity_Family_Pbs : Messages.Connectivity_Family_Pve;

    /// <summary>
    ///     Sentence of a family, label of its badge button: "Proxmox VE: 2 of 3 reachable, Datacenter A unreachable, 1 other
    ///     problem(s)". <paramref name="stable" />: the state of the worst infrastructure instead of its problem ("Paris degraded" rather than
    ///     "Paris slow: 1450 ms"), for an announcement that does not change at every ping.
    /// </summary>
    public static string Describe(ConnectivityFamily family, bool stable = false)
    {
        var parts = new List<string> { F(Messages.Connectivity_Announce_Family, FamilyLabel(family.Kind), family.Reachable, family.Total) };
        if (family.Headline is { } worst)
            parts.Add(stable ? F(Messages.Connectivity_Headline, worst.Name, Label(worst.State)) : ProblemText(worst));
        if (family.OtherProblems > 0)
            parts.Add(F(Messages.Connectivity_Announce_Others, family.OtherProblems));
        return string.Join(", ", parts);
    }

    /// <summary>Announcement of all the families (role=status area, read on every change): one stable sentence per family.</summary>
    public static string Announcement(IEnumerable<ConnectivityFamily> families) => string.Join(". ", families.Select(f => Describe(f, stable: true)));

    /// <summary>
    ///     A change to push to the browsers: another state, or other problems (not their figure: a slow ping going from 1200 to
    ///     1300 ms pushes nothing, the periodic refresh will show it).
    /// </summary>
    public static bool SignalChanged(InfraStatusDto? previous, InfraStatusDto current) =>
        previous is null || previous.State != current.State || !previous.Issues.Select(i => i.Kind).SequenceEqual(current.Issues.Select(i => i.Kind));

    /// <summary>Label of a state (tooltip, screen reader).</summary>
    public static string Label(InfraState state) => state switch
    {
        InfraState.Up => Messages.Connectivity_State_Up,
        InfraState.Degraded => Messages.Connectivity_State_Degraded,
        InfraState.Down => Messages.Connectivity_State_Down,
        _ => Messages.Connectivity_State_Unknown
    };

    private static int Rank(InfraState state) => state switch
    {
        InfraState.Down => 0,
        InfraState.Degraded => 1,
        InfraState.Unknown => 2,
        _ => 3
    };

    /// <summary>
    ///     Short name of an entry node for its card: node name when the address is a known IP of the cluster (<paramref name="nodeByIp" />),
    ///     otherwise the part of the DNS name before the first dot, otherwise the host as is (unknown IP, name without a dot); the full URL stays in the tooltip.
    /// </summary>
    public static string EntryShortName(string url, IReadOnlyDictionary<string, string>? nodeByIp = null)
    {
        var host = Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host : url.Trim();
        if (host.StartsWith('[') && host.EndsWith(']'))
            host = host[1..^1];
        if (nodeByIp is not null && nodeByIp.TryGetValue(host, out var node) && node.Length > 0)
            return node;
        if (System.Net.IPAddress.TryParse(host, out _))
            return host;
        var dot = host.IndexOf('.', StringComparison.Ordinal);
        return dot > 0 ? host[..dot] : host;
    }

    /// <summary>
    ///     Color of the ping badge of an entry card: red without a response, orange above the configured "slow ping" threshold, green otherwise
    ///     (threshold 0: latency does not count).
    /// </summary>
    public static InfraState EntryLatencyState(EntryPingDto entry, long slowMs) =>
        entry.Error is not null || entry.LatencyMs is null ? InfraState.Down
        : slowMs > 0 && entry.LatencyMs > slowMs ? InfraState.Degraded
        : InfraState.Up;

    /// <summary>The entry nodes do not all report the same version: each card then carries its own.</summary>
    public static bool EntryVersionsDiffer(IEnumerable<EntryPingDto> entries) =>
        entries.Select(e => e.Version).Where(v => v is not null).Distinct(StringComparer.Ordinal).Count() > 1;

    private static ConnectivityIssueDto Issue(ConnectivityIssueKind kind, InfraState severity, string text, string detail) =>
        new() { Kind = kind, Severity = severity, Text = text, Detail = detail };
}
