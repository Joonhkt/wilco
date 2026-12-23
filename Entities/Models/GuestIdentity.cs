namespace Entities.Models;

/// <summary>
///     VM or container confirmed before a destructive action: number, name, and its stable markers read in Proxmox at confirmation time
///     ("meta: ctime" creation, fingerprint <see cref="Services.GuestIdentityRules.Fingerprint" />: SMBIOS uuid, vmgenid, MAC); the type, a
///     version of the configuration ("changed since" signal, never proof of identity), the time of the confirmation and the tasks that
///     recreate or restore this number already listed at that time (null: unreadable list). Judged by
///     <see cref="Services.GuestIdentityRules.Judge" />.
/// </summary>
public sealed record GuestIdentity(string DatacenterId, int VmId, string Name, DateTimeOffset? CreatedAt, string? Fingerprint = null)
{
    /// <summary>"qemu" or "lxc" (null: unknown).</summary>
    public string? Kind { get; init; }

    /// <summary>Version of the configuration without volatile lines (<see cref="Services.GuestIdentityRules.Digest" />).</summary>
    public string? Digest { get; init; }

    /// <summary>Time of the confirmation (null: unknown, never a window without a marker).</summary>
    public DateTimeOffset? CapturedAt { get; init; }

    /// <summary>Proxmox tasks (UPID) that recreate, restore or delete this number, already listed at confirmation time; null: not read.</summary>
    public IReadOnlyList<string>? Tasks { get; init; }

    /// <summary>
    ///     Cluster nodes offline at confirmation time (null: not read, earlier gate): if still offline at the time of the action, they have not
    ///     run any task in the meantime, the full history does without them (<see cref="Services.GuestIdentityRules.HistoryNodes" />).
    /// </summary>
    public IReadOnlyList<string>? OfflineNodes { get; init; }
}

/// <summary>VM or container read under the confirmed number at the time of the step: name, type, stable markers, configuration version.</summary>
public sealed record GuestObservation(string? Name, string? Kind, DateTimeOffset? CreatedAt, string? Fingerprint, string? Digest);

/// <summary>
///     Identity verdict: the same machine (at least one stable marker at confirmation time, all equal), another one (a marker differs, has
///     disappeared or appeared, name or type changed, or recreated/restored since), or impossible to prove (no stable marker at confirmation).
/// </summary>
public enum GuestIdentityVerdict
{
    Same,
    Different,
    Unknown
}

/// <summary>VM under the confirmed number at the time of the action: the same, gone (nothing to do), or another one (action refused).</summary>
public enum GuestIdentityMatch
{
    Same,
    Gone,
    Other
}
