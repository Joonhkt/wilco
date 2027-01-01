namespace Entities.Models;

/// <summary>Answer of the check made before a machine changes host.</summary>
public enum MoveVerdict
{
    Yes,

    /// <summary>Yes, but something is said first: a stop, a loss, a copy.</summary>
    YesBut,
    No
}

/// <summary>Codes of <see cref="MoveReason" />: what is said is host, storage and copy, never the vocabulary of one hypervisor.</summary>
public static class MoveCodes
{
    /// <summary>Rights wilco lacks on the hypervisor (<c>rights</c>).</summary>
    public const string RightMissing = "right-missing";

    /// <summary>The rights of wilco cannot be read (<c>error</c>): nothing is deleted on a guess.</summary>
    public const string RightsUnread = "rights-unread";

    /// <summary>The arrival storage has no room for the disks (<c>storage</c>, <c>host</c>, <c>free</c>, <c>needed</c> in bytes).</summary>
    public const string NoRoom = "no-room";

    /// <summary>A disk cannot be copied to this storage, of another kind (<c>from</c>, <c>storage</c>).</summary>
    public const string OtherKind = "other-kind";

    /// <summary>A container keeps the storage of its disks (<c>storage</c>), which the target (<c>host</c>) lacks.</summary>
    public const string StorageMissing = "storage-missing";

    /// <summary>
    ///     The cluster moves this machine itself and ignores the arrival storage: the target (<c>host</c>) lacks the storage of its disks (<c>storage</c>).
    /// </summary>
    public const string ManagedStorage = "managed-storage";

    /// <summary>A copy of the machine to another host is being made right now (<c>host</c>).</summary>
    public const string CopyRunning = "copy-running";

    /// <summary>The copies of the machine to this host are being removed (<c>host</c>).</summary>
    public const string CopyEnding = "copy-ending";

    /// <summary>Running, the machine only goes to the host that has its copy (<c>host</c>).</summary>
    public const string CopyElsewhere = "copy-elsewhere";

    /// <summary>
    ///     The target already has a copy of the disks (<c>host</c>, <c>last</c>: its date in Unix seconds): only what changed since is copied, then the copies
    ///     go the other way (<c>source</c>).
    /// </summary>
    public const string CopyThere = "copy-there";

    /// <summary>Copies to the target (<c>host</c>) are planned but none has arrived: everything is copied, then they go the other way (<c>source</c>).</summary>
    public const string CopyFirst = "copy-first";

    /// <summary>
    ///     Copies to the target (<c>host</c>) fail (<c>error</c>, <c>last</c>: date of the last good one, 0: none). The move starts by making one: if it still
    ///     fails, the machine stays on <c>source</c>.
    /// </summary>
    public const string CopyFailed = "copy-failed";

    /// <summary>The machine is copied to another host (<c>host</c>) than the target: everything is copied, and the copies may stop afterwards.</summary>
    public const string CopyLeft = "copy-left";

    /// <summary>The copies of the machine cannot be read (<c>error</c>): nothing is deleted on a guess.</summary>
    public const string CopiesUnread = "copies-unread";

    /// <summary>
    ///     Host gone for good (<c>source</c>), whole copy of the machine on another (<c>host</c>): wilco does not take it over itself. <c>age</c> and <c>command</c>: what to
    ///     type there to read the date of the copy, then to take the machine over.
    /// </summary>
    public const string CopyByHand = "copy-by-hand";

    /// <summary>Host gone for good (<c>source</c>), copy on another (<c>host</c>) that is incomplete or cannot be read.</summary>
    public const string CopyDoubtful = "copy-doubtful";
}

/// <summary>A reason of the check: a code and its values. The sentence is written elsewhere, in the language of the person (MoveTexts).</summary>
public sealed record MoveReason(string Code, bool Blocks, IReadOnlyDictionary<string, string> Values);

/// <summary>
///     The one check made before a machine changes host, whatever asks for it (single or bulk migration, maintenance, takeover): yes; yes, but; no; with
///     the reasons.
/// </summary>
public sealed record MoveCheck
{
    public IReadOnlyList<MoveReason> Reasons { get; init; } = [];

    public MoveVerdict Verdict => Reasons.Any(r => r.Blocks) ? MoveVerdict.No : Reasons.Count > 0 ? MoveVerdict.YesBut : MoveVerdict.Yes;
}
