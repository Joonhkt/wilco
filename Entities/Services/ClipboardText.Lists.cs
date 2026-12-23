using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Displayed lists to copy (audit log, notification log), for a ticket: one line per entry, in the order displayed,
///     its fields separated by "·"; an empty field is omitted.
/// </summary>
public static partial class ClipboardText
{
    /// <summary>
    ///     Audit log entries as displayed: operation number (if there is one), date, user, action, type, entity (name and
    ///     identifier), datacenter, status, then the correlation and the UPID of the task when the entry has them.
    /// </summary>
    public static string AuditEntries(IEnumerable<AuditEntryDto> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        return string.Join('\n', entries.Select(e => Join(
            OneLine(e.OperationNumber),
            DisplayFormat.DateTime(e.Timestamp),
            OneLine(e.UserEmail),
            OneLine(e.Action),
            OneLine(e.EntityType),
            OneLine(e.EntityName is null ? e.EntityId : $"{e.EntityName} ({e.EntityId})"),
            OneLine(e.DatacenterName),
            AuditStatus(e),
            Field(Messages.Clipboard_Correlation, e.CorrelationId),
            OneLine(e.Upid))));
    }

    /// <summary>Status of an audit entry, like its badge: In progress (task still running), OK, Error.</summary>
    public static string AuditStatus(AuditEntryDto entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return !entry.Success ? Messages.Clipboard_TaskState_Error
            : entry.TaskStatus == "Running" ? Messages.Clipboard_TaskState_Running
            : Messages.Clipboard_TaskState_Ok;
    }

    /// <summary>
    ///     Notifications as displayed: date, channel, recipient, subject, status, reference (ticket), author, then the error or
    ///     reason when there is one.
    /// </summary>
    /// <param name="items">Displayed notifications.</param>
    /// <param name="channelText">Label of a channel (that of the column).</param>
    /// <param name="statusText">Label of a status (that of the badge).</param>
    public static string Notifications(IEnumerable<NotificationDto> items, Func<NotificationChannel, string> channelText,
        Func<NotificationStatus, string> statusText)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(channelText);
        ArgumentNullException.ThrowIfNull(statusText);
        return string.Join('\n', items.Select(n => Join(
            DisplayFormat.DateTime(n.CreatedAt),
            channelText(n.Channel),
            OneLine(n.Recipient),
            OneLine(n.Subject),
            statusText(n.Status),
            Field(Messages.Clipboard_Reference, n.Reference),
            OneLine(n.AuthorName),
            Field(Messages.Clipboard_Reason, n.Error))));
    }
}
