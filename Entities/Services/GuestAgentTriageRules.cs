using Entities.Localization;
using Entities.Models;

namespace Entities.Services;

/// <summary>What the "Guest agent" tool says when no VM needs handling.</summary>
public enum GuestAgentEmptyVerdict
{
    /// <summary>No datacenter configured.</summary>
    NoDatacenter,

    /// <summary>All datacenters were read: every running VM has an agent that answers.</summary>
    AllRead,

    /// <summary>Only some datacenters were read: we only speak about those.</summary>
    SomeRead,

    /// <summary>No datacenter could be read: nothing to assert.</summary>
    NoneRead
}

/// <summary>A QEMU VM without an answering guest agent, as shown by the "Guest agent" tool.</summary>
public sealed record GuestAgentRow(string DatacenterId, string DatacenterName, int VmId, string Name, string Node, string Group, string? OsType,
    string? OsName, string? OsLabel, string? Client, DateTimeOffset? ReadAt)
{
    /// <summary>System family (Proxmox ostype, then the name read by the agent if it already was).</summary>
    public OsFamily Family => OsFamilies.Of(OsType, OsName);

    /// <summary>Key of a row in the selection: "datacenter/VMID".</summary>
    public string Key => $"{DatacenterId}/{VmId}";
}

/// <summary>Agent installation procedure for a system: a title, readable steps, and the command to copy if there is one.</summary>
public sealed record AgentInstallGuide(string Title, IReadOnlyList<string> Steps, string? Command);

/// <summary>
///     "Guest agent" tool (all VMs that do not have the qemu-guest-agent): sorts the QEMU VMs according to the last reading of the Network
///     report ("agent" option of the configuration, addresses read by the agent), without any extra call to Proxmox. Pure core, tested.
/// </summary>
public static class GuestAgentTriageRules
{
    /// <summary>"agent" option disabled in the VM configuration.</summary>
    public const string Absent = "absent";

    /// <summary>Running VM, option enabled, but the agent does not answer (not installed, service stopped, commands blocked).</summary>
    public const string Silent = "muet";

    /// <summary>Stopped VM, option enabled: there is no way to know whether the agent answers.</summary>
    public const string Stopped = "arretee";

    /// <summary>The three groups in the order shown on screen.</summary>
    public static IReadOnlyList<string> Groups { get; } = [Absent, Silent, Stopped];

    /// <summary>
    ///     Group of a VM read by the Network report; null for a container, an unreadable configuration, or a running VM whose agent answers. A
    ///     disabled option takes precedence over the VM state.
    /// </summary>
    public static string? Group(NetworkGuestFacts guest)
    {
        ArgumentNullException.ThrowIfNull(guest);
        if (guest.Type != GuestType.Qemu || guest.ConfigUnread || guest.Agent is null)
            return null;
        if (guest.Agent == false)
            return Absent;
        return !guest.Running ? Stopped : guest.AgentSilent ? Silent : null;
    }

    /// <summary>VMs to handle in a datacenter (last reading of the Network report), in group order then VMID order.</summary>
    public static IReadOnlyList<GuestAgentStateDto> Triage(NetworkDatacenterFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        return [.. facts.Guests.Select(g => (g.VmId, Group: Group(g))).Where(g => g.Group is not null)
            .OrderBy(g => Groups.ToList().IndexOf(g.Group!)).ThenBy(g => g.VmId).Select(g => new GuestAgentStateDto(g.VmId, g.Group!))];
    }

    /// <summary>
    ///     Rows of the tool for a datacenter: the inventory VMs (templates and containers excluded) that have a state in the reading. A VM that
    ///     the inventory no longer shows (deleted since) has no row.
    /// </summary>
    public static IReadOnlyList<GuestAgentRow> Rows(IEnumerable<GuestSummary> guests, string datacenterId, GuestAgentTriageDto read)
    {
        ArgumentNullException.ThrowIfNull(guests);
        ArgumentNullException.ThrowIfNull(read);
        var states = read.Guests.ToDictionary(s => s.VmId, s => s.Group);
        return [.. guests.Where(g => g.DatacenterId == datacenterId && g.Type == GuestType.Qemu && !g.IsTemplate && states.ContainsKey(g.VmId))
            .Select(g => new GuestAgentRow(g.DatacenterId, g.DatacenterName, g.VmId, g.Name, g.Node, states[g.VmId], g.OsType, g.OsName, g.OsLabel, string.IsNullOrWhiteSpace(g.Pool) ? null : g.Pool, read.ReadAt))];
    }

    /// <summary>Rows of a group, by datacenter then by name.</summary>
    public static IReadOnlyList<GuestAgentRow> OfGroup(IEnumerable<GuestAgentRow> rows, string group) =>
        [.. rows.Where(r => r.Group == group).OrderBy(r => r.DatacenterName, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(r => r.VmId)];

    /// <summary>
    ///     Filters of the tool (checklists: empty = all): datacenters, systems (<see cref="OsFamilies.Label" />) and customers (pool; the value
    ///     <see cref="NoClient" /> means the VMs without a pool).
    /// </summary>
    public static IReadOnlyList<GuestAgentRow> Filter(IEnumerable<GuestAgentRow> rows, IReadOnlySet<string> datacenters, IReadOnlySet<string> systems,
        IReadOnlySet<string> clients)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(datacenters);
        ArgumentNullException.ThrowIfNull(systems);
        ArgumentNullException.ThrowIfNull(clients);
        return [.. rows.Where(r => (datacenters.Count == 0 || datacenters.Contains(r.DatacenterId))
                                   && (systems.Count == 0 || systems.Contains(SystemOf(r)))
                                   && (clients.Count == 0 || clients.Contains(r.Client ?? NoClient)))];
    }

    /// <summary>Value of the customer filter for a VM without a pool.</summary>
    public const string NoClient = "";

    /// <summary>System of a row, as the filter lists it ("Debian", "Windows"…).</summary>
    public static string SystemOf(GuestAgentRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return OsFamilies.Label(row.Family);
    }

    /// <summary>Rows on which "Enable the agent" acts: the option is disabled (enabling an already enabled agent would change nothing).</summary>
    public static IReadOnlyList<GuestAgentRow> Enableable(IEnumerable<GuestAgentRow> rows) => [.. rows.Where(r => r.Group == Absent)];

    /// <summary>
    ///     Agent installation procedures offered for a system: that of its distribution; for an unspecified Linux or an unknown system, the
    ///     Debian and Red Hat families, then Windows.
    /// </summary>
    public static IReadOnlyList<AgentInstallGuide> GuidesFor(OsFamily family) => family switch
    {
        OsFamily.Windows => [Windows()],
        OsFamily.Debian or OsFamily.Ubuntu => [Debian()],
        OsFamily.Alma or OsFamily.Rocky or OsFamily.Rhel or OsFamily.Fedora => [RedHat()],
        OsFamily.Alpine => [Alpine()],
        OsFamily.Arch => [Arch()],
        OsFamily.OpenSuse => [OpenSuse()],
        OsFamily.FreeBsd => [FreeBsd()],
        OsFamily.Proxmox or OsFamily.TrueNas or OsFamily.PfSense or OsFamily.OpnSense => [Appliance(family)],
        _ => [Debian(), RedHat(), Windows()]
    };

    private const string _Enable = "sudo systemctl enable --now qemu-guest-agent";

    private static AgentInstallGuide Debian() => new(Text.T("Debian, Ubuntu"),
        [Text.T("Dans la VM, en root : installer le paquet puis démarrer le service.")], $"sudo apt update && sudo apt install -y qemu-guest-agent && {_Enable}");

    private static AgentInstallGuide RedHat() => new(Text.T("Alma, Rocky, RHEL, Fedora"),
        [Text.T("Dans la VM, en root : installer le paquet puis démarrer le service."),
         Text.T("Sur Alma, Rocky et RHEL, l'agent bloque guest-exec d'office : la fiche de la VM propose la commande qui le débloque.")],
        $"sudo dnf install -y qemu-guest-agent && {_Enable}");

    private static AgentInstallGuide Alpine() => new(Text.T("Alpine"), [Text.T("Dans la VM, en root : installer le paquet puis démarrer le service.")],
        "apk add qemu-guest-agent && rc-update add qemu-guest-agent && rc-service qemu-guest-agent start");

    private static AgentInstallGuide Arch() => new(Text.T("Arch"), [Text.T("Dans la VM, en root : installer le paquet puis démarrer le service.")],
        "sudo pacman -S --noconfirm qemu-guest-agent && sudo systemctl enable --now qemu-guest-agent");

    private static AgentInstallGuide OpenSuse() => new(Text.T("openSUSE"), [Text.T("Dans la VM, en root : installer le paquet puis démarrer le service.")],
        "sudo zypper install -y qemu-guest-agent && sudo systemctl enable --now qemu-guest-agent");

    private static AgentInstallGuide FreeBsd() => new(Text.T("FreeBSD"), [Text.T("Dans la VM, en root : installer le paquet, l'activer au démarrage et le lancer.")],
        "pkg install -y qemu-guest-agent && sysrc qemu_guest_agent_enable=YES && service qemu-guest-agent start");

    private static AgentInstallGuide Windows() => new(Text.T("Windows"),
        [Text.T("Brancher l'ISO virtio-win (stockage ISO du datacenter) sur le lecteur CD de la VM."),
         Text.T("Dans la VM : lancer virtio-win-guest-tools.exe (ou guest-agent\\qemu-ga-x86_64.msi) et suivre l'assistant."),
         Text.T("Vérifier que le service « QEMU Guest Agent » est démarré (services.msc).")],
        null);

    private static AgentInstallGuide Appliance(OsFamily family) => new(OsFamilies.Label(family),
        [Text.T("Ce système a sa propre procédure : voir sa documentation pour le paquet « qemu-guest-agent » (ou son équivalent).")], null);

    /// <summary>The group in French for a section header.</summary>
    public static string GroupTitle(string group) => group switch
    {
        Absent => Text.T("Agent absent de la configuration"),
        Silent => Text.T("Activé mais ne répond pas"),
        _ => Text.T("Arrêtée : inconnu")
    };

    /// <summary>What the group means, and what to do, in one sentence.</summary>
    public static string GroupHint(string group) => group switch
    {
        Absent => Text.T("L'option « agent » est désactivée : Proxmox ne parle pas à la VM. L'activer est un changement de configuration (la VM doit être arrêtée puis démarrée pour en profiter), puis il reste à installer l'agent dans la VM."),
        Silent => Text.T("L'option est activée mais l'agent ne répond pas : il n'est pas installé dans la VM, son service est arrêté, ou le système n'a pas fini de démarrer."),
        _ => Text.T("La VM est arrêtée : sa réponse est inconnue. Démarrée, elle passera dans l'un des autres groupes ou disparaîtra de la liste.")
    };

    /// <summary>Verdict of an empty list: does not declare healthy the VMs of a datacenter that could not be read.</summary>
    public static GuestAgentEmptyVerdict EmptyVerdict(int datacenters, int failed) =>
        datacenters == 0 ? GuestAgentEmptyVerdict.NoDatacenter
        : failed <= 0 ? GuestAgentEmptyVerdict.AllRead
        : failed >= datacenters ? GuestAgentEmptyVerdict.NoneRead
        : GuestAgentEmptyVerdict.SomeRead;
}
