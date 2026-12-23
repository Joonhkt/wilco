using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Bar of a VM's package update (local task, without a Proxmox UPID): fraction done, text "12 of 34 packages" and rebroadcast
///     rate. Pure core, tested. The "done out of total" measure is that of <see cref="PackageUpdateRules.Progress" />.
/// </summary>
public static class PackageBarRules
{
    /// <summary>Fraction done (0..1), null as long as the total is not announced.</summary>
    public static double? Fraction(int? done, int? total) =>
        done is { } d && total is > 0 ? Math.Clamp((double)d / total.Value, 0, 1) : null;

    /// <summary>"12 of 34 packages" (Windows: "12 of 34 updates"), null as long as the total is not announced.</summary>
    public static string? Count(int? done, int? total, bool windows) =>
        done is { } d && total is > 0 ? string.Format(CultureInfo.CurrentCulture, windows ? Messages.Packages_Bar_CountWindows : Messages.Packages_Bar_Count, d, total.Value) : null;

    /// <summary>The local "Update" task of a VM: running, of this VM and this datacenter.</summary>
    public static bool IsUpdateOf(TaskDto task, string datacenterId, int vmId)
    {
        ArgumentNullException.ThrowIfNull(task);
        return task.IsLocal && task.DatacenterId == datacenterId && task.TargetId == vmId.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>
    ///     Rebroadcast the progress? At most once per <paramref name="interval" />, and only if it changed; the first progress (nothing
    ///     pushed yet) is sent right away.
    /// </summary>
    public static bool ShouldPush(DateTimeOffset? lastPush, DateTimeOffset now, TimeSpan interval, bool changed) =>
        changed && (lastPush is null || now - lastPush.Value >= interval);
}
