namespace Entities.Services;

/// <summary>
///     Batches of a bulk action too large for a single pass (without them, "Migrate" on more VMs than the bulk action limit would be
///     refused): the VMs are split in their order into batches the size of the limit, the last one taking the remainder.
/// </summary>
public static class BulkLots
{
    /// <summary>Batches in order, each of at most <paramref name="size" /> items (at least 1); no batch for an empty list.</summary>
    public static IReadOnlyList<IReadOnlyList<T>> Split<T>(IReadOnlyList<T> items, int size)
    {
        ArgumentNullException.ThrowIfNull(items);
        var lot = Math.Max(1, size);
        return [.. items.Chunk(lot).Select(chunk => (IReadOnlyList<T>)chunk)];
    }
}
