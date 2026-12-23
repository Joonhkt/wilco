using System.Globalization;
using System.Text.RegularExpressions;

namespace Wilco.FakePve;

/// <summary>Response of a command of the simulated SSH key: exit code and output.</summary>
internal sealed record FakeShellAnswer(int Exit, IReadOnlyList<string> Output)
{
    /// <summary>Error output (stderr): the qm message, in the real format.</summary>
    public IReadOnlyList<string> Errors { get; init; } = [];
}

/// <summary>
///     Network position of a simulated machine, for "route": administration network SiteNet(graine, 0).0/24 (one seed per fake datacenter),
///     its address SiteNet(graine, 0).{hôte}, gateway SiteNet(graine, 0).1 on vmbr0; rank of the node (traceroute tool and silent hops vary).
/// </summary>
internal sealed record FakeRouteSite(int Seed, int Host, int Rank);

/// <summary>
///     Simulated wilco-maint script of a node or a PBS (demo and tests of wilco), behaving like the real one: "check"
///     (version and host name), then "facts", "self-update" (new script on standard input, checked),
///     "governor &lt;nom&gt;" (kept across reboots) and "nag-remove" (idempotent), then "route" (traceroute, mtr
///     or tracepath depending on the node rank, output in the real format), then "client-ip" (wilco address). An unknown command, or one too recent for the installed version, or an
///     argument the script would refuse, is refused (code 2) as the script would. Update and HA maintenance remain played by
///     <see cref="FakePveState" /> (effect on the fake cluster).
/// </summary>
internal sealed partial class FakeNodeShell(string node, string product, int version, string governor, IReadOnlyList<string> governors, FakeRouteSite? site = null)
{
    private readonly FakeRouteSite _Site = site ?? new FakeRouteSite(1, 11, 0);

    private readonly Lock _Lock = new();
    private string _Governor = governor;
    private string? _BootGovernor;
    private bool _NagRemoved;
    private bool _DepsTried;

    public string Node { get; } = node;

    /// <summary>Version of the installed script (that of the options at first, then the one received by "self-update").</summary>
    public int Version { get; private set; } = version;

    /// <summary>Sysstat installed by the script (at the "check" following its installation or replacement), on a node that did not have it.</summary>
    public bool SysstatInstalled { get; private set; }

    /// <summary>
    ///     Tests: reason why the installation of the dependencies fails on this node (apt refuses); null: it succeeds. Said by
    ///     "deps-failed=" at "check", then by "iostat-failed:" in "disk-io".
    /// </summary>
    public string? DepsFailure { get; set; }

    /// <summary>The installation of the dependencies has been attempted by the script in place (once per version, redone by "self-update").</summary>
    public bool DepsTried
    {
        get
        {
            lock (_Lock)
                return _DepsTried;
        }
    }

    /// <summary>Script received by "self-update" (null as long as none has arrived): the fake Proxmox reads in it what would go into a VM.</summary>
    public string? Script { get; private set; }

    /// <summary>Number of "self-update" received: two commands sent together on an outdated script only send one.</summary>
    public int SelfUpdates { get; private set; }

    /// <summary>Trials: "self-update" refused by the script (code 3), nothing is replaced.</summary>
    public bool SelfUpdateFails { get; set; }

    public string Governor
    {
        get
        {
            lock (_Lock)
                return _Governor;
        }
    }

    public bool NagRemoved
    {
        get
        {
            lock (_Lock)
                return _NagRemoved;
        }
    }

    /// <summary>
    ///     Tests: commands this script does not know although it carries wilco's version (older content); refused (code 2)
    ///     until it is replaced by "self-update".
    /// </summary>
    public HashSet<string> Unknown { get; } = [];

    /// <summary>Script replaced by an older one on the node, without wilco knowing (retained version stale).</summary>
    public void Downgrade(int version) => Version = version;

    /// <summary>Package update: proxmox-widget-toolkit reinstalled, the nag banner comes back.</summary>
    public void ToolkitReinstalled()
    {
        lock (_Lock)
            _NagRemoved = false;
    }

    /// <summary>Reboot: the governor goes back to that of the service installed by the script, otherwise to the kernel's one.</summary>
    public void Rebooted(string kernelDefault)
    {
        lock (_Lock)
            _Governor = _BootGovernor ?? kernelDefault;
    }

    /// <summary>Plays a command of the script (line sent by the key: one word, at most one argument), with the standard input if any.</summary>
    public FakeShellAnswer Run(string? line, string? input)
    {
        var parts = (line ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var command = parts.Length > 0 ? parts[0] : "";
        var argument = parts.Length > 1 ? parts[1] : "";
        FakeShellAnswer Refused() => new(2, [$"commande refusée : {line}"]);
        if (parts.Length > 2 || (command == "check" && argument.Length > 0))
            return Refused();
        if (command == "check")
            return new FakeShellAnswer(0, [.. DependenciesLines(), .. CheckLines()]);
        // Address the key connects from ($SSH_CLIENT), that of wilco as seen by the demo VMs.
        if (command == "client-ip")
            return Version >= 11 && argument.Length == 0 ? new FakeShellAnswer(0, [$"client-ip={FakePveState.WilcoAddress}"]) : Refused();
        if (Version < (command == "route" ? 3 : 2) || (command is not ("governor" or "route") && argument.Length > 0))
            return Refused();
        if (command == "route")
            return Route(argument) ?? Refused();

        lock (_Lock)
        {
            switch (command)
            {
                case "facts":
                    return new FakeShellAnswer(0,
                    [
                        $"version={FakeScriptVersion.Text(Version)}", $"node={Node}", $"product={product}", $"governor={_Governor}", $"governors={string.Join(' ', governors)} ",
                        $"governor-boot={_BootGovernor}", $"nag={(_NagRemoved ? "removed" : "present")}"
                    ]);
                case "self-update":
                    if (SelfUpdateFails)
                        return new FakeShellAnswer(3, ["échec simulé : rien n'est remplacé"]);
                    if (input is null || !input.StartsWith("#!/bin/sh\n", StringComparison.Ordinal) || VersionRegex().Match(input) is not { Success: true } match)
                        return new FakeShellAnswer(3, ["script reçu invalide : rien n'est remplacé"]);
                    Version = FakeScriptVersion.Parse(match.Groups[1].Value) ?? 1;
                    Script = input;
                    _Content = ContentRegex().Match(input) is { Success: true } content ? content.Groups[1].Value : null;
                    Unknown.Clear();
                    SelfUpdates++;
                    _DepsTried = false;
                    return new FakeShellAnswer(0, [.. DependenciesLines(), .. CheckLines()]);
                case "governor":
                    if (argument.Length == 0 || !argument.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '_'))
                        return Refused();
                    if (!governors.Contains(argument, StringComparer.Ordinal))
                        return new FakeShellAnswer(3, [$"governor « {argument} » non proposé par {Node} (proposés : {string.Join(' ', governors)})"]);
                    _Governor = argument;
                    _BootGovernor = argument;
                    return new FakeShellAnswer(0, [$"governor={_Governor}"]);
                case "nag-remove":
                    _NagRemoved = true;
                    return new FakeShellAnswer(0, ["nag=removed"]);
                default:
                    return Refused();
            }
        }
    }

    /// <summary>
    ///     At "check", the script installs what it lacks, once (sysstat on the nodes that do not have it); on failure it says so
    ///     ("deps-failed=") without stopping anything. Must be called under the lock or alone: it takes it itself.
    /// </summary>
    private List<string> DependenciesLines()
    {
        lock (_Lock)
        {
            if (Version < NodeSshDependenciesSince || _DepsTried)
                return [];
            _DepsTried = true;
            if (!FakePveState.IostatMissingOn(Node) || SysstatInstalled)
                return [];
            if (DepsFailure is { } reason)
                return [$"deps-failed=sysstat: {reason}"];
            SysstatInstalled = true;
            return ["deps=installed sysstat"];
        }
    }

    /// <summary>First version of the script that installs its dependencies (that of <c>NodeSshRules.DependenciesSince</c>).</summary>
    private const int NodeSshDependenciesSince = 31;

    /// <summary>
    ///     "route sauts:attente:ip,ip…" checked as the script does (bounds, IPv4 without leading zero), then played: default route, and
    ///     for each target "ip route get" and a traceroute. Same network: one hop; other network of the datacenter: the gateway then the
    ///     target; elsewhere: the gateway, the tunnel (172.16.x.1), a silent hop on every other node, the other end of the tunnel, the target.
    /// </summary>
    private FakeShellAnswer? Route(string argument)
    {
        if (RouteRegex().Match(argument) is not { Success: true } match)
            return null;
        var hops = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
        var wait = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
        var targets = match.Groups[3].Value.Split(',');
        if (hops is < 1 or > 30 || wait is < 1 or > 5 || targets.Length > 16 || !targets.All(t => Ipv4Regex().IsMatch(t)))
            return null;

        var tool = (_Site.Rank % 4) switch { 1 => "tracepath", 2 => "mtr", _ => "traceroute" };
        var gateway = $"{FakePveState.SiteNet(_Site.Seed, 0)}.1";
        var address = $"{FakePveState.SiteNet(_Site.Seed, 0)}.{_Site.Host}";
        var output = new List<string> { $"tool={tool}", $"default=default via {gateway} dev vmbr0 proto kernel onlink" };
        foreach (var target in targets)
        {
            var octets = target.Split('.').Select(o => int.Parse(o, CultureInfo.InvariantCulture)).ToArray();
            var local = target.StartsWith(FakePveState.SiteNet(_Site.Seed, 0) + ".", StringComparison.Ordinal);
            output.Add($"trace={target}");
            output.Add(local ? $"via={target} dev vmbr0 src {address} uid 0" : $"via={target} via {gateway} dev vmbr0 src {address} uid 0");
            // Simulated path: (address, latency); null = silent hop.
            var path = new List<(string Ip, double Ms)?>();
            if (local)
                path.Add((target, 0.21 + _Site.Rank * 0.03));
            else if (SiteSeed(octets) == _Site.Seed)
                path.AddRange([(gateway, 0.38), (target, 0.62)]);
            else
            {
                var far = Math.Abs(SiteSeed(octets) - _Site.Seed) * 4.5 + 6.2 + _Site.Rank * 0.4;
                path.Add((gateway, 0.41 + _Site.Rank * 0.02));
                path.Add(($"172.16.{_Site.Seed}.1", 1.9));
                if (_Site.Rank % 2 == 1)
                    path.Add(null);
                path.Add(($"172.16.{SiteSeed(octets)}.1", far - 0.8));
                path.Add((target, far));
            }

            output.AddRange(tool switch
            {
                "tracepath" => Tracepath(path, hops),
                "mtr" => Mtr(path, hops),
                _ => Traceroute(target, path, hops)
            });
            output.Add($"trace-end={target}");
        }

        return new FakeShellAnswer(0, output);
    }

    // Seed of an address of the fake datacenters' plan (FakePveState.SiteNet: 10.0.1xx → 1, 172.(20 + seed) → seed; VM network 172.21 → 10,
    // its former rank), otherwise its second number.
    private static int SiteSeed(int[] octets) => octets switch
    {
        [10, 0, >= 100 and <= 199, _] => 1,
        [172, 21, _, _] => 10,
        [172, >= 22 and <= 31, _, _] => octets[1] - 20,
        _ => octets[1]
    };

    private static string Ms(double value) => value.ToString("0.000", CultureInfo.InvariantCulture);

    private static IEnumerable<string> Traceroute(string target, IReadOnlyList<(string Ip, double Ms)?> path, int hops)
    {
        yield return $"traceroute to {target} ({target}), {hops} hops max, 60 byte packets";
        for (var i = 0; i < Math.Min(hops, path.Count); i++)
            yield return path[i] is { } hop ? $"{i + 1,2}  {hop.Ip}  {Ms(hop.Ms)} ms" : $"{i + 1,2}  *";
    }

    private static IEnumerable<string> Tracepath(IReadOnlyList<(string Ip, double Ms)?> path, int hops)
    {
        yield return " 1?: [LOCALHOST]                      pmtu 1500";
        var shown = Math.Min(hops, path.Count);
        for (var i = 0; i < shown; i++)
        {
            var reached = i == path.Count - 1 ? " reached" : "";
            yield return path[i] is { } hop ? $"{i + 1,2}:  {hop.Ip,-48}{Ms(hop.Ms)}ms{reached}" : $"{i + 1,2}:  no reply";
        }

        yield return shown == path.Count ? $"     Resume: pmtu 1500 hops {shown} back {shown} " : "     Too many hops: pmtu 1500";
    }

    private IEnumerable<string> Mtr(IReadOnlyList<(string Ip, double Ms)?> path, int hops)
    {
        yield return "Start: 2026-10-06T10:00:00+0200";
        yield return $"HOST: {Node,-28}Loss%   Snt   Last   Avg  Best  Wrst StDev";
        for (var i = 0; i < Math.Min(hops, path.Count); i++)
        {
            if (path[i] is { } hop)
            {
                var ms = hop.Ms.ToString("0.0", CultureInfo.InvariantCulture);
                yield return $"{i + 1,3}.|-- {hop.Ip,-26}0.0%     1 {ms,6} {ms,5} {ms,5} {ms,5}   0.0";
            }
            else
                yield return $"{i + 1,3}.|-- {"???",-25}100.0     1    0.0   0.0   0.0   0.0   0.0";
        }
    }

    [GeneratedRegex(@"^# wilco-maint version=([0-9][0-9A-Za-z.-]*)$", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex VersionRegex();

    /// <summary>Content fingerprint carried by the received script ("content=…"), said again by "check" like the real script.</summary>
    [GeneratedRegex(@"^content=([0-9a-f]+)$", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex ContentRegex();

    private string? _Content;

    /// <summary>Response to "check": version and node, then the content fingerprint if the received script carries one.</summary>
    private string[] CheckLines() =>
        _Content is null ? [$"wilco-maint {FakeScriptVersion.Text(Version)} {Node}"] : [$"wilco-maint {FakeScriptVersion.Text(Version)} {Node}", $"script={_Content}"];

    /// <summary>Argument of "route": hops:wait:targets (the rest is checked afterwards, as in the script).</summary>
    [GeneratedRegex(@"^(\d{1,2}):(\d{1,2}):([0-9.,]+)$", RegexOptions.CultureInvariant)]
    private static partial Regex RouteRegex();

    [GeneratedRegex(@"^(25[0-5]|2[0-4][0-9]|1[0-9][0-9]|[1-9]?[0-9])(\.(25[0-5]|2[0-4][0-9]|1[0-9][0-9]|[1-9]?[0-9])){3}$", RegexOptions.CultureInvariant)]
    private static partial Regex Ipv4Regex();
}
