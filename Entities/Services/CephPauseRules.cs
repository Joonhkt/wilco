using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     "Ceph paused" for a datacenter: flags set for a maintenance operation (noout: a stopped OSD is not taken out; norebalance: no
///     rebalancing), plus nobackfill and norecover as an advanced option (no more copying at all). Resuming clears all those that are set.
/// </summary>
public static class CephPauseRules
{
    /// <summary>Flags of a simple pause.</summary>
    public static IReadOnlyList<string> Basic { get; } = ["noout", "norebalance"];

    /// <summary>Flags added by the advanced option.</summary>
    public static IReadOnlyList<string> AdvancedFlags { get; } = ["nobackfill", "norecover"];

    /// <summary>All the pause flags, in display order.</summary>
    public static IReadOnlyList<string> All { get; } = [.. Basic, .. AdvancedFlags];

    /// <summary>Flags that Proxmox lets you set one by one ("pause", which freezes the whole storage, can only be cleared).</summary>
    public static IReadOnlyList<string> Settable { get; } =
        ["noout", "norebalance", "nobackfill", "norecover", "noscrub", "nodeep-scrub", "noup", "nodown", "noin", "notieragent"];

    /// <summary>Flags that can be cleared one by one: those that can be set, plus "pause" if it was left set.</summary>
    public static IReadOnlyList<string> Removable { get; } = [.. Settable, "pause"];

    /// <summary>Flags set by "Pause".</summary>
    public static IReadOnlyList<string> Flags(bool advanced) => advanced ? All : Basic;

    /// <summary>At least one pause flag is set.</summary>
    public static bool IsPaused(IReadOnlyCollection<string> set)
    {
        ArgumentNullException.ThrowIfNull(set);
        return All.Any(set.Contains);
    }

    /// <summary>State of the pause flags, in order, with Proxmox's description when it is known.</summary>
    public static IReadOnlyList<CephPauseFlagDto> State(IReadOnlyCollection<string> set, IReadOnlyDictionary<string, string?>? descriptions = null)
    {
        ArgumentNullException.ThrowIfNull(set);
        return
        [
            .. All.Select(f => new CephPauseFlagDto
            {
                Name = f, Set = set.Contains(f), Advanced = AdvancedFlags.Contains(f), Description = descriptions?.GetValueOrDefault(f)
            })
        ];
    }

    /// <summary>Other flags set (noscrub…), which the pause does not touch.</summary>
    public static IReadOnlyList<string> Others(IEnumerable<string> set) => [.. set.Where(f => !All.Contains(f)).Order(StringComparer.Ordinal)];

    /// <summary>
    ///     Flags to write, in order: pausing sets those that are missing, resuming clears all those that are set. Empty: nothing to do
    ///     (<see cref="NothingToDo" /> says why).
    /// </summary>
    public static IReadOnlyList<KeyValuePair<string, bool>> Changes(IReadOnlyCollection<string> set, CephPauseRequest request, bool keepNoout = false)
    {
        ArgumentNullException.ThrowIfNull(set);
        ArgumentNullException.ThrowIfNull(request);
        if (request.Flag is { } one)
            return set.Contains(one) == request.Pause ? [] : [new KeyValuePair<string, bool>(one, request.Pause)];
        return request.Pause
            ? [.. Flags(request.Advanced).Where(f => !set.Contains(f)).Select(f => new KeyValuePair<string, bool>(f, true))]
            : [.. All.Where(set.Contains).Where(f => !(keepNoout && f == "noout")).Select(f => new KeyValuePair<string, bool>(f, false))];
    }

    /// <summary>A full resume must ask what to do with noout: it is set and wilco is not the one that set it.</summary>
    public static bool AsksNoout(IReadOnlyCollection<string> set, bool nooutSetByWilco)
    {
        ArgumentNullException.ThrowIfNull(set);
        return set.Contains("noout") && !nooutSetByWilco;
    }

    /// <summary>noout stays in place: the question applies and the answer is not "clear" (no answer: keep).</summary>
    public static bool KeepsNoout(bool asksNoout, bool? removeNoout) => asksNoout && removeNoout != true;

    /// <summary>The choice about noout comes from the default (no answer, or wait elapsed) and not from a click.</summary>
    public static bool NooutByDefault(bool asksNoout, CephPauseRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return asksNoout && (request.RemoveNoout is null || request.NooutAnsweredByDefault);
    }

    /// <summary>Single flag refused (unknown, or "pause", which is never set): the reason; null if the request is valid or has no single flag.</summary>
    public static string? FlagError(CephPauseRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Flag is not { } one)
            return null;
        return (request.Pause ? Settable : Removable).Contains(one, StringComparer.Ordinal)
            ? null
            : string.Format(CultureInfo.CurrentCulture, Messages.CephPause_FlagUnknown, one);
    }

    /// <summary>Reason for the refusal when there is nothing to write: already paused, or not paused.</summary>
    public static string NothingToDo(IReadOnlyCollection<string> set, CephPauseRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Flag is { } one)
            return string.Format(CultureInfo.CurrentCulture, request.Pause ? Messages.CephPause_FlagAlreadySet : Messages.CephPause_FlagNotSet, one);
        return request.Pause
            ? string.Format(CultureInfo.CurrentCulture, Messages.CephPause_AlreadyPaused, string.Join(", ", All.Where(set.Contains)))
            : Messages.CephPause_NotPaused;
    }

    /// <summary>Parameters of PUT /cluster/ceph/flags (a 0/1 boolean per changed flag).</summary>
    public static IReadOnlyList<KeyValuePair<string, string?>> Form(IReadOnlyList<KeyValuePair<string, bool>> changes) =>
        [.. changes.Select(c => new KeyValuePair<string, string?>(c.Key, c.Value ? "1" : "0"))];

    /// <summary>Detail for the audit and the task: "noout = 1, norebalance = 1".</summary>
    public static string Describe(IReadOnlyList<KeyValuePair<string, bool>> changes) =>
        string.Join(", ", changes.Select(c => $"{c.Key} = {(c.Value ? 1 : 0)}"));
}
