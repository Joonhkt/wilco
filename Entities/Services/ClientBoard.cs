using System.Globalization;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>State of a registry record, in list order ("active first").</summary>
public enum ClientRegistryState
{
    Active,
    Deploying,
    DeployFailed,
    Disabled,
    Destroyed
}

/// <summary>Link between a record and a connector or contact: filled in, default rule ("auto") or missing.</summary>
public enum ClientFieldState
{
    Filled,
    Auto,
    Missing
}

/// <summary>Key figure of the registry that filters the list.</summary>
public enum ClientRegistryFilter
{
    Active,
    ToComplete,
    DeployFailed,
    Disabled,
    Destroyed
}

/// <summary>Registry pill: the records, the detected clients or the partners.</summary>
public enum ClientRegistryTab
{
    Clients,
    Detected,
    Partners
}

/// <summary>Alert badge of a client on the home page: one per kind of alert.</summary>
/// <param name="Kind">Kind of the grouped alerts.</param>
/// <param name="Label">Short text of the badge ("VM stopped", "Web down", "Backup 9 d × 2").</param>
/// <param name="Title">Detail on hover: kind, then each VM or probe with its message.</param>
/// <param name="Count">Number of grouped alerts.</param>
/// <param name="Critical">At least one full volume at the red threshold (red badge instead of orange).</param>
public sealed record ClientAlertGroup(ClientAlertKind Kind, string Label, string Title, int Count, bool Critical = false);

/// <summary>Key figures of the registry.</summary>
public sealed record ClientRegistryCounts(int Active, int ToComplete, int DeployFailed, int Disabled, int Destroyed, int Total);

/// <summary>
///     Pure core of the Clients area home page and of the registry ("Key figures"): alert badges grouped by kind,
///     state of a record, records to complete, key figures clickable as filters, "active first" order.
/// </summary>
public static class ClientBoard
{
    private static readonly char[] _Separators = [' ', '·', '-', '_', ':', '/', '|'];

    /// <summary>
    ///     Pill designated by the address ("clients/partners", "clients/detected"); any other registry address: the records. Query and fragment
    ///     ignored.
    /// </summary>
    public static ClientRegistryTab TabOfAddress(string relativeAddress)
    {
        var path = relativeAddress.Split('?', '#')[0].Trim('/');
        return string.Equals(path, "clients/partners", StringComparison.OrdinalIgnoreCase) ? ClientRegistryTab.Partners
            : string.Equals(path, "clients/detected", StringComparison.OrdinalIgnoreCase) ? ClientRegistryTab.Detected
            : ClientRegistryTab.Clients;
    }

    // =========================================================================================== Accueil

    /// <summary>
    ///     The client counts in "Alerts": at least one alert, its datacenter did not answer, its VPN is down or its certificate
    ///     expires within the orange threshold (like the "VPN down" and "Certificates to renew" tiles).
    /// </summary>
    public static bool HasAlert(ClientSummaryDto client, int certificateWarningDays) =>
        client.Alerts.Count > 0 || client.Error is not null
                                || ClientCheckRules.VpnDown(client.Checks) || ClientCheckRules.CertificateExpiring(client.Checks, certificateWarningDays);

    /// <summary>Clients in alert ("Alerts" filter and tile of the same name).</summary>
    public static int ClientsWithAlerts(IEnumerable<ClientSummaryDto> clients, int certificateWarningDays) =>
        clients.Count(c => HasAlert(c, certificateWarningDays));

    /// <summary>
    ///     Alert badges of a client, one per kind, in the order of their first alert, with the wording of the client page: "VM stopped",
    ///     "No backup", "Backup 9 d" (the oldest), "Web down" (family of the service, otherwise the probe without the client's
    ///     code), followed by "× n" when several alerts are grouped; each VM or probe on hover.
    /// </summary>
    /// <param name="alerts">Alerts of the client.</param>
    /// <param name="code">Code of the client (removed from the probe names).</param>
    /// <param name="now">
    ///     Banner of the client page: a single stopped VM is named, with how long it has been stopped if known
    ///     ("delta-web-01 stopped for 2 h"); null (home page): "VM stopped".
    /// </param>
    public static IReadOnlyList<ClientAlertGroup> AlertGroups(IReadOnlyList<ClientAlertDto> alerts, string code, DateTimeOffset? now = null) =>
    [
        .. alerts.GroupBy(a => a.Kind).Select(group =>
        {
            var items = group.ToList();
            var first = items[0];
            var label = group.Key switch
            {
                ClientAlertKind.VmStopped when now is { } at && items.Count == 1 => first.StoppedAt is { } stopped
                    ? string.Format(CultureInfo.CurrentCulture, Messages.Clients_AlertGroup_VmStoppedSince, first.Subject,
                        GuestSheetRules.AgeLabel(at - stopped))
                    : string.Format(CultureInfo.CurrentCulture, Messages.Clients_AlertGroup_VmStoppedNamed, first.Subject),
                ClientAlertKind.BackupOld when items.Max(a => a.AgeDays) is { } age => string.Format(CultureInfo.CurrentCulture, Messages.Clients_AlertGroup_BackupOld, age),
                ClientAlertKind.MonitorDown => string.Format(CultureInfo.CurrentCulture, Messages.ClientProblem_ServiceDown, first.Family ?? WithoutCode(first.Subject, code)),
                ClientAlertKind.OsEnded when items.Count == 1 => string.Format(CultureInfo.CurrentCulture, Messages.Clients_AlertGroup_OsEnded, first.Subject),
                ClientAlertKind.DiskFull when items.Count == 1 && first.Percent is { } percent => DiskLabel(first.Subject, percent),
                _ => KindLabel(group.Key)
            };
            if (items.Count > 1)
                label = string.Format(CultureInfo.CurrentCulture, Messages.Clients_AlertGroup_Times, label, items.Count);
            var title = KindLabel(group.Key) + Environment.NewLine +
                        string.Join(Environment.NewLine, items.Select(a => string.IsNullOrWhiteSpace(a.Message) ? a.Subject : Text.T("{0} : {1}", a.Subject, a.Message)));
            return new ClientAlertGroup(group.Key, label, title, items.Count, items.Any(a => a.Critical));
        })
    ];

    /// <summary>Kind of an alert, in plain words.</summary>
    public static string KindLabel(ClientAlertKind kind) => kind switch
    {
        ClientAlertKind.VmStopped => Messages.Clients_AlertKind_VmStopped,
        ClientAlertKind.BackupMissing => Messages.Clients_AlertKind_BackupMissing,
        ClientAlertKind.BackupOld => Messages.Clients_AlertKind_BackupOld,
        ClientAlertKind.PoolMissing => Messages.Clients_AlertKind_PoolMissing,
        ClientAlertKind.DiskFull => Messages.Clients_AlertKind_DiskFull,
        ClientAlertKind.OsEnded => Messages.Clients_AlertKind_OsEnded,
        _ => Messages.Clients_AlertKind_MonitorDown
    };

    /// <summary>"Disk of delta-web-01 96% full".</summary>
    public static string DiskLabel(string vmName, int percent) => string.Format(CultureInfo.CurrentCulture, Messages.Clients_AlertGroup_DiskFull, vmName, percent);

    /// <summary>"1 day", "9 days".</summary>
    public static string Days(int days) =>
        Words.Format(days, Messages.Clients_AlertGroup_Day, Messages.Clients_AlertGroup_Days);

    /// <summary>
    ///     Name of a probe without the leading client code ("citadel · app" → "app"); the whole name if it does not start with the
    ///     code or if nothing is left of it.
    /// </summary>
    public static string WithoutCode(string subject, string code)
    {
        if (string.IsNullOrEmpty(code) || !subject.StartsWith(code, StringComparison.OrdinalIgnoreCase) || subject.Length == code.Length)
            return subject;
        var rest = subject[code.Length..];
        // "acme2-db" does not start with the code "acme": a separator is needed right after it.
        if (Array.IndexOf(_Separators, rest[0]) < 0)
            return subject;
        var trimmed = rest.TrimStart(_Separators);
        return trimmed.Length == 0 ? subject : trimmed;
    }

    /// <summary>Datacenters of the displayed clients, without duplicates, in alphabetical order (table footer: "Metz · 6 clients").</summary>
    public static IReadOnlyList<string> Datacenters(IEnumerable<ClientSummaryDto> clients) =>
    [
        .. clients.Select(c => c.DatacenterName).OfType<string>().Where(n => n.Length > 0).Distinct(StringComparer.Ordinal)
            .Order(StringComparer.CurrentCultureIgnoreCase)
    ];

    // =========================================================================================== Registre

    /// <summary>State of a record: active, deployment in progress, deployment failed, disabled, destroyed.</summary>
    public static ClientRegistryState StateOf(ClientDto client) =>
        client.Active ? ClientRegistryState.Active
        : client.IsDestroyed ? ClientRegistryState.Destroyed
        : client.DeployState == ClientDeployState.Failed ? ClientRegistryState.DeployFailed
        : client.DeployState == ClientDeployState.Running ? ClientRegistryState.Deploying
        : ClientRegistryState.Disabled;

    /// <summary>State of a record, in plain words (CSV export, tooltip of the state icon).</summary>
    public static string StateLabel(ClientRegistryState state) => state switch
    {
        ClientRegistryState.Active => Messages.Clients_State_Active,
        ClientRegistryState.Deploying => Messages.Clients_State_Deploying,
        ClientRegistryState.DeployFailed => Messages.Clients_State_DeployFailed,
        ClientRegistryState.Disabled => Messages.Clients_State_Disabled,
        _ => Messages.Clients_State_Destroyed
    };

    /// <summary>Semaphore environment: filled in or missing ("Create the environment").</summary>
    public static ClientFieldState Semaphore(ClientDto client) =>
        client.SemaphoreEnvironmentId is not null || !string.IsNullOrWhiteSpace(client.SemaphoreEnvironmentName) ? ClientFieldState.Filled : ClientFieldState.Missing;

    /// <summary>Guacamole group: filled in, or "auto" (group named after the company name, connections "&lt;code&gt;-…").</summary>
    public static ClientFieldState Guacamole(ClientDto client) => string.IsNullOrWhiteSpace(client.GuacamoleGroup) ? ClientFieldState.Auto : ClientFieldState.Filled;

    /// <summary>Uptime Kuma filter: filled in, or "auto" (group named after the company name, probes "&lt;code&gt; …").</summary>
    public static ClientFieldState Uptime(ClientDto client) => string.IsNullOrWhiteSpace(client.UptimeFilter) ? ClientFieldState.Auto : ClientFieldState.Filled;

    /// <summary>Contact at the client: filled in or missing.</summary>
    public static ClientFieldState Contact(ClientDto client) => string.IsNullOrWhiteSpace(client.Contact) ? ClientFieldState.Missing : ClientFieldState.Filled;

    /// <summary>Active record to complete: no Semaphore environment or no contact.</summary>
    public static bool ToComplete(ClientDto client) =>
        StateOf(client) == ClientRegistryState.Active && (Semaphore(client) == ClientFieldState.Missing || Contact(client) == ClientFieldState.Missing);

    /// <summary>Key figures of the registry (the total counts all records, including deployments in progress).</summary>
    public static ClientRegistryCounts Counts(IReadOnlyCollection<ClientDto> clients) => new(
        clients.Count(c => StateOf(c) == ClientRegistryState.Active),
        clients.Count(ToComplete),
        clients.Count(c => StateOf(c) == ClientRegistryState.DeployFailed),
        clients.Count(c => StateOf(c) == ClientRegistryState.Disabled),
        clients.Count(c => StateOf(c) == ClientRegistryState.Destroyed),
        clients.Count);

    /// <summary>The record passes the filter of a key figure (no filter: all of them).</summary>
    public static bool Matches(ClientDto client, ClientRegistryFilter? filter) => filter switch
    {
        null => true,
        ClientRegistryFilter.ToComplete => ToComplete(client),
        ClientRegistryFilter.Active => StateOf(client) == ClientRegistryState.Active,
        ClientRegistryFilter.DeployFailed => StateOf(client) == ClientRegistryState.DeployFailed,
        ClientRegistryFilter.Disabled => StateOf(client) == ClientRegistryState.Disabled,
        _ => StateOf(client) == ClientRegistryState.Destroyed
    };

    /// <summary>Records of the filter, active first (then deployments in progress, failed, disabled, destroyed), by company name.</summary>
    public static IReadOnlyList<ClientDto> List(IEnumerable<ClientDto> clients, ClientRegistryFilter? filter) =>
    [
        .. clients.Where(c => Matches(c, filter)).OrderBy(StateOf).ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(c => c.Code, StringComparer.Ordinal)
    ];

    /// <summary>Click on a key figure: sets its filter, or removes it if it was already set.</summary>
    public static ClientRegistryFilter? Toggle(ClientRegistryFilter? current, ClientRegistryFilter clicked) => current == clicked ? null : clicked;
}
