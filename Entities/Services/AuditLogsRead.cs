using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>What a read of the Logs page covered: VMs, containers, and how many entries failed.</summary>
public sealed record AuditLogsReadSummary(int Vms, int Containers, int Failures);

/// <summary>
///     Pure core that ties audit entries to a read of the Logs page: the read puts an identifier on the entries
///     it writes (the correlation field, which is part of the HMAC chain), the audit page groups them into one row.
/// </summary>
public static class AuditLogsRead
{
    /// <summary>Start of the correlation identifier of a Logs page read.</summary>
    public const string Prefix = "journaux-";

    /// <summary>Identifier of a read: prefix and 12 characters of the Guid.</summary>
    public static string NewId(Guid id) => Prefix + id.ToString("N")[..12];

    /// <summary>The actions a Logs page read writes to the audit: command in a VM, read of a container.</summary>
    public static bool IsReadAction(string? action) => action is AuditActions.GuestCommand or AuditActions.DockerTerminal;

    public static bool IsRead(string? correlationId) => correlationId is not null && correlationId.StartsWith(Prefix, StringComparison.Ordinal);

    /// <summary>Count of the VMs (once each, even with several entries), containers and failures in a group of entries.</summary>
    public static AuditLogsReadSummary Summarize(IEnumerable<AuditEntryDto> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var list = entries.ToList();
        var containers = list.Count(e => e.Action == AuditActions.DockerTerminal);
        var vms = list.Where(e => e.Action != AuditActions.DockerTerminal).Select(e => (e.DatacenterId, e.EntityId)).Distinct().Count();
        return new AuditLogsReadSummary(vms, containers, list.Count(e => !e.Success));
    }

    /// <summary>"Logs read: 20 VMs, 3 containers" (an absent type is not mentioned).</summary>
    public static string Label(AuditLogsReadSummary summary)
    {
        ArgumentNullException.ThrowIfNull(summary);
        var parts = new List<string>();
        if (summary.Vms > 0)
            parts.Add(string.Format(CultureInfo.CurrentCulture, Messages.Audit_LogsRead_Vms, summary.Vms));
        if (summary.Containers > 0)
            parts.Add(string.Format(CultureInfo.CurrentCulture, summary.Containers == 1 ? Messages.Audit_LogsRead_Container : Messages.Audit_LogsRead_Containers, summary.Containers));
        return string.Format(CultureInfo.CurrentCulture, Messages.Audit_LogsRead_Title, string.Join(", ", parts));
    }
}
