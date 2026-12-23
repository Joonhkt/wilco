namespace Entities.Services;

/// <summary>
///     Commands run over SSH on a firewall (pure core, tested): read only, fixed arguments, nothing else is accepted by the transport.
///     A non-root account reads strongSwan through "sudo -n" (without password, for these commands only).
/// </summary>
public static class FirewallCommands
{
    public const string SwanctlSas = "swanctl --list-sas";
    public const string SwanctlConns = "swanctl --list-conns";
    public const string StatusAll = "ipsec statusall";

    /// <summary>Established TCP connections (links between services): conntrack, read only.</summary>
    public const string Conntrack = "conntrack -L -p tcp --state ESTABLISHED";

    private const string SudoPrefix = "sudo -n ";

    /// <summary>All allowed commands, with and without sudo.</summary>
    public static IReadOnlyList<string> All { get; } =
        [SwanctlSas, SudoPrefix + SwanctlSas, SwanctlConns, SudoPrefix + SwanctlConns, StatusAll, SudoPrefix + StatusAll, Conntrack, SudoPrefix + Conntrack];

    public static string Sudo(string command) => SudoPrefix + command;

    public static bool IsAllowed(string command) => All.Contains(command, StringComparer.Ordinal);

    /// <summary>Does the output say that the command is missing or that rights are missing (rather than no tunnel)?</summary>
    public static bool Refused(int exit, string output) =>
        exit != 0 || output.Contains("command not found", StringComparison.OrdinalIgnoreCase) || output.Contains("permission denied", StringComparison.OrdinalIgnoreCase)
        || output.Contains("connecting to 'unix:", StringComparison.OrdinalIgnoreCase) || output.Contains("a password is required", StringComparison.OrdinalIgnoreCase);
}
