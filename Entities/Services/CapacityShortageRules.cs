namespace Entities.Services;

/// <summary>Loss of a node not absorbed: the RAM missing for N+1, in figures.</summary>
public static class CapacityShortageRules
{
    /// <summary>
    ///     Missing RAM (bytes): what the VMs of the lost node would take up again (<paramref name="loss" />, on the basis of the N+1 computation)
    ///     minus the free RAM of all the other nodes up to the threshold (<paramref name="receiversFree" />). 0: the free RAM is enough overall, but
    ///     it is badly spread (a VM fits on no node): rebalancing fixes the item.
    /// </summary>
    public static long Missing(long loss, IEnumerable<long> receiversFree)
    {
        ArgumentNullException.ThrowIfNull(receiversFree);
        return Math.Max(0, loss - receiversFree.Sum());
    }
}
