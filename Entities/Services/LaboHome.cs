using Entities.Constants;
using Entities.Models;

namespace Entities.Services;

/// <summary>Look of an environment on its card (state badge of "My environments").</summary>
public enum LaboLook
{
    Running,

    /// <summary>Only some of the VMs running.</summary>
    Partial,
    Stopped,
    Creating,
    Failed,
    Expired,
    Deleting
}

/// <summary>Action of an environment card: the big button, or an icon button next to it.</summary>
public enum LaboCardAction
{
    Start,
    Shutdown,
    Extend,

    /// <summary>Link to the extension request to the administrators (environment page), once self-service is used up.</summary>
    RequestExtension
}

/// <summary>Actions of a card: the main one (big button, null if there is none) and the secondary ones (icon buttons), in order.</summary>
public sealed record LaboCardActions(LaboCardAction? Primary, IReadOnlyList<LaboCardAction> Secondary);

/// <summary>Filter of the table of the pool VMs.</summary>
public enum LaboPoolFilter
{
    All,
    Mine,
    Others,
    Shared
}

/// <summary>Counters of the pool filters: all the VMs, mine, those of others, the shared VMs set up by the infra.</summary>
public sealed record LaboPoolCounts(int All, int Mine, int Shared, int Others);

/// <summary>Segment of the progress bar of a creation: a step of the job.</summary>
public enum LaboStepLook
{
    Done,
    Running,
    Failed,
    Pending
}

/// <summary>
///     Progress of a lab job: finished steps out of the total, current (or upcoming) step, one segment per step; <see cref="Since" />: start
///     of the current step, otherwise of the job (a 3 min return to a snapshot does not stay on "0 / 1" with no sign of life).
/// </summary>
public sealed record LaboJobProgress(int Done, int Total, string? Current, IReadOnlyList<LaboStepLook> Segments, DateTimeOffset? Since = null);

/// <summary>Node chosen by the capacity safeguard and number of VMs that would go there.</summary>
public sealed record LaboPlacementGroup(string Node, int Count);

/// <summary>Effect of a creation on the quota of the person: environments and RAM, before and after, against the maximum.</summary>
public sealed record LaboQuotaProjection(int EnvironmentsBefore, int EnvironmentsAfter, int MaxEnvironments, long MemoryBeforeMb, long MemoryAfterMb, long MaxMemoryMb)
{
    public bool EnvironmentsOver => EnvironmentsAfter > MaxEnvironments;
    public bool MemoryOver => MemoryAfterMb > MaxMemoryMb;

    /// <summary>Share of the maximum before and after (0 to 1, bounded; a zero maximum counts as full).</summary>
    public double EnvironmentsBeforeFraction => Fraction(EnvironmentsBefore, MaxEnvironments);

    public double EnvironmentsAfterFraction => Fraction(EnvironmentsAfter, MaxEnvironments);
    public double MemoryBeforeFraction => Fraction(MemoryBeforeMb, MaxMemoryMb);
    public double MemoryAfterFraction => Fraction(MemoryAfterMb, MaxMemoryMb);

    private static double Fraction(double value, double max) => max <= 0 ? 1 : Math.Clamp(value / max, 0, 1);
}

/// <summary>
///     Lab home ("My environments") and "New environment": look and actions of a card, pool filters, progress
///     of a creation, effect of a creation on the quota (pure core, tested).
/// </summary>
public static class LaboHome
{
    public static LaboLook Look(LaboEnvironmentDto env)
    {
        ArgumentNullException.ThrowIfNull(env);
        var running = env.Vms.Count(v => v.Status == GuestStatuses.Running);
        return env.State switch
        {
            LaboState.Creating => LaboLook.Creating,
            LaboState.Failed => LaboLook.Failed,
            LaboState.Expired => LaboLook.Expired,
            LaboState.Deleting => LaboLook.Deleting,
            _ when env.Vms.Count > 0 && running == env.Vms.Count => LaboLook.Running,
            _ when running == 0 => LaboLook.Stopped,
            _ => LaboLook.Partial
        };
    }

    /// <summary>
    ///     Actions of a card. Ready: "Start" as soon as a VM is powered off; all running, "Extend" first when the expiry
    ///     approaches ("Stop" becomes an icon), otherwise "Stop"; "Roll back to the clean state…" in the "…" menu. Expired: "Extend"
    ///     alone. Once self-service is used up (<paramref name="canExtend" /> false), the extension becomes the request to the administrators, absent
    ///     while a request is pending. Creation, failure, deletion: no action on the card (the page carries them).
    /// </summary>
    public static LaboCardActions Actions(LaboEnvironmentDto env, bool expiresSoon, bool canExtend)
    {
        ArgumentNullException.ThrowIfNull(env);
        var pending = env.LastRequest is { State: LaboExtensionState.Pending };
        LaboCardAction? extend = canExtend ? LaboCardAction.Extend : pending ? null : LaboCardAction.RequestExtension;
        switch (env.State)
        {
            case LaboState.Expired:
                return new LaboCardActions(extend, []);
            case LaboState.Ready:
                break;
            default:
                return new LaboCardActions(null, []);
        }

        var secondary = new List<LaboCardAction>();
        LaboCardAction primary;
        if (env.Vms.Count == 0 || env.Vms.Any(v => v.Status != GuestStatuses.Running))
        {
            primary = LaboCardAction.Start;
            if (expiresSoon && extend is { } soon)
                secondary.Add(soon);
        }
        else if (expiresSoon && extend is { } first)
        {
            primary = first;
            secondary.Add(LaboCardAction.Shutdown);
        }
        else
        {
            primary = LaboCardAction.Shutdown;
        }

        return new LaboCardActions(primary, secondary);
    }

    public static LaboPoolCounts Count(IReadOnlyCollection<LaboPoolVmDto> vms)
    {
        ArgumentNullException.ThrowIfNull(vms);
        return new LaboPoolCounts(vms.Count, vms.Count(v => v.Mine), vms.Count(v => v.Shared), vms.Count(v => v is { Mine: false, Shared: false }));
    }

    public static IReadOnlyList<LaboPoolVmDto> Filter(IEnumerable<LaboPoolVmDto> vms, LaboPoolFilter filter) =>
    [
        .. vms.Where(v => filter switch
        {
            LaboPoolFilter.Mine => v.Mine,
            LaboPoolFilter.Others => v is { Mine: false, Shared: false },
            LaboPoolFilter.Shared => v.Shared,
            _ => true
        })
    ];

    /// <summary>Progress of a job: finished steps (including failed or skipped), current step, otherwise the next upcoming one.</summary>
    public static LaboJobProgress Progress(JobDto job)
    {
        ArgumentNullException.ThrowIfNull(job);
        var segments = job.CountedSteps().Select(s => s.State switch
        {
            JobState.Running or JobState.Waiting => LaboStepLook.Running,
            JobState.Error or JobState.Interrupted => LaboStepLook.Failed,
            JobState.Ok or JobState.Warning or JobState.Skipped or JobState.Cancelled => LaboStepLook.Done,
            _ => LaboStepLook.Pending
        }).ToList();
        var current = job.Steps.FirstOrDefault(s => s.State is JobState.Running or JobState.Waiting)
                      ?? job.Steps.FirstOrDefault(s => s.State == JobState.Pending);
        return new LaboJobProgress(job.Done, job.StepTotal, current?.Label, segments, current?.StartedAt ?? job.StartedAt);
    }

    /// <summary>
    ///     Sidebar entry lit on the page of an environment: "My environments" for one's own, "All
    ///     environments" for that of another person when the entry is offered (lab administration), otherwise none (null).
    /// </summary>
    public static string? EnvironmentNavHref(bool mine, bool seesAll) => mine ? "/lab" : seesAll ? "/lab/all" : null;

    /// <summary>Placement of the safeguard grouped by node, in order of appearance ("2 VM on pve-lyon-01").</summary>
    public static IReadOnlyList<LaboPlacementGroup> Placement(IEnumerable<string> placement) =>
    [
        .. placement.Where(n => !string.IsNullOrEmpty(n))
            .GroupBy(n => n, StringComparer.Ordinal)
            .Select(g => new LaboPlacementGroup(g.Key, g.Count()))
    ];

    /// <summary>Effect on the quota of a creation of <paramref name="addedMb" /> MB of RAM (one more environment).</summary>
    public static LaboQuotaProjection Project(LaboQuotaDto quota, int usedEnvironments, long usedMemoryMb, long addedMb)
    {
        ArgumentNullException.ThrowIfNull(quota);
        return new LaboQuotaProjection(usedEnvironments, usedEnvironments + 1, quota.MaxEnvironments, usedMemoryMb, usedMemoryMb + Math.Max(0, addedMb),
            quota.MaxMemoryMb);
    }

    /// <summary>RAM still free in the quota, in MB (never negative).</summary>
    public static long RemainingMemoryMb(LaboQuotaDto quota, long usedMemoryMb)
    {
        ArgumentNullException.ThrowIfNull(quota);
        return Math.Max(0, quota.MaxMemoryMb - usedMemoryMb);
    }

    /// <summary>A model (or a template) of <paramref name="memoryMb" /> MB fits in the RAM left in the quota.</summary>
    public static bool Fits(LaboQuotaDto quota, long usedMemoryMb, long memoryMb) => memoryMb <= RemainingMemoryMb(quota, usedMemoryMb);

    /// <summary>
    ///     Size checked by default: M if it fits in the quota AND under the RAM caps (<paramref name="fitsCluster" />), otherwise the
    ///     biggest that fits, otherwise M.
    /// </summary>
    public static LaboSize DefaultSize(IEnumerable<LaboSizeDto> sizes, LaboQuotaDto quota, long usedMemoryMb, Func<long, bool> fitsCluster)
    {
        ArgumentNullException.ThrowIfNull(sizes);
        ArgumentNullException.ThrowIfNull(fitsCluster);
        var fits = sizes.OrderBy(z => z.MemoryMb).Where(z => Fits(quota, usedMemoryMb, z.MemoryMb) && fitsCluster(z.MemoryMb)).ToList();
        return fits.Any(z => z.Size == LaboSize.Medium) || fits.Count == 0 ? LaboSize.Medium : fits[^1].Size;
    }
}
