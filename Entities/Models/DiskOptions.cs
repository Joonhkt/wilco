namespace Entities.Models;

/// <summary>
///     "Advanced" boxes of a new disk: write back cache (faster; if the host goes down, the last writes are lost), discard (actually frees
///     the erased space), IO thread (thread dedicated to the disk). SSD emulation has no box: always set where the bus accepts it.
/// </summary>
public sealed record DiskOptions(bool WriteBack, bool Discard, bool IoThread)
{
    /// <summary>Boxes ticked by default: discard and IO thread, write back according to the Settings.</summary>
    public static DiskOptions Default(bool writeBack) => new(writeBack, true, true);
}
