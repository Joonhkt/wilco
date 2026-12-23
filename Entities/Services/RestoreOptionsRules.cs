using System.Globalization;
using Entities.Resources;
using Entities.Validation;

namespace Entities.Services;

/// <summary>
///     Restore of a backup: "start during the copy" (<c>live-restore</c>, one VM on a PBS backup) and the
///     rate limit (<c>bwlimit</c>, entered in MB/s, sent in KiB/s). Pure core, tested.
/// </summary>
public static class RestoreOptionsRules
{
    /// <summary>True for a volume of a PBS storage ("pbs:backup/vm/101/2026-…" or "…backup/ct/…"): the vzdump files of a NAS are not.</summary>
    public static bool IsPbsVolume(string? volId) =>
        volId is not null && (volId.Contains(":backup/vm/", StringComparison.Ordinal) || volId.Contains(":backup/ct/", StringComparison.Ordinal));

    /// <summary>Refusal: start during the copy only for a VM restored from PBS; rate from 1 to 10,240 MB/s; null if they are valid.</summary>
    public static string? Refusal(bool liveRestore, int? bwlimitMbps, bool qemu, string? volId)
    {
        if (liveRestore && !(qemu && IsPbsVolume(volId)))
            return Messages.Validation_LiveRestore;
        return bwlimitMbps is { } mbps ? ProxmoxValidator.Bwlimit(Math.Max(0, mbps) * 1024L) : null;
    }

    /// <summary>Adds <c>live-restore=1</c> and <c>bwlimit</c> (KiB/s) to the restore form when requested.</summary>
    public static void Apply(IDictionary<string, string?> form, bool liveRestore, int? bwlimitMbps)
    {
        ArgumentNullException.ThrowIfNull(form);
        if (liveRestore)
            form["live-restore"] = "1";
        if (bwlimitMbps is { } mbps)
            form["bwlimit"] = (mbps * 1024L).ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>Sentence of the audit detail ("démarrée pendant la copie ; limite 50 Mo/s"); null without option.</summary>
    public static string? Detail(bool liveRestore, int? bwlimitMbps)
    {
        var parts = new List<string>();
        if (liveRestore)
            parts.Add(Messages.Restore_Detail_Live);
        if (bwlimitMbps is { } mbps)
            parts.Add(string.Format(CultureInfo.CurrentCulture, Messages.Restore_Detail_Limit, mbps));
        return parts.Count == 0 ? null : string.Join("; ", parts);
    }
}
