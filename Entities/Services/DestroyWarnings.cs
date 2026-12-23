using System.Text.RegularExpressions;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Deletion of a VM ending in "TASK WARNINGS" (pure core, tested): when the only warnings of the log are disks already
///     missing ("WARN: Could not remove disk '…', check manually: … No such file or directory"), the VM is indeed deleted: successful
///     outcome, "Deleted · 4 disks already missing". Any other warning keeps the "warnings" outcome.
/// </summary>
public static partial class DestroyWarnings
{
    /// <summary>Deletion task of a VM or a container.</summary>
    public static bool IsDestroy(string? taskType) => taskType is "qmdestroy" or "vzdestroy";

    /// <summary>Number of disks already missing if those are the only warnings of the log; null otherwise (other warning, or none).</summary>
    public static int? MissingDisksOnly(IEnumerable<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var warnings = lines.Select(l => l.Trim()).Where(l => l.StartsWith("WARN:", StringComparison.Ordinal)).ToList();
        return warnings.Count > 0 && warnings.All(w => MissingDisk().IsMatch(w)) ? warnings.Count : null;
    }

    /// <summary>"Deleted · 4 disks already missing".</summary>
    public static string Summary(int count) =>
        Words.Format(count, Messages.DestroyWarnings_MissingOne, Messages.DestroyWarnings_MissingMany);

    [GeneratedRegex(@"^WARN: Could not remove disk '[^']+'.*No such file or directory", RegexOptions.CultureInvariant)]
    private static partial Regex MissingDisk();
}
