using System.Text.RegularExpressions;

namespace Entities.Validation;

internal static partial class RegexPatterns
{
    /// <summary>Source or destination of a rule: addresses, networks, ranges, aliases (dc/name) and lists (+name), comma-separated.</summary>
    [GeneratedRegex(@"^[A-Za-z0-9.:/,+_\-]{1,512}\z")]
    internal static partial Regex FirewallAddress();

    /// <summary>Protocol of a rule: name (tcp, udp, icmp…) or number.</summary>
    [GeneratedRegex("^[a-z0-9-]{1,16}\\z")]
    internal static partial Regex FirewallProto();

    /// <summary>Ports of a rule: numbers, "a:b" ranges and service names, comma-separated.</summary>
    [GeneratedRegex("^[a-z0-9]+(:[0-9]+)?(,[a-z0-9]+(:[0-9]+)?){0,31}\\z")]
    internal static partial Regex FirewallPorts();

    /// <summary>Network interface (vmbr0, eno1…).</summary>
    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._-]{0,19}\\z")]
    internal static partial Regex FirewallIface();

    /// <summary>Name of an address list, of an alias or of a security group (Proxmox rule).</summary>
    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_-]{1,63}\\z")]
    internal static partial Regex FirewallName();
}
