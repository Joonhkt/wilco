namespace Entities.Services;

/// <summary>When the script installs a package: when the script is installed and updated, or only when a command needs it.</summary>
public enum NodeSshInstall
{
    /// <summary>Installed once per script version (at the "check" that follows its installation or replacement), if it is missing.</summary>
    WithScript,

    /// <summary>Installed by the command that uses it, on the first call (iperf3, Prometheus exporter).</summary>
    OnDemand
}

/// <summary>A tool the script calls, and the Debian package that provides it; <paramref name="Tools" />: one is enough (traceroute, mtr or tracepath).</summary>
public sealed record NodeSshDependency(string Package, IReadOnlyList<string> Tools, IReadOnlyList<NodeSshCommand> UsedBy, NodeSshInstall Install);

/// <summary>
///     The script installs what it needs by itself, without anyone having to do it on the node ("iostat absent" must no longer
///     exist). <see cref="Dependencies" /> repeats the script's own list (kept equal by a test) for the
///     description of what the script does (<see cref="NodeSshCatalog" />). At the "check" that follows the installation
///     or replacement of the script, once per version (marker /etc/wilco-maint/deps-&lt;version&gt;), the missing packages are
///     installed by <c>apt-get install -y --no-install-recommends</c>, logged in /etc/wilco-maint/deps.log and in syslog. A failure
///     stops nothing: its reason is kept (/etc/wilco-maint/deps-failed, "packages: reason"), then read by "disk-io"
///     ("iostat-failed: ") and by the script update. Everything sent to the node is pure ASCII. The installation runs in a detached
///     systemd unit (wilco-deps, "deps=started") and no longer blocks the script update; man page index suspended during the
///     installation, a timeout per step, dpkg --configure -a after a timeout.
/// </summary>
public static partial class NodeSshRules
{
    /// <summary>First version of the script that installs its dependencies.</summary>
    public const int DependenciesSince = 31;

    /// <summary>The tools called by the script that are not always there, and their package. A single list: script, description and tests read it.</summary>
    public static IReadOnlyList<NodeSshDependency> Dependencies { get; } =
    [
        new("sysstat", ["iostat"], [NodeSshCommand.DiskIo], NodeSshInstall.WithScript),
        new("traceroute", ["traceroute", "mtr", "tracepath"], [NodeSshCommand.Route], NodeSshInstall.WithScript),
        new("curl", ["curl", "wget"], [NodeSshCommand.Listen, NodeSshCommand.HelperScript], NodeSshInstall.WithScript),
        new("iputils-ping", ["ping"], [NodeSshCommand.JoinFacts, NodeSshCommand.HostFacts], NodeSshInstall.WithScript),
        new("iperf3", ["iperf3"], [NodeSshCommand.IperfServer, NodeSshCommand.Iperf], NodeSshInstall.OnDemand),
        new("prometheus-node-exporter", ["prometheus-node-exporter"], [NodeSshCommand.Exporter], NodeSshInstall.OnDemand)
    ];

    /// <summary>
    ///     What the script said about the dependencies in the output of a "check", a "self-update" or "facts": the installed packages
    ///     ("deps=installed sysstat"), those being installed ("deps=started sysstat" or "deps=running", possibly with an empty list)
    ///     and the reason of a failure ("deps-failed=sysstat: E: …"); null for what was not said.
    /// </summary>
    public static (string? Installed, string? Running, string? Failed) ParseDependencies(string? output)
    {
        string? installed = null, running = null, failed = null;
        foreach (var line in (output ?? "").Replace("\r", "", StringComparison.Ordinal).Split('\n'))
        {
            if (line.StartsWith("deps=installed ", StringComparison.Ordinal) && line["deps=installed ".Length..].Trim() is { Length: > 0 } packages)
                installed = packages;
            else if (DependenciesRunning(line) is { } pending)
                running = pending;
            else if (line.StartsWith("deps-failed=", StringComparison.Ordinal) && line["deps-failed=".Length..].Trim() is { Length: > 0 } reason)
                failed = reason;
        }

        return (installed, running, failed);
    }

    /// <summary>"deps=started packages" or "deps=running [packages]": the packages (empty if not given); null for another line.</summary>
    private static string? DependenciesRunning(string line)
    {
        foreach (var prefix in (ReadOnlySpan<string>)["deps=started", "deps=running"])
            if (line.StartsWith(prefix, StringComparison.Ordinal) && (line.Length == prefix.Length || line[prefix.Length] == ' '))
                return line[prefix.Length..].Trim();
        return null;
    }
}
