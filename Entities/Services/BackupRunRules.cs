using System.Globalization;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     "Run now" for a whole scheduled backup: like the Proxmox "Run now" button, one <c>vzdump</c> per node
///     with the backup's settings (storage, mode, compression, retention, fleecing, note template, rate, mail) and the VMs it covers on that
///     node. Pure core, tested.
/// </summary>
public static class BackupRunRules
{
    /// <summary>VMs covered by the backup (all except the excluded ones, the list, or the VMs of the pool), only on its node if it sets one.</summary>
    public static IReadOnlyList<GuestSummary> Covered(BackupJobDto job, IEnumerable<GuestSummary> guests)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(guests);
        var inNode = guests.Where(g => string.IsNullOrEmpty(job.Node) || g.Node == job.Node);
        return
        [
            .. job.Selection switch
            {
                BackupSelection.VmIds => inNode.Where(g => job.VmIds.Contains(g.VmId)),
                BackupSelection.Pool => inNode.Where(g => !string.IsNullOrEmpty(job.Pool) && g.Pool == job.Pool),
                _ => inNode.Where(g => !job.Excluded.Contains(g.VmId))
            }
        ];
    }

    /// <summary>One <c>vzdump</c> form per node: its VMs (numbers separated by commas) and the backup's settings.</summary>
    public static IReadOnlyList<(string Node, Dictionary<string, string?> Form)> Forms(BackupJobDto job, IEnumerable<GuestSummary> guests)
    {
        var covered = Covered(job, guests);
        return
        [
            .. covered.GroupBy(g => g.Node).OrderBy(g => g.Key, StringComparer.Ordinal).Select(node => (node.Key, Form(job,
                string.Join(',', node.Select(g => g.VmId).Order().Select(i => i.ToString(CultureInfo.InvariantCulture))))))
        ];
    }

    private static Dictionary<string, string?> Form(BackupJobDto job, string vmIds)
    {
        var form = new Dictionary<string, string?>(StringComparer.Ordinal) { ["vmid"] = vmIds };
        Put(form, "storage", job.Storage);
        Put(form, "mode", job.Mode);
        Put(form, "compress", job.Compress);
        Put(form, "notes-template", job.NotesTemplate);
        Put(form, "prune-backups", Retention(job));
        if (!string.IsNullOrEmpty(job.FleecingStorage))
            form["fleecing"] = "enabled=1,storage=" + job.FleecingStorage;
        if (job.BwLimitKib is > 0 and var limit)
            form["bwlimit"] = limit.ToString(CultureInfo.InvariantCulture);
        Put(form, "mailto", job.MailTo);
        Put(form, "notification-mode", job.NotificationMode);
        return form;
    }

    /// <summary>Retention of the form ("keep-last=3,keep-daily=7"): the backup's "keep" values then its other rules; null without retention.</summary>
    public static string? Retention(BackupJobDto job)
    {
        ArgumentNullException.ThrowIfNull(job);
        var parts = new List<string>();
        Add(parts, "keep-last", job.KeepLast);
        Add(parts, "keep-hourly", job.KeepHourly);
        Add(parts, "keep-daily", job.KeepDaily);
        Add(parts, "keep-weekly", job.KeepWeekly);
        Add(parts, "keep-monthly", job.KeepMonthly);
        if (!string.IsNullOrWhiteSpace(job.OtherRetention))
            parts.Add(job.OtherRetention.Trim());
        return parts.Count == 0 ? null : string.Join(',', parts);
    }

    private static void Add(List<string> parts, string key, int? value)
    {
        if (value is { } v)
            parts.Add($"{key}={v.ToString(CultureInfo.InvariantCulture)}");
    }

    private static void Put(Dictionary<string, string?> form, string key, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
            form[key] = value.Trim();
    }
}
