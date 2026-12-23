using System.Globalization;
using Entities.Models;
using Entities.Resources;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>
///     Alerts page of the Clients area, pure core: the alerts of the home page badges (stopped VM,
///     missing or old backup, failed probe) and those that make a client count as "in alert" there (VPN down, certificate to renew),
///     one row each, oldest first; count per type for the ring and the filters; tab of the page to open.
/// </summary>
public static class ClientAlertsBoard
{
    /// <summary>Tab of the client page: the summary (VMs and backups).</summary>
    public const string SynthesisTab = "synthese";

    /// <summary>Tab of the client page: the checks (VPN, certificate, probes).</summary>
    public const string ChecksTab = "controles";

    /// <summary>Kind of a "VPN down" alert (<see cref="ClientAlertItemDto.Kind" />).</summary>
    public const string VpnKind = "vpn";

    /// <summary>Kind of a "certificate to renew" alert.</summary>
    public const string CertificateKind = "certificate";

    /// <summary>Types in the order of the ring and the filters.</summary>
    public static IReadOnlyList<ClientAlertCategory> Categories { get; } = [ClientAlertCategory.Backup, ClientAlertCategory.Check, ClientAlertCategory.VmStopped];

    /// <summary>
    ///     Client alerts: first what affects users (failed probe, VPN down), then the rest; in each
    ///     group the oldest first (known start ascending; no known start after that), then by company name and by subject. A client
    ///     in partial view has no checks: only its VM alerts count, as on the home page.
    /// </summary>
    /// <param name="clients">Clients of the home page (already filtered by the caller's scope).</param>
    /// <param name="certificateWarningDays">Orange threshold of the certificate (Settings).</param>
    /// <param name="backupMaxAgeDays">Maximum age of a backup (Health), given as a detail.</param>
    /// <param name="now">Now (ages and starts).</param>
    public static IReadOnlyList<ClientAlertItemDto> Build(IEnumerable<ClientSummaryDto> clients, int certificateWarningDays, int backupMaxAgeDays,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(clients);
        var list = new List<ClientAlertItemDto>();
        // What the client's users see (failed probe, VPN down): at the top of the list.
        var felt = new HashSet<ClientAlertItemDto>(ReferenceEqualityComparer.Instance);
        foreach (var c in clients)
        {
            var planned = c.Checks?.InWindow == true;
            var before = list.Count;
            foreach (var alert in c.Alerts)
            {
                var item = Item(c, alert, backupMaxAgeDays, now);
                list.Add(item);
                if (alert.Kind == ClientAlertKind.MonitorDown)
                    felt.Add(item);
            }

            if (ClientCheckRules.VpnDown(c.Checks))
            {
                var since = c.Checks!.VpnSince ?? c.Checks.VpnCheckedAt;
                list.Add(new ClientAlertItemDto
                {
                    Code = c.Code, Name = c.Name, Category = ClientAlertCategory.Check, Kind = VpnKind, Label = Messages.ClientProblem_VpnDown, Since = since,
                    Hint = since is { } at ? Since(now - at) : null, Tab = ChecksTab
                });
                felt.Add(list[^1]);
            }

            if (ClientCheckRules.CertificateExpiring(c.Checks, certificateWarningDays) && c.Checks!.CertificateDays is { } days)
            {
                list.Add(new ClientAlertItemDto
                {
                    Code = c.Code, Name = c.Name, Category = ClientAlertCategory.Check, Kind = CertificateKind, Tab = ChecksTab,
                    Label = days < 0 ? Messages.ClientProblem_CertificateExpired : F(Messages.ClientAlerts_Certificate, days)
                });
            }

            // Maintenance window: the alerts stay listed, grayed out.
            if (planned)
                for (var i = before; i < list.Count; i++)
                {
                    var wasFelt = felt.Remove(list[i]);
                    list[i] = list[i] with { Planned = true };
                    if (wasFelt)
                        felt.Add(list[i]);
                }
        }

        return
        [
            .. list.OrderBy(i => !felt.Contains(i)).ThenBy(i => i.Since is null).ThenBy(i => i.Since).ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(i => i.Subject, StringComparer.CurrentCultureIgnoreCase)
        ];
    }

    /// <summary>Number of alerts of a type (null: all).</summary>
    public static int Count(IEnumerable<ClientAlertItemDto> items, ClientAlertCategory? category)
    {
        ArgumentNullException.ThrowIfNull(items);
        return items.Count(i => category is null || i.Category == category);
    }

    /// <summary>Alerts of the active filter (null: all), in their order.</summary>
    public static IReadOnlyList<ClientAlertItemDto> Filter(IEnumerable<ClientAlertItemDto> items, ClientAlertCategory? category)
    {
        ArgumentNullException.ThrowIfNull(items);
        return [.. items.Where(i => category is null || i.Category == category)];
    }

    /// <summary>Type of an alert from the home page badges.</summary>
    public static ClientAlertCategory CategoryOf(ClientAlertKind kind) => kind switch
    {
        ClientAlertKind.VmStopped => ClientAlertCategory.VmStopped,
        ClientAlertKind.BackupMissing or ClientAlertKind.BackupOld => ClientAlertCategory.Backup,
        _ => ClientAlertCategory.Check
    };

    /// <summary>"Open" link: the client's page, on the tab of the alert.</summary>
    public static string Link(ClientAlertItemDto item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return AppLinks.Client(item.Code, item.Tab);
    }

    private static ClientAlertItemDto Item(ClientSummaryDto client, ClientAlertDto alert, int backupMaxAgeDays, DateTimeOffset now)
    {
        var item = new ClientAlertItemDto
        {
            Code = client.Code, Name = client.Name, Category = CategoryOf(alert.Kind), Kind = alert.Kind.ToString(), Label = "", Subject = alert.Subject.Length == 0 ? null : alert.Subject,
            Tab = alert.Kind is ClientAlertKind.MonitorDown or ClientAlertKind.DiskFull ? ChecksTab : SynthesisTab
        };
        return alert.Kind switch
        {
            ClientAlertKind.VmStopped => item with
            {
                Label = Messages.Clients_AlertKind_VmStopped, Since = alert.StoppedAt,
                Hint = Join(alert.StoppedAt is { } at ? Since(now - at) : null, alert.StoppedBy is { Length: > 0 } by ? F(Messages.ClientAlerts_By, by) : null)
            },
            ClientAlertKind.BackupOld when alert.AgeDays is { } age => item with
            {
                Label = F(Messages.ClientAlerts_BackupOld, age), Since = now.AddDays(-age), Hint = F(Messages.ClientAlerts_Threshold, backupMaxAgeDays)
            },
            ClientAlertKind.BackupOld => item with { Label = Messages.Clients_AlertKind_BackupOld },
            ClientAlertKind.BackupMissing => item with { Label = Messages.ClientAlerts_BackupMissing },
            ClientAlertKind.DiskFull => item with
            {
                Label = ClientBoard.DiskLabel(alert.Subject, alert.Percent ?? 0), Hint = alert.Message.Length == 0 ? null : alert.Message
            },
            ClientAlertKind.OsEnded => item with { Label = Messages.Clients_AlertKind_OsEnded, Hint = alert.Message.Length == 0 ? null : alert.Message },
            ClientAlertKind.PoolMissing => item with { Label = Messages.Clients_AlertKind_PoolMissing, Hint = alert.Message },
            _ => item with
            {
                Label = string.Format(CultureInfo.CurrentCulture, Messages.ClientProblem_ServiceDown, alert.Family ?? ClientBoard.WithoutCode(alert.Subject, client.Code))
            }
        };
    }

    private static string Since(TimeSpan age) => F(Messages.ClientAlerts_Since, GuestSheetRules.AgeLabel(age));

    private static string? Join(params string?[] parts) => parts.Where(p => p is not null).ToList() is { Count: > 0 } list ? string.Join(" · ", list) : null;
}
