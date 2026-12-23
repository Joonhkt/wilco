using System.Globalization;
using System.Text;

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
///     exist). <see cref="Dependencies" /> is the only source: the script is generated from it (<see cref="DependencyChecks" />) and
///     the description of what the script does (<see cref="NodeSshCatalog" />) reads it. At the "check" that follows the installation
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

    /// <summary>Timeout of "apt-get update", in seconds (bound of the script).</summary>
    public const int DependenciesUpdateSeconds = 60;

    /// <summary>Timeout of the installation, in seconds (bound of the script).</summary>
    public const int DependenciesInstallSeconds = 240;

    /// <summary>Timeout of the "dpkg --configure -a" run after a timeout, in seconds (bound of the script).</summary>
    public const int DependenciesConfigureSeconds = 30;

    /// <summary>Maximum lifetime of the wilco-deps unit (safety net: each step already has its timeout), in seconds.</summary>
    public const int DependenciesUnitSeconds = DependenciesUpdateSeconds + DependenciesInstallSeconds + DependenciesConfigureSeconds + 60;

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

    /// <summary>The lines of the script that record the missing packages (one tool of the list is enough): "any_tool a b || missing=...".</summary>
    public static string DependencyChecks()
    {
        var text = new StringBuilder();
        foreach (var dependency in Dependencies.Where(d => d.Install == NodeSshInstall.WithScript))
            text.Append(CultureInfo.InvariantCulture, $"any_tool {string.Join(' ', dependency.Tools)} || missing=\"$missing {dependency.Package}\"\n");
        return text.ToString().TrimEnd('\n');
    }

    /// <summary>
    ///     Script functions, placed before the "case". A package that does not install leaves its reason (last "E: " line of apt,
    ///     otherwise the code) in deps-failed; retried at the next "self-update", or by deleting the deps-* markers. A "check" received
    ///     through the key installs nothing (read only); only installation and "self-update" set WILCO_MAINT_DEPS.
    ///     Messages in ASCII, without accents even in the comments.
    /// </summary>
    public const string DependencyFunctions =
        """
        # Tools the script needs, installed once per version (apt-get install -y --no-install-recommends), log in
        # $conf/deps.log and syslog; a failure is noted in $conf/deps-failed (reason) without stopping the command that triggered the installation.
        # The deps-<version> marker means "already tried"; "self-update" clears it, so updating the script starts the installation again.
        # The installation runs in a detached systemd unit (wilco-deps) and control is given back at once (deps=started);
        # already running: deps=running. In the unit: manual index (man-db) suspended during the installation and put back whatever
        # happens, each step bounded (timeout --kill-after: its whole group is stopped), then a bounded dpkg --configure -a after a
        # timeout: no package left half configured. The deps-<version> marker is set at the end of the unit. Without systemd: as before.
        any_tool() { for tool in "$@"; do if command -v "$tool" >/dev/null 2>&1; then return 0; fi; done; return 1; }
        deps_unit=wilco-deps.service
        mandb_flag=/var/lib/man-db/auto-update
        deps_missing() {
          missing=
          @DEPCHECKS@
        }
        deps_forget() { set +f; rm -f "$conf"/deps-[0-9]* "$conf/deps-failed"; set -f; }
        deps_state() {
          if command -v systemctl >/dev/null 2>&1 && systemctl is-active --quiet "$deps_unit"; then echo "deps=running"
          elif [ -s "$conf/deps-failed" ]; then echo "deps-failed=$(head -n 1 "$conf/deps-failed" | cut -c1-200)"; fi
          return 0
        }
        mandb_back() { if [ -e "$mandb_flag.wilco" ]; then mv -f "$mandb_flag.wilco" "$mandb_flag" || true; fi; return 0; }
        deps_detach() {
          # Outside the unit and with systemd: the installation goes to the background (code 0); otherwise (in the unit, no systemd, refused): code 1.
          [ -z "${WILCO_MAINT_DEPS_UNIT:-}" ] || return 1
          if [ ! -d /run/systemd/system ] || ! command -v systemd-run >/dev/null 2>&1; then return 1; fi
          if systemctl is-active --quiet "$deps_unit"; then echo "deps=running$missing"; return 0; fi
          systemctl reset-failed "$deps_unit" >/dev/null 2>&1 || true
          systemd-run --unit="$deps_unit" --collect --quiet --property=RuntimeMaxSec=@DEPSUNIT@ --setenv=WILCO_MAINT_DEPS_UNIT=1 \
            --setenv=DEBIAN_FRONTEND=noninteractive --setenv=SSH_ORIGINAL_COMMAND=check "$self" >/dev/null 2>&1 || return 1
          echo "deps=started$missing"
          return 0
        }
        deps_install() {
          deps_code=0
          if ! command -v apt-get >/dev/null 2>&1; then deps_code=127; return 0; fi
          # The man-db trigger rebuilds the manual index (several minutes on some nodes): suspended, put back at the end.
          mandb_back
          if [ -e "$mandb_flag" ]; then mv -f "$mandb_flag" "$mandb_flag.wilco" || true; fi
          trap 'mandb_back' EXIT
          trap 'mandb_back; exit 143' TERM HUP INT
          DEBIAN_FRONTEND=noninteractive timeout --kill-after=10 @DEPSUPDATE@ apt-get -o DPkg::Lock::Timeout=30 update -q >> "$deps_log" 2>&1 || true
          DEBIAN_FRONTEND=noninteractive timeout --kill-after=10 @DEPSINSTALL@ apt-get -o DPkg::Lock::Timeout=30 install -y -q --no-install-recommends $missing >> "$deps_log" 2>&1 || deps_code=$?
          if [ "$deps_code" -eq 124 ] || [ "$deps_code" -eq 137 ]; then
            echo "$(date '+%F %T') wilco-maint $version : delay exceeded, dpkg --configure -a" >> "$deps_log"
            DEBIAN_FRONTEND=noninteractive timeout --kill-after=5 @DEPSCONFIGURE@ dpkg --configure -a >> "$deps_log" 2>&1 || true
          fi
          mandb_back
          trap - EXIT TERM HUP INT
          return 0
        }
        deps_run() {
          # The tests that run the script on the development machine set WILCO_MAINT_NO_DEPS: no package is installed there.
          # An SSH session with a restricted key cannot set an environment variable: on a node, it is always empty.
          [ -z "${WILCO_MAINT_NO_DEPS:-}" ] || return 0
          [ ! -e "$conf/deps-$version" ] || return 0
          deps_missing
          mkdir -p "$conf"
          deps_forget
          if [ -z "$missing" ]; then : > "$conf/deps-$version"; return 0; fi
          if deps_detach; then return 0; fi
          deps_log="$conf/deps.log"
          echo "$(date '+%F %T') wilco-maint $version : installing$missing" >> "$deps_log"
          logger -t wilco-maint "installing$missing" >/dev/null 2>&1 || true
          deps_install
          wanted=$missing
          deps_missing
          : > "$conf/deps-$version"
          if [ "$deps_code" -eq 0 ] && [ -z "$missing" ]; then
            echo "$(date '+%F %T') wilco-maint $version : installed$wanted" >> "$deps_log"
            logger -t wilco-maint "installed$wanted" >/dev/null 2>&1 || true
            echo "deps=installed$wanted"
            return 0
          fi
          deps_reason=$(tail -n 40 "$deps_log" | grep '^E:' | tail -n 1 | cut -c1-200)
          [ -n "$deps_reason" ] || deps_reason="apt-get code $deps_code"
          echo "${wanted# }: $deps_reason" > "$conf/deps-failed"
          echo "$(date '+%F %T') wilco-maint $version : failed$wanted : $deps_reason" >> "$deps_log"
          logger -t wilco-maint "failed$wanted : $deps_reason" >/dev/null 2>&1 || true
          echo "deps-failed=${wanted# }: $deps_reason"
          return 0
        }
        """;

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

    /// <summary>Templates placed in the script.</summary>
    private static string WithDependencies(string script) => script
        .Replace("@DEPENDENCIES@", DependencyFunctions.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("@DEPCHECKS@", DependencyChecks().Replace("\n", "\n  ", StringComparison.Ordinal), StringComparison.Ordinal)
            .Replace("@DEPSUPDATE@", DependenciesUpdateSeconds.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("@DEPSINSTALL@", DependenciesInstallSeconds.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("@DEPSCONFIGURE@", DependenciesConfigureSeconds.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("@DEPSUNIT@", DependenciesUnitSeconds.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal), StringComparison.Ordinal);
}
