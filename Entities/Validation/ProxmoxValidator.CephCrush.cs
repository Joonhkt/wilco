using System.Text.RegularExpressions;
using Entities.Resources;

namespace Entities.Validation;

/// <summary>"New CRUSH rule" (Ceph page): shape of the name, root, level and class, shared by the window and the API.</summary>
public static partial class ProxmoxValidator
{
    /// <summary>Name of a CRUSH rule or bucket: a letter or a digit, then letters, digits, ".", "-" or "_" (64 at most).</summary>
    public static bool IsCrushName(string? value) => value is not null && CrushNameRegex().IsMatch(value);

    /// <summary>CRUSH bucket type (host, room…): lowercase, digits, "_" (32 at most).</summary>
    public static bool IsCrushType(string? value) => value is not null && CrushTypeRegex().IsMatch(value);

    /// <summary>Disk class (ssd, hdd, nvme…): lowercase, digits, "_" (16 at most).</summary>
    public static bool IsCrushClass(string? value) => value is not null && CrushClassRegex().IsMatch(value);

    /// <summary>Name of a new CRUSH rule: message, or null if it is fine.</summary>
    public static string? CephCrushRuleName(string? value) => IsCrushName(value) ? null : Messages.CephCrush_NameInvalid;

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}\z", RegexOptions.CultureInvariant)]
    private static partial Regex CrushNameRegex();

    [GeneratedRegex(@"^[a-z][a-z0-9_]{0,31}\z", RegexOptions.CultureInvariant)]
    private static partial Regex CrushTypeRegex();

    [GeneratedRegex(@"^[a-z0-9][a-z0-9_]{0,15}\z", RegexOptions.CultureInvariant)]
    private static partial Regex CrushClassRegex();
}
