namespace Entities.Models;

/// <summary>
///     An audit log entry that tells how a VM came or went: its creation (New VM, Clone, Lab, Restore as a new VM) or its deletion. Used to
///     find who created a VM (Reports › Vulnerabilities, "My VMs" badge).
/// </summary>
public sealed record GuestCreationRow(long Id, string Action, string UserId, string DatacenterId, string EntityId, string? Details)
{
    /// <summary>Time of the entry (creation date of a VM, <see cref="Entities.Services.GuestCreationRules" />).</summary>
    public DateTimeOffset At { get; init; }
}

/// <summary>The visible VMs created by the person, according to the audit log (Reports › Vulnerabilities, "My VMs").</summary>
public sealed record MyGuestsDto
{
    /// <summary>Running VMs, visible to the person, that they created with wilco.</summary>
    public IReadOnlyList<GuestRefDto> Guests { get; init; } = [];
}

/// <summary>
///     Creation date of the VM that has a number, from two traces: <paramref name="Exact" />, the most recent of the certain births (wilco
///     log, Proxmox tasks of the number); <paramref name="Meta" />, "meta: ctime" of the configuration, imprecise (clock, clone that keeps
///     the template's one). Only the second gets the <c>PbsSettings.EarlierGuestMarginSeconds</c> margin.
/// </summary>
public sealed record GuestCreation(DateTimeOffset? Exact, DateTimeOffset? Meta)
{
    /// <summary>The more recent of the two; null: no trace.</summary>
    public DateTimeOffset? Latest => Exact is { } exact && (Meta is not { } meta || exact >= meta) ? exact : Meta;

    /// <summary>No trace: origin of the backups unknown.</summary>
    public bool Unknown => Exact is null && Meta is null;
}
