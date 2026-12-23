namespace Entities.Services;

/// <summary>
///     Pure core: is the VM that today carries the number of an evacuated VM really that one? Proxmox gives the number of a deleted VM to the
///     next one created (without a check, "Bring back" would migrate someone else's VM). The evacuation notes the name and creation
///     ("meta: ctime") of the VM; before the return, the current VM must still carry them. In doubt: never a migration.
/// </summary>
public static class EvacuationIdentityRules
{
    /// <summary>
    ///     Same VM. Creation known on both sides: it alone decides (a renamed VM stays the same). VM created after the evacuation: another one.
    ///     Otherwise the noted name must be the current name. Old note (neither name nor creation) and VM without a readable creation: same VM.
    /// </summary>
    /// <param name="recordedName">Name of the VM at evacuation (null: old note).</param>
    /// <param name="recordedCreatedAt">Creation read at evacuation (null: container, old VM, old note).</param>
    /// <param name="evacuatedAt">Date of the evacuation note.</param>
    /// <param name="currentName">Current name of the VM with the number.</param>
    /// <param name="currentCreatedAt">Current creation of the VM with the number (null: unreadable).</param>
    public static bool Same(string? recordedName, DateTimeOffset? recordedCreatedAt, DateTimeOffset evacuatedAt, string currentName,
        DateTimeOffset? currentCreatedAt)
    {
        if (recordedCreatedAt is { } before && currentCreatedAt is { } now)
            return before == now;
        if (currentCreatedAt is { } born && born > evacuatedAt)
            return false;
        return recordedName is null || string.Equals(recordedName, currentName, StringComparison.Ordinal);
    }

    /// <summary>
    ///     Proof that the number carries another VM than the evacuated one: creation dates known on both sides and different, or VM born after
    ///     the evacuation. A different name alone is not one (renamed VM, container without a date): the note is hidden, never forgotten.
    /// </summary>
    public static bool ProvedOther(DateTimeOffset? recordedCreatedAt, DateTimeOffset evacuatedAt, DateTimeOffset? currentCreatedAt) =>
        currentCreatedAt is { } now && (recordedCreatedAt is { } before ? before != now : now > evacuatedAt);

    /// <summary>Proxmox task that deleted a VM or a container (finished without error): its expected return is forgotten.</summary>
    public static bool IsDestroyTask(string? type, string? status) =>
        type is "qmdestroy" or "vzdestroy" && status is not null && (status == "OK" || status.StartsWith("WARNINGS", StringComparison.Ordinal));
}
