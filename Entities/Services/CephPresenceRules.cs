using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>Ceph of a cluster as seen by a reading: present, absent (proven), or unreadable (read error).</summary>
public enum CephPresence
{
    /// <summary>No node has a Ceph configuration, and Ceph was never seen on this cluster during the operation.</summary>
    Absent,

    /// <summary>Ceph answered.</summary>
    Present,

    /// <summary>The read failed (timeout, rights, Ceph not answering): never taken for "no Ceph".</summary>
    Unreadable
}

/// <summary>
///     Presence of Ceph (pure core, tested): "Ceph unreadable" is never "no Ceph". A failed reading, or an
///     "absent" reading when Ceph was already seen earlier, leaves Ceph unreadable; the Ceph guards (noout, guard before restart, "Ceph
///     healthy") are still required, unless there is an explicit choice to continue without them.
/// </summary>
public static class CephPresenceRules
{
    /// <summary>Identifiers of the choices for the question asked when Ceph stays unreadable.</summary>
    public const string Retry = "retry";

    public const string Continue = "continue";
    public const string Stop = "stop";

    /// <summary>State from a reading.</summary>
    /// <param name="installed">Ceph answered.</param>
    /// <param name="error">Reason the read failed, null if it succeeded.</param>
    /// <param name="seenPresent">Ceph was already seen on this cluster (earlier in the operation, known OSDs).</param>
    public static CephPresence Of(bool installed, string? error, bool seenPresent) =>
        installed ? CephPresence.Present
        : error is not null || seenPresent ? CephPresence.Unreadable
        : CephPresence.Absent;

    /// <summary>
    ///     State from a new reading, given the previous state: unreadable Ceph ("got timeout") stays unreadable if the next reading says
    ///     "absent", which proves nothing (never "no Ceph"). Only a reading that answers restores it.
    /// </summary>
    public static CephPresence After(CephPresence previous, bool installed, string? error, bool seenPresent) =>
        Of(installed, error, seenPresent || previous == CephPresence.Unreadable);

    /// <summary>The Ceph guards apply: Ceph present, or unreadable without an explicit choice to continue without them.</summary>
    public static bool Guarded(CephPresence presence, bool waived) =>
        presence == CephPresence.Present || (presence == CephPresence.Unreadable && !waived);

    /// <summary>Job line: "Ceph unreadable: reason".</summary>
    public static string Line(string? reason) =>
        string.Format(CultureInfo.CurrentCulture, Messages.Ceph_UnreadableLine, string.IsNullOrWhiteSpace(reason) ? Messages.Maintenance_Ceph_Unreadable : reason.Trim());

    /// <summary>Question asked when Ceph stays unreadable after the re-reads.</summary>
    public static string Instruction(int attempts, string? reason) =>
        string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_CephAsk_Instruction, attempts, Line(reason));

    /// <summary>"Retry", "Continue without the Ceph guards", "Stop the maintenance".</summary>
    public static IReadOnlyList<JobManualChoiceDto> Choices() =>
    [
        new(Retry, Messages.Maintenance_CephAsk_Retry, "bi-arrow-clockwise"),
        new(Continue, Messages.Maintenance_CephAsk_Continue, "bi-exclamation-triangle", Danger: true),
        new(Stop, Messages.Maintenance_CephAsk_Stop, "bi-stop-circle", Danger: true)
    ];
}
