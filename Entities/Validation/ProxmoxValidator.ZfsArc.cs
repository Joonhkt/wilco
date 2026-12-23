using System.Globalization;
using Entities.Resources;

namespace Entities.Validation;

public static partial class ProxmoxValidator
{
    /// <summary>
    ///     ZFS ARC maximum chosen in "Reduce the ZFS ARC" (Health, revalidated by the API): a whole number of GB between the node bounds
    ///     (<c>ZfsArcRules.Bounds</c>: at least the Proxmox floor, above the ARC minimum, under the RAM). Null if it passes.
    /// </summary>
    public static string? ZfsArcMaxGib(string? value, long min, long max) =>
        long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var gib) && gib >= min && gib <= max && min <= max
            ? null
            : string.Format(CultureInfo.CurrentCulture, Messages.Validation_ZfsArcMax, min, max);
}
