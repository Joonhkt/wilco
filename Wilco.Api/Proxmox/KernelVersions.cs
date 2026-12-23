using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Wilco.Api.Proxmox;

/// <summary>Item of GET /nodes/{node}/apt/versions (capitalised fields on the Proxmox side, read case-insensitively).</summary>
internal sealed record PveAptVersion
{
    public string Package { get; init; } = "";

    /// <summary>Candidate version (the most recent of the repository); the installed version is <see cref="OldVersion" />.</summary>
    public string? Version { get; init; }

    /// <summary>Version en place.</summary>
    public string? OldVersion { get; init; }

    /// <summary>"Installed", "ConfigFiles" (removed, configuration kept)…</summary>
    public string? CurrentState { get; init; }
}

/// <summary>
///     "Reboot required" (pure core, tested): the running kernel (status: current-kernel.release, otherwise kversion) compared to the most
///     recent of the installed kernels (apt/versions: packages proxmox-kernel-X.Y.Z-N-pve[-signed], pve-kernel-… before PVE 8). After a
///     dist-upgrade, no kernel package is pending any more, but the new kernel is only used after a reboot: that is what
///     this computation says.
/// </summary>
internal static partial class KernelVersions
{
    // "-bpo12": "opt-in" kernel of Proxmox VE 8 (backport), "proxmox-kernel-6.14.8-2-bpo12-pve-signed".
    [GeneratedRegex(@"^(?:proxmox|pve)-kernel-(?<release>\d+\.\d+\.\d+-\d+(?:-bpo\d+)?-pve)(?:-signed)?$", RegexOptions.CultureInvariant)]
    private static partial Regex KernelPackage();

    [GeneratedRegex(@"^([0-9]{1,9})\.([0-9]{1,9})\.([0-9]{1,9})-([0-9]{1,9})(?![0-9])", RegexOptions.CultureInvariant)]
    private static partial Regex Release();

    /// <summary>Running kernel ("6.14.8-2-pve"): current-kernel.release, otherwise the 2nd word of kversion ("Linux 6.8.12-4-pve #1 SMP…").</summary>
    public static string? Running(JsonElement status)
    {
        if (status.ValueKind != JsonValueKind.Object)
            return null;
        if (status.TryGetProperty("current-kernel", out var kernel) && kernel.ValueKind == JsonValueKind.Object && kernel.TryGetProperty("release", out var release)
            && PveJson.Text(release) is { Length: > 0 } value)
            return value;
        return status.TryGetProperty("kversion", out var kversion) && PveJson.Text(kversion) is { } text
            ? text.Split(' ', StringSplitOptions.RemoveEmptyEntries).ElementAtOrDefault(1)
            : null;
    }

    /// <summary>Most recent installed kernel ("6.14.11-2-pve"), from the installed versioned kernel packages; null if none.</summary>
    public static string? NewestInstalled(IEnumerable<PveAptVersion> packages) =>
        packages
            .Where(p => p.CurrentState is null || string.Equals(p.CurrentState, "Installed", StringComparison.OrdinalIgnoreCase))
            .Select(p => KernelPackage().Match(p.Package))
            .Where(m => m.Success)
            .Select(m => m.Groups["release"].Value)
            .OrderByDescending(r => r, Comparer<string>.Create(Compare))
            .FirstOrDefault();

    /// <summary>A kernel more recent than the running one is installed (false if either is unknown or unreadable).</summary>
    public static bool RebootRequired(string? running, string? installed) =>
        Parse(running) is not null && Parse(installed) is not null && Compare(installed!, running!) > 0;

    /// <summary>Numeric comparison "6.14.11-2" &gt; "6.14.8-2"; an unreadable version comes before the others.</summary>
    public static int Compare(string a, string b)
    {
        var (left, right) = (Parse(a), Parse(b));
        if (left is null || right is null)
            return (left is null ? 0 : 1) - (right is null ? 0 : 1);
        for (var i = 0; i < left.Length; i++)
        {
            var difference = left[i].CompareTo(right[i]);
            if (difference != 0)
                return difference;
        }

        return 0;
    }

    private static int[]? Parse(string? release)
    {
        if (string.IsNullOrEmpty(release) || Release().Match(release) is not { Success: true } match)
            return null;
        return [.. match.Groups.Values.Skip(1).Select(g => int.Parse(g.Value, NumberStyles.None, CultureInfo.InvariantCulture))];
    }
}
