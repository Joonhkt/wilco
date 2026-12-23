using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>Ceph's answer to "can these daemons stop together?".</summary>
public enum CephStopAnswer
{
    /// <summary>Ceph accepts (ok-to-stop=1), or there is nothing to ask for this family.</summary>
    Yes,

    /// <summary>Ceph refuse (ok-to-stop=0, EBUSY).</summary>
    No,

    /// <summary>Not read (no key, node not reached, old script, error, daemon list unreadable): never treated as Yes.</summary>
    Unknown
}

/// <summary>Verdict for a daemon family; Detail: last line from Ceph (No) or reason it was not read (Unknown).</summary>
public sealed record CephStopVerdict(CephStopAnswer Answer, string? Detail);

/// <summary>
///     "Safe to stop" reading of Ceph daemons asked together: OSDs, monitors and active MDSs of the target nodes, and whether there is a
///     standby MDS outside those nodes. <c>ClusterHasMds</c>: the cluster has at least one MDS (CephFS); true when the list could not be read.
/// </summary>
public sealed record CephStopReading(
    CephStopVerdict Osds,
    CephStopVerdict Monitors,
    CephStopVerdict Mds,
    IReadOnlyList<int> OsdIds,
    IReadOnlyList<string> MonitorNames,
    IReadOnlyList<string> ActiveMds,
    bool MdsStandby,
    bool ClusterHasMds = true);

/// <summary>
///     Rules for safely stopping Ceph ("ceph-ok-to-stop"): output read, overall agreement, first refusal sentence. A family without
///     a daemon counts as Yes, unless its list could not be read (Unknown): an Unknown is never an agreement.
/// </summary>
public static class CephStopRules
{
    /// <summary>Output of "ceph-ok-to-stop": "ok-to-stop=1" → Yes, "ok-to-stop=0" → No (last detail=), any other output → Unknown.</summary>
    public static CephStopVerdict Parse(string? output)
    {
        var lines = (output ?? "").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var detail = lines.LastOrDefault(l => l.StartsWith("detail=", StringComparison.Ordinal))?["detail=".Length..];
        return lines.LastOrDefault(l => l.StartsWith("ok-to-stop=", StringComparison.Ordinal)) switch
        {
            "ok-to-stop=1" => new CephStopVerdict(CephStopAnswer.Yes, detail),
            "ok-to-stop=0" => new CephStopVerdict(CephStopAnswer.No, detail),
            _ => new CephStopVerdict(CephStopAnswer.Unknown, detail)
        };
    }

    /// <summary>All families agreed: each non-empty family answered Yes; an empty family counts as Yes unless it is Unknown.</summary>
    public static bool CanStop(CephStopReading r)
    {
        ArgumentNullException.ThrowIfNull(r);
        return Agreed(r.Osds, r.OsdIds.Count) && Agreed(r.Monitors, r.MonitorNames.Count) && Agreed(r.Mds, r.ActiveMds.Count);
    }

    /// <summary>Sentence of Ceph's first refusal (OSDs, then monitors, then MDSs), null if there is none.</summary>
    public static string? FirstRefusal(CephStopReading r)
    {
        ArgumentNullException.ThrowIfNull(r);
        if (r.Osds.Answer == CephStopAnswer.No)
            return Format(Messages.CephStop_OsdsBusy, r.Osds.Detail ?? ObjectList.Block(r.OsdIds.Select(id => $"osd.{id.ToString(CultureInfo.InvariantCulture)}")));
        if (r.Monitors.Answer == CephStopAnswer.No)
            return Format(Messages.CephStop_MonsBusy, r.Monitors.Detail ?? ObjectList.Block(r.MonitorNames));
        return r.Mds.Answer == CephStopAnswer.No ? Format(Messages.CephStop_MdsBusy, ObjectList.Block(r.ActiveMds)) : null;
    }

    /// <summary>Sentence of the first family not checked ("Safe stop not checked: reason"), null if everything was read.</summary>
    public static string? FirstUnknown(CephStopReading r)
    {
        ArgumentNullException.ThrowIfNull(r);
        return new[] { r.Osds, r.Monitors, r.Mds }.FirstOrDefault(v => v.Answer == CephStopAnswer.Unknown) is { } unknown
            ? Format(Messages.CephStop_Unknown, unknown.Detail ?? "?")
            : null;
    }

    /// <summary>
    ///     Reason why the Ceph view does not tell its daemons (Ceph unreadable, OSD tree not read although there are OSDs), null if
    ///     it does. A view in error has Installed false: it must never be taken for "no Ceph".
    /// </summary>
    public static string? Unreadable(CephOverviewDto overview)
    {
        ArgumentNullException.ThrowIfNull(overview);
        if (overview.Error is { } error)
            return error;
        return overview.Installed && overview.Hosts.Count == 0 && overview.Osds.Total > 0
            ? overview.Unread.FirstOrDefault(u => u.Contains(Messages.Ceph_Part_OsdTree, StringComparison.Ordinal)) ?? Messages.Ceph_Part_OsdTree
            : null;
    }

    /// <summary>Standby MDS, able to take over from an active one: "up:standby" or "up:standby-replay".</summary>
    public static bool IsStandby(string? state) => state is "up:standby" or "up:standby-replay";

    /// <summary>MDS holding a rank (active or recovering: up:active, up:replay, up:rejoin…): Ceph is asked before stopping it.</summary>
    public static bool HoldsRank(string? state) => state is not null && state.StartsWith("up:", StringComparison.Ordinal) && !IsStandby(state);

    private static bool Agreed(CephStopVerdict verdict, int count) =>
        verdict.Answer == CephStopAnswer.Yes || (count == 0 && verdict.Answer != CephStopAnswer.Unknown);

    private static string Format(string format, string value) => string.Format(CultureInfo.CurrentCulture, format, value);
}
