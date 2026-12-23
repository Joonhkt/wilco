using System.Globalization;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Client page, "operator view" (pure core): VMs targeted by "Restart / stop / start everything" and their order (database then
///     application, reverse order for stopping), "Start all" button in place of "Stop everything", "Restart the application" advised,
///     allocated totals, disk shown on a VM card, named problems of the red banner, level required by each big button.
/// </summary>
public static class ClientOperatorRules
{
    /// <summary>Role (read from the tags) of the database VM: it starts first and stops last.</summary>
    public const string DatabaseRole = "MariaDB";

    /// <summary>Other database role read from the tags ("postgresql", "postgres"), treated like <see cref="DatabaseRole" />.</summary>
    public const string PostgresRole = "PostgreSQL";

    /// <summary>Is the role that of a database (MariaDB or PostgreSQL)? Single rule: stop and start order, "Restart the database".</summary>
    public static bool IsDatabase(string? role) => role is DatabaseRole or PostgresRole;

    /// <summary>Is the big button reserved for level 2 ("Update the clients")?</summary>
    public static bool IsLevel2(ClientActionKind action) => action is not (ClientActionKind.RelaunchApp or ClientActionKind.RelaunchVpn);

    /// <summary>
    ///     Confirmation of a big button, at the level of the operation catalog: taking the whole client down ("Restart all",
    ///     "Shut down all", "Force stop") requires retyping the code and arming, like "Destroy";
    ///     starting or restarting a service: simple confirmation, arming included (every big button requires arming).
    /// </summary>
    public static ClientOperationConfirmation Confirmation(ClientActionKind action) =>
        action is ClientActionKind.RestartAll or ClientActionKind.ShutdownAll or ClientActionKind.StopAll
            ? ClientOperationConfirmation.RetypeArmed
            : ClientOperationConfirmation.Simple;

    /// <summary>
    ///     End of a restart launched from the client page, shown in a toast: failed (Semaphore's message); succeeded, with the
    ///     checks re-read after it (<paramref name="readAt" />: time of the re-read, null: not re-read yet) and, for the wilco
    ///     services, those still down ("Web still down, re-read at 00:02").
    /// </summary>
    public static (bool Success, bool StillDown, string Message) RelaunchOutcome(ClientActionKind action, ClientRunDto run, ClientChecksDto? checks,
        string? readAt)
    {
        ArgumentNullException.ThrowIfNull(run);
        if (run.Status != SemaphoreTaskStatus.Success)
        {
            return (false, false, string.Format(CultureInfo.CurrentCulture, Messages.ClientActions_Outcome_Failed, run.Label,
                string.IsNullOrWhiteSpace(run.Message) ? "" : " : " + run.Message.Trim().TrimEnd('.')));
        }

        if (readAt is null || checks is null)
            return (true, false, string.Format(CultureInfo.CurrentCulture, Messages.ClientActions_Outcome_NotRead, run.Label));
        if (action != ClientActionKind.RelaunchApp)
            return (true, false, string.Format(CultureInfo.CurrentCulture, Messages.ClientActions_Outcome_Read, run.Label, readAt));
        var down = checks.Services.Services.Where(s => s.Status == UptimeStatus.Down).Select(s => s.Family ?? s.Name)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return down.Count == 0
            ? (true, false, string.Format(CultureInfo.CurrentCulture, Messages.ClientActions_Outcome_Ok, run.Label, readAt))
            : (true, true, string.Format(CultureInfo.CurrentCulture, Messages.ClientActions_Outcome_Down, run.Label, ObjectList.Block(down), readAt));
    }

    /// <summary>Does the big button act on the VMs (Proxmox sequence) rather than through a Semaphore template?</summary>
    public static bool IsSequence(ClientActionKind action) => action is ClientActionKind.RestartAll or ClientActionKind.ShutdownAll
        or ClientActionKind.StopAll or ClientActionKind.StartAll;

    /// <summary>Proxmox action for each VM of a sequence.</summary>
    public static PowerAction PowerOf(ClientActionKind action) => action switch
    {
        ClientActionKind.RestartAll => PowerAction.Reboot,
        ClientActionKind.ShutdownAll => PowerAction.Shutdown,
        ClientActionKind.StopAll => PowerAction.Stop,
        ClientActionKind.StartAll => PowerAction.Start,
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, null)
    };

    /// <summary>
    ///     Is the VM in the state targeted by the step of a sequence: running after a start, stopped (neither running nor paused)
    ///     after a stop; a restart waits for nothing more than its task. Under HA, the task ("hastart", "hastop") only
    ///     passes on the request: the sequence waits for this state before the next VM (the database is not shut down before the application).
    /// </summary>
    public static bool Reached(PowerAction power, GuestSummary guest)
    {
        ArgumentNullException.ThrowIfNull(guest);
        return power switch
        {
            PowerAction.Start => guest.IsRunning,
            PowerAction.Shutdown or PowerAction.Stop => !guest.IsRunning && !guest.IsPaused,
            _ => true
        };
    }

    /// <summary>
    ///     VMs targeted by a sequence, in order: start and restart, the database first then the application; stop, the application
    ///     first and the database last. Only the VMs for which the action makes sense: start those that are stopped, restart and stop those that
    ///     are running; templates never.
    /// </summary>
    public static IReadOnlyList<ClientVmDto> Targets(IEnumerable<ClientVmDto> vms, ClientActionKind action)
    {
        ArgumentNullException.ThrowIfNull(vms);
        var power = PowerOf(action);
        var wanted = vms.Where(v => power == PowerAction.Start ? v.Status == GuestStatuses.Stopped : v.IsRunning).ToList();
        var databaseFirst = wanted.OrderBy(v => IsDatabase(v.Role) ? 0 : 1).ThenBy(v => v.VmId);
        return power is PowerAction.Shutdown or PowerAction.Stop
            ? [.. wanted.OrderBy(v => IsDatabase(v.Role) ? 1 : 0).ThenBy(v => v.VmId)]
            : [.. databaseFirst];
    }

    /// <summary>"Start all" replaces "Stop everything" as soon as one VM of the client is stopped.</summary>
    /// <summary>
    ///     Support action on a VM card and in its console: "Restart" ("Start" if it is stopped) for those who can operate
    ///     this VM, among what its page offers in its state; null otherwise (nothing to offer, or no right).
    /// </summary>
    public static PowerAction? CardPower(ClientVmDto vm)
    {
        ArgumentNullException.ThrowIfNull(vm);
        if (!vm.CanOperate)
            return null;
        return vm.AllowedActions.Contains(PowerAction.Reboot) ? PowerAction.Reboot : vm.AllowedActions.Contains(PowerAction.Start) ? PowerAction.Start : null;
    }

    /// <summary>
    ///     "Console" on a VM card: absent without "VM access" on it (<see cref="ClientVmDto.CanConsole" />); present but
    ///     grayed out while the VM is stopped (nothing to see), ready otherwise.
    /// </summary>
    public static ClientConsoleState ConsoleState(ClientVmDto vm)
    {
        ArgumentNullException.ThrowIfNull(vm);
        return !vm.CanConsole ? ClientConsoleState.Hidden : vm.Status == GuestStatuses.Running ? ClientConsoleState.Ready : ClientConsoleState.Stopped;
    }

    public static bool OffersStart(IEnumerable<ClientVmDto> vms) => vms.Any(v => v.Status == GuestStatuses.Stopped);

    /// <summary>Does the client have a VPN: peers in its Semaphore environment, or a tunnel already checked (otherwise the VPN square is not shown)?</summary>
    public static bool HasVpn(ClientChecksDto checks)
    {
        ArgumentNullException.ThrowIfNull(checks);
        return checks.Network.VpnPeers.Count > 0 || checks.Vpn.Tunnel is not null || checks.Vpn.State != ClientVpnState.Unknown;
    }

    /// <summary>
    ///     VPN down (red, banner, dashed chain): tunnel missing, or tunnel established but remote IP silent (no reply to ping).
    ///     A ping partly lost is only a warning (orange "ping lost"), as on the home page and in the "VPN down" counter.
    /// </summary>
    public static bool VpnDown(ClientVpnDto vpn)
    {
        ArgumentNullException.ThrowIfNull(vpn);
        return vpn.State == ClientVpnState.TunnelDown || (vpn.State == ClientVpnState.PingFailed && vpn.PingReceived == 0);
    }

    /// <summary>Ping partly lost: tunnel established, the remote IP replies, but not to every attempt (orange).</summary>
    public static bool VpnPingPartlyLost(ClientVpnDto vpn)
    {
        ArgumentNullException.ThrowIfNull(vpn);
        return vpn is { State: ClientVpnState.PingFailed, PingReceived: > 0 };
    }

    /// <summary>"Restart the application" is advised (highlighted) when a service of the client's application is down.</summary>
    public static bool RelaunchAdvised(ClientServicesDto? services) =>
        services is { State: ClientConnectorState.Ok } && services.Services.Any(s => s.Status == UptimeStatus.Down);

    /// <summary>Allocated totals: VMs, vCPU, configured memory, size of the data disks.</summary>
    public static ClientTotalsDto Totals(IReadOnlyCollection<ClientVmDto> vms) =>
        new(vms.Count, vms.Sum(v => v.CpuCores), vms.Sum(v => v.MemTotal), vms.Sum(v => v.StorageBytes));

    /// <summary>
    ///     Disk shown as a ring on a VM card: the fullest volume seen by the QEMU agent (the one that matters), null if no volume was read.
    /// </summary>
    public static ClientDiskDto? MainDisk(IEnumerable<ClientDiskDto> disks, int vmId) =>
        disks.Where(d => d.VmId == vmId && d.TotalBytes > 0).OrderByDescending(d => d.Fraction).ThenBy(d => d.Mount, StringComparer.Ordinal).FirstOrDefault();

    /// <summary>
    ///     Named problems of the red banner, without their date: services down (by family, otherwise by name), VPN down, certificate expired.
    ///     Each problem has a stable key ("service:API", "vpn", "certificate") to date its first appearance.
    /// </summary>
    public static IReadOnlyList<ClientProblemDto> Problems(ClientChecksDto checks)
    {
        ArgumentNullException.ThrowIfNull(checks);
        var problems = new List<ClientProblemDto>();
        if (checks.Services.State == ClientConnectorState.Ok)
        {
            // Since when: the start of the failure read from the probe, otherwise the first time the application sees it (Date).
            foreach (var family in checks.Services.Services.Where(s => s.Status == UptimeStatus.Down).GroupBy(s => s.Family ?? s.Name, StringComparer.Ordinal))
            {
                problems.Add(new ClientProblemDto("service:" + family.Key, string.Format(CultureInfo.CurrentCulture, Messages.ClientProblem_ServiceDown, family.Key),
                    family.Min(s => s.DownSince)));
            }
        }

        if (VpnDown(checks.Vpn))
            problems.Add(new ClientProblemDto("vpn", Messages.ClientProblem_VpnDown, null));
        else if (VpnPingPartlyLost(checks.Vpn))
            problems.Add(new ClientProblemDto("vpn-ping", Messages.ClientProblem_VpnPingLost, null));
        if (checks.Certificate.DaysLeft is < 0)
            problems.Add(new ClientProblemDto("certificate", Messages.ClientProblem_CertificateExpired, null));
        problems.AddRange(ClientCheckRules.FullDisks(checks.Disks).Select(d =>
            new ClientProblemDto($"disk:{d.VmId}:{d.Message}", ClientBoard.DiskLabel(d.Subject, d.Percent ?? 0), null)));
        return problems;
    }

    /// <summary>
    ///     Problems named in the viewer's language: the checks read in the background are in the server's language ("VPN down" in English);
    ///     same keys, same date of first appearance.
    /// </summary>
    public static IReadOnlyList<ClientProblemDto> InLanguage(ClientChecksDto checks)
    {
        ArgumentNullException.ThrowIfNull(checks);
        var since = checks.Problems.ToDictionary(p => p.Key, p => p.Since, StringComparer.Ordinal);
        return [.. Problems(checks).Select(p => p with { Since = since.GetValueOrDefault(p.Key) })];
    }

    /// <summary>
    ///     Date of first appearance of each problem: the one given by the problem (start of the failure read from the probe), otherwise the one
    ///     already known for its key, otherwise <paramref name="now" />; keys that are gone are forgotten (the returned dictionary replaces the old one).
    /// </summary>
    public static (IReadOnlyList<ClientProblemDto> Problems, IReadOnlyDictionary<string, DateTimeOffset> Seen) Date(IReadOnlyList<ClientProblemDto> problems,
        IReadOnlyDictionary<string, DateTimeOffset> seen, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(problems);
        ArgumentNullException.ThrowIfNull(seen);
        var next = problems.ToDictionary(p => p.Key, p => p.Since ?? (seen.TryGetValue(p.Key, out var at) ? at : now), StringComparer.Ordinal);
        return ([.. problems.Select(p => p with { Since = next[p.Key] })], next);
    }

    /// <summary>
    ///     Lines of the red banner of the client page: one per problem from the checks, one per stopped VM, one per other kind
    ///     of alert; each with its own duration (never a shared "since" stuck onto another one) and, for the first of its kind, the
    ///     "What to tell the client" sentence. A failed probe already named by the checks is not named twice.
    /// </summary>
    public static IReadOnlyList<ClientBannerLine> BannerLines(IReadOnlyList<ClientProblemDto> problems, IReadOnlyList<ClientAlertDto> alerts, string code, bool planned = false)
    {
        ArgumentNullException.ThrowIfNull(problems);
        ArgumentNullException.ThrowIfNull(alerts);
        var servicesNamed = problems.Any(p => p.Key.StartsWith("service:", StringComparison.Ordinal));
        var lines = new List<ClientBannerLine>();
        lines.AddRange(problems.Select(p => new ClientBannerLine(p.Key, p.Label, p.Since, ClientSayRules.SayingOf(p.Key), null)));
        foreach (var vm in alerts.Where(a => a.Kind == ClientAlertKind.VmStopped))
            // Who stopped it, when known: an intentional stop should not be undone in one click without knowing it.
            lines.Add(new ClientBannerLine("vm", vm.StoppedBy is { Length: > 0 } by
                    ? string.Format(CultureInfo.CurrentCulture, Messages.Clients_AlertGroup_VmStoppedBy, vm.Subject, PersonNames.Display(by))
                    : string.Format(CultureInfo.CurrentCulture, Messages.Clients_AlertGroup_VmStoppedNamed, vm.Subject), vm.StoppedAt,
                Messages.ClientSay_VmStopped, vm.VmId));
        var others = alerts.Where(a => a.Kind != ClientAlertKind.VmStopped && !(servicesNamed && a.Kind == ClientAlertKind.MonitorDown)).ToList();
        foreach (var group in ClientBoard.AlertGroups(others, code))
        {
            var first = others.First(a => a.Kind == group.Kind);
            // Pool missing: nothing to tell the client (it is on our side), the line alone.
            var saying = group.Kind switch
            {
                ClientAlertKind.MonitorDown => string.Format(CultureInfo.CurrentCulture, Messages.ClientSay_Service, first.Family ?? ClientBoard.WithoutCode(first.Subject, code)),
                ClientAlertKind.PoolMissing => null,
                ClientAlertKind.OsEnded => Messages.ClientSay_OsEnded,
                _ => Messages.ClientSay_Backup
            };
            var key = group.Kind switch { ClientAlertKind.MonitorDown => "service", ClientAlertKind.PoolMissing => "pool", ClientAlertKind.OsEnded => "os", _ => "backup" };
            lines.Add(new ClientBannerLine(key, group.Kind == ClientAlertKind.PoolMissing ? Upper(first.Message) : group.Label, null, saying, null));
        }

        // The sentence of a kind is said only once: on its first line.
        var said = new HashSet<string>(StringComparer.Ordinal);
        // Maintenance window: nothing to tell the client, the maintenance is planned.
        if (planned)
            return [.. lines.Select(l => l with { Saying = null })];
        return [.. lines.Select(l => l.Saying is not null && !said.Add(SayingKey(l.Key)) ? l with { Saying = null } : l)];
    }

    private static string Upper(string text) => text.Length == 0 ? text : char.ToUpper(text[0], CultureInfo.CurrentCulture) + text[1..];

    private static string SayingKey(string key) => key.StartsWith("service", StringComparison.Ordinal) ? "service" : key;

    /// <summary>Clickable address of the client's application: "https://" added before a bare domain name; null if empty or neither http nor https.</summary>
    public static string? AppUrl(string? value)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text))
            return null;
        var url = text.Contains("://", StringComparison.Ordinal) ? text : "https://" + text.TrimStart('/');
        // Clickable link: http or https only (a "javascript://…" coming from Semaphore would otherwise be rendered as a link).
        return Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp) ? url : null;
    }

    /// <summary>Displayed text of the client's address: without the scheme or the trailing slash ("bmartin.example.com").</summary>
    public static string ShortUrl(string url)
    {
        ArgumentNullException.ThrowIfNull(url);
        var index = url.IndexOf("://", StringComparison.Ordinal);
        var text = index >= 0 ? url[(index + 3)..] : url;
        return text.TrimEnd('/');
    }
}
