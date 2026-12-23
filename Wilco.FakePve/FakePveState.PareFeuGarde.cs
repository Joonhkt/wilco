using System.Globalization;
using System.Text.Json;

namespace Wilco.FakePve;

/// <summary>
///     Automatic firewall rollback: "fw-guard secondes" saves cluster.fw (options, rules, lists, aliases, groups) and
///     the node's host.fw, and sets the timer (refused if a rollback is already waiting); "fw-keep" stops it; "fw-revert" restores what changed
///     (cluster.fw already restored by another node: nothing to do). Timer expired: restored at the next command, or by
///     <see cref="ExpireFwGuardForTest" />. Tests: <see cref="FirewallCutsApi" /> / <see cref="FirewallCutsKey" /> cut the API (node
///     status) or the key of a node as long as a guarded change is not reverted; <see cref="FirewallStatusHold" /> makes the status read
///     wait (wilco silent while the node's timer acts).
/// </summary>
public sealed partial class FakePveState
{
    private sealed record FwSnapshot(
        Dictionary<string, object?>? Options,
        List<Dictionary<string, object?>> Rules,
        List<KeyValuePair<string, (string? Comment, List<Dictionary<string, object?>> Entries)>> Sets,
        List<KeyValuePair<string, Dictionary<string, object?>>> Aliases,
        List<KeyValuePair<string, (string? Comment, List<Dictionary<string, object?>> Rules)>> Groups,
        string ClusterDigest,
        (Dictionary<string, object?> Options, List<Dictionary<string, object?>> Rules) Host,
        string HostDigest,
        DateTimeOffset RevertAt);

    private readonly Dictionary<string, FwSnapshot> _FwGuards = new(StringComparer.Ordinal);

    /// <summary>Tests: nodes whose status (API) no longer answers as long as a guarded firewall change is in place.</summary>
    internal HashSet<string> FirewallCutsApi { get; } = new(StringComparer.Ordinal);

    /// <summary>Tests: nodes whose key (22) no longer answers as long as a guarded firewall change is in place.</summary>
    internal HashSet<string> FirewallCutsKey { get; } = new(StringComparer.Ordinal);

    /// <summary>Tests: nodes whose firewall cannot be read (403, missing right).</summary>
    internal HashSet<string> FirewallUnreadable { get; } = new(StringComparer.Ordinal);

    /// <summary>Tests: the read of a node's status waits for this task (wilco checks nothing more in the meantime).</summary>
    internal TaskCompletionSource? FirewallStatusHold { get; set; }

    /// <summary>Tests: a firewall rollback is waiting on the node.</summary>
    internal bool HasFwGuard(string node)
    {
        lock (_Lock)
            return _FwGuards.ContainsKey(node);
    }

    /// <summary>Tests: the node's timer expires right away (it restores the old firewall on its own, without wilco).</summary>
    internal void ExpireFwGuardForTest(string node)
    {
        lock (_Lock)
        {
            if (_FwGuards.TryGetValue(node, out var guard))
                _FwGuards[node] = guard with { RevertAt = DateTimeOffset.UtcNow.AddSeconds(-1) };
            TickFwGuards();
        }
    }

    private static List<Dictionary<string, object?>> CopyRules(IEnumerable<Dictionary<string, object?>> rules) => [.. rules.Select(r => new Dictionary<string, object?>(r))];

    private string HostDigest(string node)
    {
        var host = HostFirewall(node);
        return JsonSerializer.Serialize(new { options = host.Options, rules = host.Rules });
    }

    /// <summary>Copy of cluster.fw and of the node's host.fw (under the lock).</summary>
    private FwSnapshot SnapshotFirewall(string node, DateTimeOffset revertAt)
    {
        EnsureFirewall();
        var host = HostFirewall(node);
        return new FwSnapshot(_FwOptions is null ? null : new Dictionary<string, object?>(_FwOptions), CopyRules(_FwRules),
            [.. _FwSets.Select(s => new KeyValuePair<string, (string?, List<Dictionary<string, object?>>)>(s.Key, (s.Value.Comment, CopyRules(s.Value.Entries))))],
            [.. _FwAliases.Select(a => new KeyValuePair<string, Dictionary<string, object?>>(a.Key, new Dictionary<string, object?>(a.Value)))],
            [.. FwGroups.Select(g => new KeyValuePair<string, (string?, List<Dictionary<string, object?>>)>(g.Key, (g.Value.Comment, CopyRules(g.Value.Rules))))],
            FwDigest(), (new Dictionary<string, object?>(host.Options), CopyRules(host.Rules)), HostDigest(node), revertAt);
    }

    /// <summary>Like fw_put: each file restored only if it changed (cluster.fw shared, host.fw of the node); guard removed (under the lock).</summary>
    private void RestoreFwGuard(string node)
    {
        var saved = _FwGuards[node];
        if (FwDigest() != saved.ClusterDigest)
        {
            _FwOptions = saved.Options is null ? null : new Dictionary<string, object?>(saved.Options);
            _FwRules = CopyRules(saved.Rules);
            _FwSets.Clear();
            foreach (var (name, set) in saved.Sets)
                _FwSets[name] = (set.Comment, CopyRules(set.Entries));
            _FwAliases.Clear();
            foreach (var (name, alias) in saved.Aliases)
                _FwAliases[name] = new Dictionary<string, object?>(alias);
            FwGroups.Clear();
            foreach (var (name, group) in saved.Groups)
                FwGroups[name] = (group.Comment, CopyRules(group.Rules));
        }

        if (HostDigest(node) != saved.HostDigest)
            _HostFirewalls[node] = (new Dictionary<string, object?>(saved.Host.Options), CopyRules(saved.Host.Rules));
        _FwGuards.Remove(node);
    }

    /// <summary>Expired timers: old firewall restored by each node (under the lock).</summary>
    private void TickFwGuards()
    {
        foreach (var node in _FwGuards.Where(g => DateTimeOffset.UtcNow >= g.Value.RevertAt).Select(g => g.Key).ToList())
            RestoreFwGuard(node);
    }

    /// <summary>A guarded change is in place (cluster.fw or a guarded host.fw changed): the test outages apply (under the lock).</summary>
    private bool FwChanged() => _FwGuards.Any(g => FwDigest() != g.Value.ClusterDigest || HostDigest(g.Key) != g.Value.HostDigest);

    /// <summary>GET nodes/{n}/status: cut by <see cref="FirewallCutsApi" /> as long as the guarded change is in place.</summary>
    internal void CheckFwApiCut(string node)
    {
        lock (_Lock)
        {
            TickFwGuards();
            if (FirewallCutsApi.Contains(node) && FwChanged())
                throw new FakePveException(595, $"Connection timed out ({node}:8006)");
        }
    }

    internal FakeShellAnswer? FwGuardSsh(string node, string? command)
    {
        var parts = (command ?? "").Split(' ');
        lock (_Lock)
        {
            TickFwGuards();
            if (FirewallCutsKey.Contains(node) && FwChanged())
                throw new FakePveException(500, $"ssh: connect to host {node} port 22: Connection timed out");
            if (parts[0] is not ("fw-guard" or "fw-keep" or "fw-revert"))
                return null;
            if (Shell(node).Version < 67)
                return Refused(command);
            switch (parts[0])
            {
                case "fw-guard":
                    if (parts.Length != 2 || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) || seconds is < 30 or > 900)
                        return Refused(command);
                    if (_FwGuards.ContainsKey(node))
                        return new FakeShellAnswer(3, [$"pare-feu deja en attente sur {node}, en attente de « Garder »"]);
                    _FwGuards[node] = SnapshotFirewall(node, DateTimeOffset.UtcNow.AddSeconds(seconds));
                    return new FakeShellAnswer(0, [$"guard={seconds}"]);
                case "fw-keep" when parts.Length == 1:
                    if (!_FwGuards.Remove(node))
                        return new FakeShellAnswer(3, [$"aucun pare-feu en attente sur {node} : l'ancien est revenu"]);
                    return new FakeShellAnswer(0, ["kept=1"]);
                case "fw-revert" when parts.Length == 1:
                    if (!_FwGuards.ContainsKey(node))
                        return new FakeShellAnswer(3, [$"aucun pare-feu en attente sur {node} : l'ancien est deja revenu"]);
                    RestoreFwGuard(node);
                    return new FakeShellAnswer(0, ["reverted=1"]);
                default:
                    return Refused(command);
            }
        }
    }
}
