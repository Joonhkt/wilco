using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>History of a client to copy (client page, History tab), for a ticket.</summary>
public static partial class ClipboardText
{
    /// <summary>
    ///     History rows as displayed: date, source (Audit, Proxmox, Semaphore), what, on what, by whom, status (OK, Error
    ///     with its message, In progress), then the UPID or the number of the Semaphore task.
    /// </summary>
    public static string ClientHistory(IEnumerable<ClientHistoryEntryDto> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        return string.Join('\n', entries.Select(e => Join(
            DisplayFormat.DateTime(e.At),
            HistorySource(e.Source),
            OneLine(e.Title),
            OneLine(e.Detail),
            OneLine(e.User),
            HistoryStatus(e),
            OneLine(e.Upid))));
    }

    /// <summary>
    ///     State of a client to paste into a ticket: client, code, datacenter; VMs running x/y and those stopped and since when; VPN; certificate;
    ///     last backup; version and channel; last operation; time of the reading. A line without data is omitted.
    /// </summary>
    public static string ClientState(ClientDetailDto detail, ClientChecksDto? checks, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(detail);
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        var client = detail.Client;
        var running = detail.Vms.Count(v => v.IsRunning);
        var stopped = detail.Alerts.Where(a => a.Kind == ClientAlertKind.VmStopped).Select(a =>
            a.StoppedAt is { } at ? string.Format(culture, Messages.ClientState_StoppedSince, a.Subject, GuestSheetRules.AgeLabel(now - at)) : a.Subject);
        var read = checks is { Pending: false } ? checks : null;
        var lastBackup = read?.Backups.Vms.Where(b => b.LastBackup is not null).Max(b => b.LastBackup)
            ?? detail.Vms.Select(v => v.LastBackup?.At).Where(at => at is not null).Max();
        var channel = read?.Version.Channel?.Name;
        var version = read?.Version.Installed is { Length: > 0 } installed ? (channel is null ? installed : $"{installed} ({channel})") : null;
        return Lines(new string?[]
        {
            string.Format(culture, Messages.ClientState_Header, OneLine(client.Name), client.Code, OneLine(detail.Datacenter.Name)),
            detail.Error is null && detail.Vms.Count > 0
                ? Field(Messages.ClientState_Vms, string.Join(Separator, stopped.Prepend($"{running}/{detail.Vms.Count}")))
                : null,
            read is not null && ClientOperatorRules.HasVpn(read) ? Field(Messages.ClientState_Vpn, VpnText(read.Vpn)) : null,
            read?.Certificate.DaysLeft is { } days
                ? Field(Messages.ClientState_Certificate, string.Format(culture, Messages.ClientState_CertificateDays, days, OneLine(read.Certificate.Host)))
                : null,
            Field(Messages.ClientState_Backup, lastBackup is { } backup ? DisplayFormat.DateTime(backup) : null),
            Field(Messages.ClientState_Version, version ?? OneLine(client.AppVersion)),
            Field(Messages.ClientState_Availability, read is null ? null : MonthsText(read.Availability, culture)),
            Field(Messages.ClientState_LastOperation, detail.LastUpdate is { } update
                ? Join(DisplayFormat.DateTime(update), OneLine(detail.LastUpdateTemplate))
                : null),
            Field(Messages.ClientState_ReadAt, DisplayFormat.DateTime(read?.ReadAt ?? now))
        }.Where(l => l is not null));
    }

    /// <summary>Report of a client to paste into an email: see <see cref="ClientBilanRules.Text" />.</summary>
    public static string ClientBilan(ClientBilan bilan) => ClientBilanRules.Text(bilan);

    /// <summary>Month-by-month availability of each service, only months read: "Web: 09/2026 99.8% · 10/2026 99.9%"; null without a month read.</summary>
    private static string? MonthsText(IReadOnlyList<ClientServiceAvailabilityDto> services, System.Globalization.CultureInfo culture)
    {
        var parts = services.Select(s => (s.Name, Months: s.Months.Where(m => m.Uptime is not null).ToList())).Where(s => s.Months.Count > 0)
            .Select(s => $"{OneLine(s.Name)} : " + string.Join(Separator, s.Months.Select(m =>
                string.Create(culture, $"{m.Month:MM/yyyy} {m.Uptime!.Value * 100:0.#}{DisplayFormat.PercentSign}"))))
            .ToList();
        return parts.Count == 0 ? null : string.Join(Words.Semicolon, parts);
    }

    private static string VpnText(ClientVpnDto vpn) => vpn.State switch
    {
        ClientVpnState.Up => Messages.ClientHistory_VpnUp,
        ClientVpnState.PingFailed => Messages.ClientHistory_VpnPingLost,
        ClientVpnState.TunnelDown or ClientVpnState.Failed => Messages.ClientProblem_VpnDown,
        _ => ""
    };

    /// <summary>Source of a row in a client's history, like the column of the page.</summary>
    public static string HistorySource(ClientHistorySource source) => source switch
    {
        ClientHistorySource.Proxmox => Messages.Clients_Source_Proxmox,
        ClientHistorySource.Semaphore => Messages.Clients_Source_Semaphore,
        _ => Messages.Clients_Source_Audit
    };

    /// <summary>Status of a row: OK, To watch (ping partly lost), Error (with the message from Proxmox or Semaphore), In progress.</summary>
    public static string HistoryStatus(ClientHistoryEntryDto entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return entry.Success switch
        {
            true when entry.Warning => Messages.Clipboard_TaskState_Watch,
            true => Messages.Clipboard_TaskState_Ok,
            false => string.IsNullOrWhiteSpace(entry.Status) ? Messages.Clipboard_TaskState_Error : $"{Messages.Clipboard_TaskState_Error} ({OneLine(entry.Status)})",
            null => Messages.Clipboard_TaskState_Running
        };
    }
}

/// <summary>Task launched for a client and output of an operation read as a table, to copy (Operations tab of the page).</summary>
public static partial class ClipboardText
{
    /// <summary>
    ///     Task launched for a client, to copy: the header (operation, client, Semaphore task, status, start, end, duration, person who
    ///     launched it, reason), the parameters (secrets masked), an empty line, then the log as displayed.
    /// </summary>
    /// <param name="run">Launched task.</param>
    /// <param name="output">Log read (empty if it has not been read yet).</param>
    /// <param name="now">Time of the copy: duration of a task still in progress.</param>
    public static string ClientRun(ClientRunDto run, IReadOnlyList<SemaphoreOutputLine> output, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(output);
        var header = Join(
            string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.ClientOps_Clipboard_Run, OneLine(run.Label), OneLine(run.ClientName), run.ClientCode),
            run.TaskId > 0 ? string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Clipboard_SemaphoreTask, run.TaskId) : null,
            Field(Messages.Clipboard_Status, ConnectorText.TaskStatus(run.Status)),
            Field(Messages.Clipboard_Started, DisplayFormat.DateTime(run.StartedAt)),
            Field(Messages.Clipboard_Ended, run.EndedAt is { } end ? DisplayFormat.DateTime(end) : null),
            Field(Messages.Clipboard_Duration, JobRules.Elapsed(run.StartedAt, run.EndedAt, now)),
            Field(Messages.Clipboard_LaunchedBy, run.User),
            Field(Messages.ClientOps_Clipboard_Reason, OneLine(run.Reason)));
        if (run.Values.Count > 0)
            header += "\n" + Field(Messages.ClientOps_Clipboard_Parameters, OneLine(ClientOperationRules.DisplayLine(run.Values)));
        if (!string.IsNullOrWhiteSpace(run.Message))
            header += "\n" + OneLine(run.Message);
        var body = SemaphoreOutput(output);
        return body.Length == 0 ? header : $"{header}\n\n{body}";
    }
}
