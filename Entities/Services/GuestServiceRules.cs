using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>A service held by a VM, for the "by service" view: datacenter, VM, service.</summary>
public sealed record GuestServiceUse(string DatacenterId, string DatacenterName, GuestServicesDto Guest, GuestServiceDto Service);

/// <summary>
///     A same service (family, name, protocol, port) and the VMs holding it: one line of the "by service" view, flags merged (at least one
///     VM to check, exposed, new; all monitored).
/// </summary>
public sealed record GuestServiceGroup(GuestServiceFamily Family, GuestServiceKind Kind, string Name, string Sub, int Port, IReadOnlyList<GuestServiceUse> Uses)
{
    public bool Review => Uses.Any(u => u.Service.Review);
    public bool Exposed => Uses.Any(u => u.Service.Exposed);
    public bool New => Uses.Any(u => u.Service.New);
    public bool Monitored => Uses.Count > 0 && Uses.All(u => u.Service.Monitored);
}

/// <summary>Figures of the Services page: services, VMs read out of the running VMs, to check, exposed, new, gone.</summary>
public sealed record GuestServicesSummary(int Services, int Read, int Running, int Review, int Exposed, int New, int Gone);

/// <summary>
///     Services of a VM (read on the node, recognized and classified): listening ports read in the VM ("listen" of the SSH key script),
///     recognized by their program then their port (plain name, family, protocol), what helps reading them (open to the whole network, to
///     check, exposed), the action of each one (open, copy the command, .rdp file). Pure core, tested.
/// </summary>
public static partial class GuestServiceRules
{
    /// <summary>Recognized service: kind (null: that of the port), family (null: that of the kind), plain name, protocol.</summary>
    private sealed record Known(GuestServiceKind? Kind, GuestServiceFamily? Family, string Name, string? Protocol = null);

    private static readonly IReadOnlyDictionary<int, Known> _Ports = new Dictionary<int, Known>
    {
        [21] = new(GuestServiceKind.Other, GuestServiceFamily.Files, "FTP"),
        [22] = new(GuestServiceKind.Ssh, GuestServiceFamily.Remote, "SSH"),
        [25] = new(GuestServiceKind.Other, GuestServiceFamily.Other, "Messagerie", "SMTP"),
        [53] = new(GuestServiceKind.Other, GuestServiceFamily.Other, "DNS"),
        [80] = new(GuestServiceKind.Web, GuestServiceFamily.Web, "Site web"),
        [110] = new(GuestServiceKind.Other, GuestServiceFamily.Other, "Messagerie", "POP3"),
        [143] = new(GuestServiceKind.Other, GuestServiceFamily.Other, "Messagerie", "IMAP"),
        [389] = new(GuestServiceKind.Other, GuestServiceFamily.Other, "Annuaire", "LDAP"),
        [443] = new(GuestServiceKind.Web, GuestServiceFamily.Web, "Site web"),
        [445] = new(GuestServiceKind.Smb, GuestServiceFamily.Files, "Partage Windows", "SMB"),
        [465] = new(GuestServiceKind.Other, GuestServiceFamily.Other, "Messagerie", "SMTP"),
        [587] = new(GuestServiceKind.Other, GuestServiceFamily.Other, "Messagerie", "SMTP"),
        [636] = new(GuestServiceKind.Other, GuestServiceFamily.Other, "Annuaire", "LDAPS"),
        [993] = new(GuestServiceKind.Other, GuestServiceFamily.Other, "Messagerie", "IMAPS"),
        [1433] = new(GuestServiceKind.Database, GuestServiceFamily.Data, "SQL Server"),
        [1521] = new(GuestServiceKind.Database, GuestServiceFamily.Data, "Oracle"),
        [2049] = new(GuestServiceKind.Other, GuestServiceFamily.Files, "Partage NFS", "NFS"),
        [3306] = new(GuestServiceKind.Database, GuestServiceFamily.Data, "MySQL"),
        [3389] = new(GuestServiceKind.Rdp, GuestServiceFamily.Remote, "Bureau à distance", "RDP"),
        [5201] = new(GuestServiceKind.Other, GuestServiceFamily.Other, "Test de débit"),
        [5432] = new(GuestServiceKind.Database, GuestServiceFamily.Data, "PostgreSQL"),
        [5672] = new(GuestServiceKind.Other, GuestServiceFamily.Other, "RabbitMQ", "AMQP"),
        [5900] = new(GuestServiceKind.Other, GuestServiceFamily.Remote, "Console VNC", "VNC"),
        [5985] = new(GuestServiceKind.WinRm, GuestServiceFamily.Remote, "PowerShell à distance", "WinRM"),
        [5986] = new(GuestServiceKind.WinRm, GuestServiceFamily.Remote, "PowerShell à distance", "WinRM"),
        [6379] = new(GuestServiceKind.Database, GuestServiceFamily.Data, "Redis"),
        // Proxmox (a PBS in a VM): "ss" only shows 15 characters of the program ("proxmox-backup-").
        [8006] = new(GuestServiceKind.Other, GuestServiceFamily.Other, "Proxmox VE"),
        [8007] = new(GuestServiceKind.Other, GuestServiceFamily.Other, "Proxmox Backup"),
        [8080] = new(GuestServiceKind.Web, GuestServiceFamily.Web, "Site web"),
        [8443] = new(GuestServiceKind.Web, GuestServiceFamily.Web, "Site web"),
        [9100] = new(GuestServiceKind.Other, GuestServiceFamily.Other, "Exporteur Prometheus"),
        [9200] = new(GuestServiceKind.Database, GuestServiceFamily.Data, "Elasticsearch"),
        [10050] = new(GuestServiceKind.Other, GuestServiceFamily.Other, "Agent Zabbix"),
        [11211] = new(GuestServiceKind.Database, GuestServiceFamily.Data, "Memcached"),
        [27017] = new(GuestServiceKind.Database, GuestServiceFamily.Data, "MongoDB")
    };

    // Program → service: it wins over the port ("nginx" on 8081, "postmaster" on 5433); null kind: that of the port.
    private static readonly IReadOnlyDictionary<string, Known> _Programs = new Dictionary<string, Known>(StringComparer.OrdinalIgnoreCase)
    {
        ["sshd"] = new(GuestServiceKind.Ssh, GuestServiceFamily.Remote, "SSH"),
        ["nginx"] = new(GuestServiceKind.Web, GuestServiceFamily.Web, "nginx"),
        ["apache2"] = new(GuestServiceKind.Web, GuestServiceFamily.Web, "Apache"),
        ["httpd"] = new(GuestServiceKind.Web, GuestServiceFamily.Web, "Apache"),
        ["caddy"] = new(GuestServiceKind.Web, GuestServiceFamily.Web, "Caddy"),
        ["traefik"] = new(GuestServiceKind.Web, GuestServiceFamily.Web, "Traefik"),
        ["haproxy"] = new(GuestServiceKind.Web, GuestServiceFamily.Web, "HAProxy"),
        ["lighttpd"] = new(GuestServiceKind.Web, GuestServiceFamily.Web, "lighttpd"),
        ["w3wp"] = new(GuestServiceKind.Web, GuestServiceFamily.Web, "IIS"),
        ["php-fpm"] = new(GuestServiceKind.Web, GuestServiceFamily.Web, "PHP"),
        ["grafana"] = new(GuestServiceKind.Web, GuestServiceFamily.Web, "Grafana"),
        ["grafana-server"] = new(GuestServiceKind.Web, GuestServiceFamily.Web, "Grafana"),
        ["prometheus"] = new(GuestServiceKind.Web, GuestServiceFamily.Web, "Prometheus"),
        ["docker-proxy"] = new(null, null, "Conteneur Docker"),
        ["java"] = new(null, null, "Java"),
        ["node"] = new(null, null, "Node.js"),
        ["python"] = new(null, null, "Python"),
        ["python3"] = new(null, null, "Python"),
        ["dotnet"] = new(null, null, ".NET"),
        ["postgres"] = new(GuestServiceKind.Database, GuestServiceFamily.Data, "PostgreSQL"),
        ["postmaster"] = new(GuestServiceKind.Database, GuestServiceFamily.Data, "PostgreSQL"),
        ["mysqld"] = new(GuestServiceKind.Database, GuestServiceFamily.Data, "MySQL"),
        ["mariadbd"] = new(GuestServiceKind.Database, GuestServiceFamily.Data, "MariaDB"),
        ["redis-server"] = new(GuestServiceKind.Database, GuestServiceFamily.Data, "Redis"),
        ["mongod"] = new(GuestServiceKind.Database, GuestServiceFamily.Data, "MongoDB"),
        ["sqlservr"] = new(GuestServiceKind.Database, GuestServiceFamily.Data, "SQL Server"),
        ["memcached"] = new(GuestServiceKind.Database, GuestServiceFamily.Data, "Memcached"),
        ["iperf3"] = new(GuestServiceKind.Other, GuestServiceFamily.Other, "Test de débit"),
        ["smbd"] = new(GuestServiceKind.Smb, GuestServiceFamily.Files, "Partage Samba", "SMB"),
        ["vsftpd"] = new(GuestServiceKind.Other, GuestServiceFamily.Files, "FTP"),
        ["proftpd"] = new(GuestServiceKind.Other, GuestServiceFamily.Files, "FTP"),
        ["named"] = new(GuestServiceKind.Other, GuestServiceFamily.Other, "DNS"),
        ["dnsmasq"] = new(GuestServiceKind.Other, GuestServiceFamily.Other, "DNS"),
        ["zabbix_agentd"] = new(GuestServiceKind.Other, GuestServiceFamily.Other, "Agent Zabbix"),
        ["zabbix_agent2"] = new(GuestServiceKind.Other, GuestServiceFamily.Other, "Agent Zabbix"),
        ["node_exporter"] = new(GuestServiceKind.Other, GuestServiceFamily.Other, "Exporteur Prometheus"),
        ["xrdp"] = new(GuestServiceKind.Rdp, GuestServiceFamily.Remote, "Bureau à distance", "RDP")
    };

    // System programs (Windows mostly): their unknown ports are hidden, and they serve neither as a name nor as a detail. Under Linux, "ss"
    // truncates the name to 15 characters: "systemd-resolved" reads "systemd-resolve" there.
    private static readonly HashSet<string> _SystemPrograms = new(StringComparer.OrdinalIgnoreCase)
        { "System", "svchost", "lsass", "wininit", "services", "spoolsv", "rpcbind", "systemd", "systemd-resolved", "systemd-resolve" };

    // System ports, hidden even without a known program: portmapper, Windows RPC and NetBIOS.
    private static readonly HashSet<int> _SystemPorts = [111, 135, 139];

    // "All interfaces" listening addresses (ss, netstat, Windows).
    private static readonly HashSet<string> _Anywhere = new(StringComparer.Ordinal) { "", "0.0.0.0", "::", "*", "[::]" };

    /// <summary>
    ///     Address of the web links of a VM: the first private IPv4 (10/8, 172.16/12, 192.168/16); neither a public address, nor a loopback,
    ///     link-local or CGNAT one. Null: no link.
    /// </summary>
    public static string? ServiceAddress(IEnumerable<string> ips)
    {
        ArgumentNullException.ThrowIfNull(ips);
        return Ipv4s(ips).FirstOrDefault(ip => IsPrivate(ip.GetAddressBytes()))?.ToString();
    }

    /// <summary>
    ///     The reading of a VM was made with another address than its current ones, or without any (the VM did not give it): its web links lead
    ///     nowhere until it is read again. The addresses only count if they were read after the VM: older ones say nothing of its new address.
    /// </summary>
    public static bool AddressChanged(string known, DateTimeOffset readAt, IReadOnlyList<string> ips, DateTimeOffset? ipsReadAt) =>
        ipsReadAt > readAt && ServiceAddress(ips) is not null && Ipv4s(ips).All(ip => ip.ToString() != known);

    /// <summary>
    ///     Public address of a VM (exposure on the Internet): the first IPv4 that is neither private, nor loopback, link-local, CGNAT or
    ///     multicast; null otherwise.
    /// </summary>
    public static string? PublicAddress(IEnumerable<string> ips)
    {
        ArgumentNullException.ThrowIfNull(ips);
        return Ipv4s(ips).FirstOrDefault(ip => ip.GetAddressBytes() is var b && !IsPrivate(b) && b[0] is not (0 or 127) and < 224
                                                                && !(b[0] == 169 && b[1] == 254) && !(b[0] == 100 && b[1] is >= 64 and <= 127))?.ToString();
    }

    /// <summary>
    ///     Service reading enabled on this datacenter (setting "Services: datacenters read"): names or identifiers separated by commas, "*"
    ///     for all; empty: none.
    /// </summary>
    public static bool IsEnabled(string? setting, string datacenterId, string datacenterName) =>
        (setting ?? "").Split([',', ';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Any(v => v == "*" || string.Equals(v, datacenterId, StringComparison.OrdinalIgnoreCase)
                           || string.Equals(v, datacenterName, StringComparison.OrdinalIgnoreCase));

    /// <summary>The port usually serves HTTPS (443, 8443…): the address to open starts with https.</summary>
    public static bool TriesHttps(int port) => port is 443 or 8443 or 9443 or 4443;

    /// <summary>
    ///     Port shown: known (SSH, HTTPS…) or held by a known program, otherwise hidden if it is dynamic (49152 and above), a system one
    ///     (111, 135, 139) or held by a system program (svchost, rpcbind…).
    /// </summary>
    public static bool IsShown(GuestListener listener)
    {
        ArgumentNullException.ThrowIfNull(listener);
        return _Ports.ContainsKey(listener.Port)
               || (listener.Process is { } known && _Programs.ContainsKey(known))
               || (listener.Port < 49152 && !_SystemPorts.Contains(listener.Port) && !(listener.Process is { } process && _SystemPrograms.Contains(process)));
    }

    /// <summary>
    ///     Published port of a container without a web link (not recognized as web, or recognized by its image without an address): tried in
    ///     https then http to make a link of it.
    /// </summary>
    public static bool NeedsWebProbe(GuestServiceDto service)
    {
        ArgumentNullException.ThrowIfNull(service);
        return service is { Container: not null, Internal: false, Url: null };
    }

    /// <summary>The listening address means all interfaces (0.0.0.0, ::, *).</summary>
    public static bool ListensEverywhere(string? address) => _Anywhere.Contains((address ?? "").Trim());

    /// <summary>
    ///     A service recognized by its program then its port: plain name, kind, family, protocol, program as detail (unless it says nothing
    ///     more than the name), web address; open to the whole network, to check (database or cache open to the whole network), exposed
    ///     (the VM has a public address <paramref name="publicAddress" /> and the service listens on it).
    /// </summary>
    public static GuestServiceDto Describe(string? address, GuestListener listener, string? publicAddress = null)
    {
        ArgumentNullException.ThrowIfNull(listener);
        var program = listener.Process is { Length: > 0 } p && !_SystemPrograms.Contains(p) ? p : null;
        var byProgram = program is not null ? _Programs.GetValueOrDefault(program) : null;
        var byPort = _Ports.GetValueOrDefault(listener.Port);
        var kind = byProgram?.Kind ?? byPort?.Kind ?? GuestServiceKind.Other;
        var family = byProgram?.Family ?? (byProgram?.Kind is null ? byPort?.Family : null) ?? FamilyOf(kind);
        var name = byProgram?.Name ?? byPort?.Name ?? program ?? string.Format(CultureInfo.CurrentCulture, Messages.Services_Port, listener.Port);
        var https = TriesHttps(listener.Port);
        var protocol = kind == GuestServiceKind.Web ? https ? "HTTPS" : "HTTP" : byProgram?.Protocol ?? byPort?.Protocol;
        var everywhere = ListensEverywhere(listener.Address);
        return new GuestServiceDto
        {
            Port = listener.Port, Kind = kind, Family = family, Name = name, Protocol = protocol,
            Detail = program is null || string.Equals(program, name, StringComparison.OrdinalIgnoreCase) ? null : program,
            Url = kind == GuestServiceKind.Web && !string.IsNullOrEmpty(address) ? WebUrl(address, listener.Port, https) : null,
            AllInterfaces = everywhere,
            Review = family == GuestServiceFamily.Data && everywhere,
            Exposed = publicAddress is not null && (everywhere || listener.Address == publicAddress)
        };
    }

    /// <summary>Services of a VM: ports shown, recognized, in display order.</summary>
    public static IReadOnlyList<GuestServiceDto> Describe(string? address, IEnumerable<GuestListener> listeners, string? publicAddress = null) =>
        Order(listeners.Where(IsShown).Select(l => Describe(address, l, publicAddress)));

    /// <summary>Family of a kind: web, remote access (SSH, RDP, WinRM), data, files (SMB), others.</summary>
    public static GuestServiceFamily FamilyOf(GuestServiceKind kind) => kind switch
    {
        GuestServiceKind.Web => GuestServiceFamily.Web,
        GuestServiceKind.Ssh or GuestServiceKind.Rdp or GuestServiceKind.WinRm => GuestServiceFamily.Remote,
        GuestServiceKind.Database => GuestServiceFamily.Data,
        GuestServiceKind.Smb => GuestServiceFamily.Files,
        _ => GuestServiceFamily.Other
    };

    /// <summary>Line under the name: protocol, port, program ("HTTP · port 8080 · httpd", "port 22 · sshd").</summary>
    public static string Sub(GuestServiceDto service)
    {
        ArgumentNullException.ThrowIfNull(service);
        var port = string.Format(CultureInfo.CurrentCulture, Messages.Services_PortLower, service.Port);
        return string.Join(" · ", new[] { service.Protocol, port, service.Detail }.Where(t => !string.IsNullOrEmpty(t)));
    }

    /// <summary>Address of a web service: scheme, host (IPv6 in square brackets), port if it is not that of the scheme.</summary>
    public static string WebUrl(string address, int port, bool https)
    {
        var host = IPAddress.TryParse(address, out var ip) && ip.AddressFamily == AddressFamily.InterNetworkV6 ? $"[{ip}]" : address;
        var defaultPort = https ? 443 : 80;
        return $"{(https ? "https" : "http")}://{host}{(port == defaultPort ? "" : ":" + port.ToString(CultureInfo.InvariantCulture))}";
    }

    /// <summary>Address to copy ("198.51.100.21:5432", IPv6 in square brackets).</summary>
    public static string Endpoint(string address, int port) =>
        address.Contains(':', StringComparison.Ordinal) ? $"[{address}]:{port.ToString(CultureInfo.InvariantCulture)}" : $"{address}:{port.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>SSH user name safe to paste into a terminal: Unix account (letter or "_" first, then letters, digits, ".", "_", "-").</summary>
    public static bool IsSshUser(string? user) =>
        !string.IsNullOrEmpty(user) && Validation.RegexPatterns.SshUser().IsMatch(user);

    /// <summary>
    ///     What a click copies: the SSH command ("ssh root@192.0.2.211", "-p 2222" off port 22), the PowerShell session, the path of the
    ///     Windows share, otherwise the address and port; null without an address (RDP: .rdp file, <see cref="ClientAccessLinks.RdpFile" />).
    /// </summary>
    public static string? CopyText(GuestServiceDto service, string? address, string? sshUser)
    {
        ArgumentNullException.ThrowIfNull(service);
        if (string.IsNullOrWhiteSpace(address))
            return null;
        var user = IsSshUser(sshUser?.Trim()) ? sshUser!.Trim() + "@" : "";
        return service.Kind switch
        {
            GuestServiceKind.Ssh => $"ssh {user}{address}{(service.Port == 22 ? "" : " -p " + service.Port.ToString(CultureInfo.InvariantCulture))}",
            GuestServiceKind.WinRm => $"Enter-PSSession -ComputerName {address}{(service.Port == 5986 ? " -UseSSL" : "")}",
            GuestServiceKind.Smb => $@"\\{address}",
            _ => Endpoint(address, service.Port)
        };
    }

    /// <summary>Services in display order: by family (web, remote access, data, files, others), then by port.</summary>
    public static IReadOnlyList<GuestServiceDto> Order(IEnumerable<GuestServiceDto> services) =>
        [.. services.OrderBy(s => s.Family).ThenBy(s => s.Port)];

    /// <summary>
    ///     VMs read from a datacenter with their reachable services, for the Network report: the internal ports of containers are not listed
    ///     (as in the summaries), nor is a VM that only has such ports or an unreadable VM.
    /// </summary>
    public static IReadOnlyList<GuestServicesDto> NetworkListed(DatacenterServicesDto datacenter)
    {
        ArgumentNullException.ThrowIfNull(datacenter);
        return
        [
            .. datacenter.Guests.Where(g => g.Error is null)
                .Select(g => g with { Services = [.. g.Services.Where(s => !s.Internal)] })
                .Where(g => g.Services.Count > 0)
        ];
    }

    /// <summary>Number of services of each family, excluding internal container ports (breakdown of the Services tile).</summary>
    public static IReadOnlyDictionary<GuestServiceFamily, int> CountByFamily(IEnumerable<GuestServicesDto> guests)
    {
        var services = guests.SelectMany(g => g.Services).Where(s => !s.Internal).ToList();
        return Enum.GetValues<GuestServiceFamily>().ToDictionary(f => f, f => services.Count(s => s.Family == f));
    }

    /// <summary>
    ///     Filter of the Services page: chosen family (none: all), flag (to check, exposed, new), and search in the VM name, its address, the
    ///     port, the name, protocol and program of the service, ignoring case.
    /// </summary>
    public static bool Matches(GuestServicesDto guest, GuestServiceDto service, GuestServiceFamily? family, string? search,
        Func<GuestServiceDto, bool>? flag = null)
    {
        ArgumentNullException.ThrowIfNull(guest);
        ArgumentNullException.ThrowIfNull(service);
        if ((family is { } wanted && service.Family != wanted) || (flag is not null && !flag(service)))
            return false;
        var term = (search ?? "").Trim();
        return term.Length == 0
               || new[]
                   {
                       guest.Name, guest.Address, service.Port.ToString(CultureInfo.InvariantCulture), service.Name, service.Protocol ?? "", service.Detail ?? "",
                       service.Url ?? ""
                   }
                   .Any(text => text.Contains(term, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    ///     "By service" view: a same service (family, name, protocol, port) and the VMs holding it, by family then by name and port; VMs by
    ///     name.
    /// </summary>
    public static IReadOnlyList<GuestServiceGroup> ByService(IEnumerable<GuestServiceUse> uses) =>
    [
        .. uses.GroupBy(u => (u.Service.Family, u.Service.Name, u.Service.Protocol, u.Service.Port))
            .Select(g =>
            {
                var first = g.First().Service;
                return new GuestServiceGroup(g.Key.Family, first.Kind, g.Key.Name, Sub(first), g.Key.Port,
                    [.. g.OrderBy(u => u.Guest.Name, StringComparer.OrdinalIgnoreCase)]);
            })
            .OrderBy(g => g.Family).ThenBy(g => g.Name, StringComparer.OrdinalIgnoreCase).ThenBy(g => g.Port)
    ];

    /// <summary>
    ///     Figures of the page: services (excluding internal container ports, which the cards do not show), VMs read (without error) out of
    ///     the running VMs, to check, exposed, new, gone.
    /// </summary>
    public static GuestServicesSummary Summarize(IEnumerable<DatacenterServicesDto> datacenters)
    {
        var list = datacenters.Where(d => d.Enabled).ToList();
        var guests = list.SelectMany(d => d.Guests).ToList();
        var services = guests.SelectMany(g => g.Services).Where(s => !s.Internal).ToList();
        return new GuestServicesSummary(services.Count, guests.Count(g => g.Error is null), list.Sum(d => d.Running), services.Count(s => s.Review),
            services.Count(s => s.Exposed), services.Count(s => s.New), guests.Sum(g => g.Gone.Count));
    }

    /// <summary>
    ///     New service: seen for the first time within the period (after <paramref name="from" />, at the latest <paramref name="to" />), and
    ///     after the first reading of the VM (a VM read for the first time has nothing "new").
    /// </summary>
    public static bool IsNew(DateTimeOffset firstSeen, DateTimeOffset guestFirstSeen, DateTimeOffset from, DateTimeOffset to) =>
        firstSeen > from && firstSeen <= to && firstSeen - guestFirstSeen > TimeSpan.FromMinutes(1);

    /// <summary>Service gone within the period: the reading that saw it absent (older line: its last reading) falls in it.</summary>
    public static bool IsGone(GuestServiceDto gone, DateTimeOffset from, DateTimeOffset to)
    {
        ArgumentNullException.ThrowIfNull(gone);
        return (gone.GoneAt ?? gone.LastSeen) is { } at && at > from && at <= to;
    }

    /// <summary>Reading of a VM over a period: its new services and the ones gone in the period, the other gone ones removed.</summary>
    public static GuestServicesDto ForPeriod(GuestServicesDto read, DateTimeOffset from, DateTimeOffset to)
    {
        ArgumentNullException.ThrowIfNull(read);
        return read with
        {
            Services = [.. read.Services.Select(s => s with { New = s.FirstSeen is { } seen && read.FirstRead is { } first && IsNew(seen, first, from, to) })],
            Gone = [.. read.Gone.Where(g => IsGone(g, from, to))],
            Error = ErrorInLanguage(read.Error)
        };
    }

    private static readonly string[] _ReadErrors =
    [
        nameof(Messages.Services_NoAgent), nameof(Messages.Services_ExecBlocked), nameof(Messages.Services_Unreadable), nameof(Messages.NodeSsh_NoKey),
        nameof(Messages.Software_Unreadable)
    ];

    /// <summary>
    ///     Reasons with values (the node, a version, a delay): recognized by their template in each language, the values taken as is
    ///     ("No maintenance SSH key", software not read: never in French in the English interface).
    /// </summary>
    private static readonly string[] _ReadErrorsWithValue =
        [
            nameof(Messages.NodeSsh_NotJoined), nameof(Messages.Software_ScriptOutdated), nameof(Messages.Software_PowerShellTimeout),
            nameof(Messages.Software_UnreadableOldScript)
        ];

    /// <summary>
    ///     Why the software read with the services is missing, null if it is read: node script older than software reading, PowerShell too
    ///     slow, or unreadable output; unreadable with a script older than wilco's, the reason says so (not just "Software unreadable" when
    ///     Health says the script is too old).
    /// </summary>
    public static string? SoftwareError(bool read, int? scriptVersion, bool timedOut, string node) =>
        read ? null
        : scriptVersion is { } old && old < NodeSshRules.SoftwareSince
            ? string.Format(CultureInfo.CurrentCulture, Messages.Software_ScriptOutdated, node, NodeSshRules.SoftwareSince)
        : timedOut ? string.Format(CultureInfo.CurrentCulture, Messages.Software_PowerShellTimeout, NodeSshRules.WindowsProbeSeconds)
        : scriptVersion is { } version && version < NodeSshRules.ScriptVersion
            ? string.Format(CultureInfo.CurrentCulture, Messages.Software_UnreadableOldScript, node, NodeScriptVersion.Text(version), NodeSshRules.ScriptVersionText)
        : Messages.Software_Unreadable;

    /// <summary>
    ///     Reason for a VM not read, in the viewer's language: the background pass writes it in the server's one (without this,
    ///     "Agent : exécution bloquée" in the English interface); another text (SSH error) stays as is.
    /// </summary>
    public static string? ErrorInLanguage(string? error)
    {
        if (error is null)
            return null;
        if (_ReadErrors.FirstOrDefault(key => Languages.Cultures.Any(c => Messages.ResourceManager.GetString(key, c) == error)) is { } known)
            return Messages.ResourceManager.GetString(known, CultureInfo.CurrentUICulture) ?? error;
        // "La clé SSH n'a pas encore été essayée sur {0}" written in English by the background pass, read in French.
        foreach (var key in _ReadErrorsWithValue)
        {
            foreach (var culture in Languages.Cultures)
            {
                if (Messages.ResourceManager.GetString(key, culture) is not { } template)
                    continue;
                var pattern = Placeholders().Replace(Regex.Escape(template), m => $"(?<v{m.Groups[1].Value}>.+?)");
                var match = Regex.Match(error, "^" + pattern + "$", RegexOptions.Singleline, TimeSpan.FromSeconds(1));
                if (!match.Success)
                    continue;
                var values = Enumerable.Range(0, 10).TakeWhile(i => match.Groups[$"v{i}"].Success).Select(i => (object?)match.Groups[$"v{i}"].Value).ToArray();
                return string.Format(CultureInfo.CurrentCulture, Messages.ResourceManager.GetString(key, CultureInfo.CurrentUICulture) ?? template, values);
            }
        }

        return error;
    }

    /// <summary>
    ///     Monitored: an Uptime Kuma probe targets the VM, by its exact name (a whole word of the probe name, or the host of its address and
    ///     its first word: "web-demo1.example.local"; a word followed by "-" or "_": "web-demo1-http") or by one of its addresses (host of the
    ///     probe's address). Never a piece of a word: a VM "db" is not monitored by the probe "mydb-prod".
    /// </summary>
    public static bool Monitored(IEnumerable<(string Name, string? Url)> monitors, string guestName, IEnumerable<string> addresses)
    {
        ArgumentNullException.ThrowIfNull(monitors);
        var ips = addresses.Where(a => a.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return monitors.Any(m =>
        {
            var host = Uri.TryCreate(m.Url, UriKind.Absolute, out var uri) ? uri.Host.Trim('[', ']') : null;
            if (host is not null && ips.Contains(host))
                return true;
            if (guestName.Length == 0)
                return false;
            return MonitorWords().Split(m.Name).Any(word => IsGuestWord(word, guestName))
                   || (host is not null && (string.Equals(host, guestName, StringComparison.OrdinalIgnoreCase)
                                            || host.StartsWith(guestName + ".", StringComparison.OrdinalIgnoreCase)));
        });
    }

    /// <summary>Word of a probe that names the VM: its exact name, or followed by "-" or "_" ("web-demo1-http", "web-demo1_ping").</summary>
    private static bool IsGuestWord(string word, string guestName) =>
        string.Equals(word, guestName, StringComparison.OrdinalIgnoreCase)
        || (word.Length > guestName.Length && word.StartsWith(guestName, StringComparison.OrdinalIgnoreCase) && word[guestName.Length] is '-' or '_');

    /// <summary>Separators of the words of a probe name ("Site web-demo1 (prod)"): everything but letters, digits, dash, dot and underscore.</summary>
    /// <summary>"{0}" of a template passed through Regex.Escape ("\{0}").</summary>
    [GeneratedRegex(@"\\\{(\d)}")]
    private static partial Regex Placeholders();

    [GeneratedRegex(@"[^\p{L}\p{N}\-_.]+", RegexOptions.CultureInvariant)]
    private static partial Regex MonitorWords();

    /// <summary>
    ///     Attention points of the Network report drawn from the services: a VM with a service exposed on the Internet (danger), a VM with a
    ///     database or a cache open to the whole network (warning); one line per VM, its services listed.
    /// </summary>
    public static IReadOnlyList<NetworkAttentionDto> Attention(IEnumerable<DatacenterServicesDto> datacenters)
    {
        var items = new List<NetworkAttentionDto>();
        foreach (var dc in datacenters.Where(d => d.Enabled))
        {
            foreach (var guest in dc.Guests.OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase))
            {
                string Names(IEnumerable<GuestServiceDto> services) =>
                    string.Join(", ", services.Select(s => $"{Text.T(s.Name)} ({s.Port.ToString(CultureInfo.InvariantCulture)})"));
                var exposed = guest.Services.Where(s => s.Exposed).ToList();
                if (exposed.Count > 0)
                {
                    items.Add(new NetworkAttentionDto
                    {
                        Level = NetworkAttentionLevel.Danger, Title = Messages.Network_Attention_ServiceExposed, DatacenterId = dc.DatacenterId, VmId = guest.VmId,
                        Text = string.Format(CultureInfo.CurrentCulture, Messages.Network_Attention_ServiceExposedText, guest.Name, Names(exposed))
                    });
                }

                var review = guest.Services.Where(s => s.Review && !s.Exposed).ToList();
                if (review.Count > 0)
                {
                    items.Add(new NetworkAttentionDto
                    {
                        Level = NetworkAttentionLevel.Warning, Title = Messages.Network_Attention_ServiceReview, DatacenterId = dc.DatacenterId, VmId = guest.VmId,
                        Text = string.Format(CultureInfo.CurrentCulture, Messages.Network_Attention_ServiceReviewText, guest.Name, Names(review))
                    });
                }
            }
        }

        return items;
    }

    /// <summary>Port that the service list hides based on its number alone (dynamic, or system: 111, 135, 139).</summary>
    public static bool IsHiddenPort(int port) => !_Ports.ContainsKey(port) && (port >= 49152 || _SystemPorts.Contains(port));

    /// <summary>
    ///     Port of a firewall rule ("443/tcp", "80,443/tcp") crossed with the services read from the VM: true if one of the ports listens
    ///     (shown list, or all listening ports read), false if none ("nobody listens": rule to clean up); null without a reading, in UDP, for
    ///     a range or an unreadable port, or when a requested port is one that the list hides and the raw reading was not done.
    /// </summary>
    public static bool? Listening(GuestServicesDto? read, string portText)
    {
        if (read is not { Error: null } || string.IsNullOrWhiteSpace(portText))
            return null;
        var text = portText.Trim();
        var slash = text.IndexOf('/', StringComparison.Ordinal);
        if (slash >= 0 && !text[(slash + 1)..].StartsWith("tcp", StringComparison.OrdinalIgnoreCase))
            return null;
        var ports = new List<int>();
        foreach (var part in (slash >= 0 ? text[..slash] : text).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (!int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var port))
                return null;
            ports.Add(port);
        }

        if (ports.Count == 0)
            return null;
        if (ports.Any(p => read.Services.Any(s => s.Port == p) || read.ListeningPorts.Contains(p)))
            return true;
        return read.ListeningPorts.Count == 0 && ports.Any(IsHiddenPort) ? null : false;
    }

    /// <summary>System in plain words: "AlmaLinux 9.8 (Olive Jaguar)" → "AlmaLinux 9.8"; otherwise the name and version; null without anything.</summary>
    public static string? OsName(string? prettyName, string? name, string? versionId)
    {
        var pretty = (prettyName ?? "").Trim();
        if (pretty.Length > 0)
            return pretty.IndexOf(" (", StringComparison.Ordinal) is > 0 and var cut ? pretty[..cut] : pretty;
        var text = $"{name} {versionId}".Trim();
        return text.Length == 0 ? null : text;
    }

    /// <summary>Full system, uncut ("Debian GNU/Linux 13 (trixie)", "Ubuntu 24.04.3 LTS"); otherwise the name and version; null without anything.</summary>
    public static string? OsFull(string? prettyName, string? name, string? version)
    {
        var pretty = (prettyName ?? "").Trim();
        if (pretty.Length > 0)
            return pretty;
        var text = $"{name} {version}".Trim();
        return text.Length == 0 ? null : text;
    }

    /// <summary>
    ///     Kernel read by the agent: "6.12.48+deb13-amd64"; Windows: version then build ("10.0.20348"). The processor follows ("· aarch64")
    ///     when it is read and is not x86_64. Null without anything read.
    /// </summary>
    public static string? Kernel(string? kernelRelease, string? kernelVersion, string? machine, bool isWindows)
    {
        var release = (kernelRelease ?? "").Trim();
        var version = (kernelVersion ?? "").Trim();
        var text = isWindows ? string.Join('.', new[] { version, release }.Where(x => x.Length > 0)) : release;
        if (text.Length == 0)
            return null;
        var arch = (machine ?? "").Trim();
        return arch.Length > 0 && !arch.Equals("x86_64", StringComparison.OrdinalIgnoreCase) ? $"{text} · {arch}" : text;
    }

    /// <summary>Text of a service on one line ("nginx · HTTPS · port 443").</summary>
    public static string Line(GuestServiceDto service)
    {
        ArgumentNullException.ThrowIfNull(service);
        return $"{Text.T(service.Name)} · {Sub(service)}";
    }

    private static IEnumerable<IPAddress> Ipv4s(IEnumerable<string> ips) =>
        ips.Select(raw => IPAddress.TryParse(raw.Split('/')[0].Trim(), out var ip) ? ip : null)
            .OfType<IPAddress>()
            .Where(ip => ip.AddressFamily == AddressFamily.InterNetwork);

    private static bool IsPrivate(byte[] b) => b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168);
}
