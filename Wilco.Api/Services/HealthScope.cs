using Entities.Models;

namespace Wilco.Api.Services;

/// <summary>
///     Restricted Health caller (Permissions page: some datacenters only, or not the PBS): the blocks they see and their address
///     (they always see that they themselves requested a check). A caller who sees everything has no <see cref="HealthViewer" />.
///     <paramref name="SeesWall" />: name of a wall they see (restricted account); null: all.
/// </summary>
internal sealed record HealthViewer(IReadOnlySet<string> Visible, string? Email, Func<string, bool>? SeesWall = null)
{
    public bool Sees(string targetId) => Visible.Contains(targetId);
}

/// <summary>
///     Health runs reduced to the scope of a restricted caller (pure core): out-of-scope blocks removed, runs that only
///     targeted those hidden, counters (blocks, items by severity, impossible blocks) recomputed on their blocks only, requester
///     hidden if the run touched something else than their scope (unless it is them).
/// </summary>
internal static class HealthScope
{
    /// <summary>
    ///     Finished run (history, last complete one) seen by <paramref name="viewer" />; null if it only targeted blocks they
    ///     do not see. <paramref name="sections" />: the blocks produced by this run (counters recomputed).
    /// </summary>
    public static HealthRunDto? Finished(HealthRunDto run, IReadOnlyList<HealthSectionDto> sections, HealthViewer viewer)
    {
        var ids = run.Targets?.Select(t => t.Id).ToList() ?? sections.Select(s => s.Id).ToList();
        if (run.Targets is not null && !ids.Any(viewer.Sees))
            return null;

        var mine = sections.Where(s => viewer.Sees(s.Id)).Select(s => Shown(s, viewer)).ToList();
        return run with
        {
            RequestedBy = Requester(run.RequestedBy, ids, viewer),
            Targets = run.Targets?.Where(t => viewer.Sees(t.Id)).ToList(),
            Total = mine.Count,
            Done = mine.Count,
            Critical = mine.Sum(s => s.Critical),
            Warnings = mine.Sum(s => s.Warnings),
            Infos = mine.Sum(s => s.Infos),
            Errors = mine.Count(s => s.Error is not null)
        };
    }

    /// <summary>
    ///     History seen by <paramref name="viewer" />: each run reduced (<see cref="Finished" />); a complete run of which they
    ///     see no whole block (account restricted to VMs, "nor history") is removed, instead of a row at zero.
    /// </summary>
    public static IReadOnlyList<HealthRunDto> History(IEnumerable<(HealthRunDto Run, IReadOnlyList<HealthSectionDto> Sections)> runs, HealthViewer viewer) =>
        [.. runs.Where(r => r.Run.Targets is not null || r.Sections.Any(s => viewer.Sees(s.Id))).Select(r => Finished(r.Run, r.Sections, viewer)).OfType<HealthRunDto>()];

    /// <summary>
    ///     Run in progress seen by <paramref name="viewer" />: progress counted on their blocks (<paramref name="targetIds" /> targeted,
    ///     <paramref name="doneIds" /> already checked); null if it touches none of their blocks.
    /// </summary>
    public static HealthRunDto? Running(HealthRunDto run, IReadOnlyCollection<string> targetIds, IReadOnlyCollection<string> doneIds, HealthViewer viewer)
    {
        var total = targetIds.Count(viewer.Sees);
        if (total == 0)
            return null;
        return run with
        {
            RequestedBy = Requester(run.RequestedBy, targetIds, viewer),
            Targets = run.Targets?.Where(t => viewer.Sees(t.Id)).ToList(),
            Total = total,
            Done = Math.Min(total, doneIds.Count(viewer.Sees)),
            Critical = 0,
            Warnings = 0,
            Infos = 0,
            Errors = 0
        };
    }

    /// <summary>
    ///     State seen by <paramref name="viewer" />: run in progress and last complete one reduced, last end = that of the most recent of
    ///     their blocks (the page uses it to know that a new result concerns them).
    /// </summary>
    public static HealthStatusDto Status(HealthStatusDto status, HealthViewer viewer, IReadOnlyCollection<string> currentTargets,
        IReadOnlyCollection<string> currentDone, IReadOnlyList<HealthSectionDto> lastFullSections, IEnumerable<HealthSectionDto> sections) => status with
    {
        Current = status.Current is { } current ? Running(current, currentTargets, currentDone, viewer) : null,
        LastFull = status.LastFull is { } last ? Finished(last, lastFullSections, viewer) : null,
        LastFinishedAt = sections.Where(s => viewer.Sees(s.Id)).Select(s => (DateTimeOffset?)s.FinishedAt).Max()
    };

    /// <summary>
    ///     Progress pushed by SignalR to restricted readers: only "something changed" (and the next deadline, common),
    ///     without block, requester or counter; each page then reads its state again (<c>GET /api/health/status</c>), filtered for it.
    /// </summary>
    public static HealthStatusDto Signal(HealthStatusDto status) =>
        new() { Scoped = true, NextRunAt = status.NextRunAt, IntervalHours = status.IntervalHours, Revision = status.Revision };

    /// <summary>
    ///     Block as <paramref name="viewer" /> sees it: without the items that name a wall they do not see (<see cref="HealthWallScope.Shows" />);
    ///     its counters (computed on the items) forget them too.
    /// </summary>
    public static HealthSectionDto Shown(HealthSectionDto section, HealthViewer viewer) =>
        viewer.SeesWall is not { } seesWall || section.Findings.All(f => HealthWallScope.Shows(f, seesWall))
            ? section
            : section with { Findings = [.. section.Findings.Where(f => HealthWallScope.Shows(f, seesWall))] };

    /// <summary>The requester stays visible to themselves, or if the run only touched blocks in scope.</summary>
    private static string? Requester(string? requestedBy, IReadOnlyCollection<string> runTargetIds, HealthViewer viewer)
    {
        if (requestedBy is null)
            return null;
        if (viewer.Email is { } email && string.Equals(email, requestedBy, StringComparison.OrdinalIgnoreCase))
            return requestedBy;
        return runTargetIds.Count > 0 && runTargetIds.All(viewer.Sees) ? requestedBy : null;
    }
}
