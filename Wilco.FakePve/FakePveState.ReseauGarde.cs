using System.Globalization;

namespace Wilco.FakePve;

/// <summary>
///     Automatic rollback of a node's network: "net-guard secondes" saves the network in place and sets the timer (refused
///     without a pending change, or if a rollback is already waiting); "net-keep" stops it; "net-revert" restores the saved network. Timer
///     expired: saved network restored at the next read. <see cref="NetworkCutsAccess" />: nodes whose key the application cuts (tests).
/// </summary>
public sealed partial class FakePveState
{
    private readonly Dictionary<string, (List<Dictionary<string, object?>> Saved, DateTimeOffset RevertAt)> _NetGuards = new(StringComparer.Ordinal);

    /// <summary>Tests: nodes whose applied network cuts access through the key until the rollback.</summary>
    internal HashSet<string> NetworkCutsAccess { get; } = new(StringComparer.Ordinal);

    private readonly HashSet<string> _NetCut = new(StringComparer.Ordinal);

    /// <summary>Nodes whose rollback has already happened: "net-keep" or "net-revert" answer there like the script (nothing pending).</summary>
    private readonly HashSet<string> _NetGuardDone = new(StringComparer.Ordinal);

    /// <summary>Tests: an automatic rollback is waiting on the node.</summary>
    internal bool HasNetGuard(string node)
    {
        lock (_Lock)
            return _NetGuards.ContainsKey(node);
    }

    /// <summary>Tests: the node's timer expires right away (the node restores the old configuration on its own).</summary>
    internal void ExpireNetGuardForTest(string node)
    {
        lock (_Lock)
        {
            if (_NetGuards.TryGetValue(node, out var guard))
                _NetGuards[node] = guard with { RevertAt = DateTimeOffset.UtcNow.AddSeconds(-1) };
            TickNetGuard(node);
        }
    }

    /// <summary>Called under the lock: timer expired, saved network restored (like net_back: interfaces restored, interfaces.new deleted).</summary>
    private void TickNetGuard(string node)
    {
        if (_NetGuards.TryGetValue(node, out var guard) && DateTimeOffset.UtcNow >= guard.RevertAt)
            RestoreNetGuard(node, guard.Saved);
    }

    private void RestoreNetGuard(string node, List<Dictionary<string, object?>> saved)
    {
        _LiveNetwork[node] = saved;
        _PendingNetwork.Remove(node);
        _NetGuards.Remove(node);
        _NetCut.Remove(node);
        _NetGuardDone.Add(node);
    }

    /// <summary>Called by <see cref="NetworkApply" />: a node of <see cref="NetworkCutsAccess" /> no longer answers the key.</summary>
    private void CutOnApply(string node)
    {
        if (_NetGuards.ContainsKey(node) && NetworkCutsAccess.Contains(node))
            _NetCut.Add(node);
    }

    internal FakeShellAnswer? NetGuardSsh(string node, string? command)
    {
        var parts = (command ?? "").Split(' ');
        lock (_Lock)
        {
            // net-keep / net-revert of a node already in the cluster: only those set by net-guard (the new host has its own).
            if (parts[0] is not "net-guard" && !(parts[0] is "net-keep" or "net-revert" && (_NetGuards.ContainsKey(node) || _NetGuardDone.Contains(node))))
                return null;
            TickNetGuard(node);
            if (_NetCut.Contains(node))
                throw new FakePveException(500, $"ssh: connect to host {node} port 22: Connection timed out");
            if (parts[0] is "net-keep" or "net-revert" && !_NetGuards.ContainsKey(node))
            {
                _NetGuardDone.Remove(node);
                return new FakeShellAnswer(3, [$"aucun réseau en attente sur {node} : l'ancienne configuration est revenue"]);
            }
            switch (parts[0])
            {
                case "net-guard":
                    if (Shell(node).Version < 66 || parts.Length != 2 || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
                        || seconds is < 30 or > 900)
                        return Refused(command);
                    if (_NetGuards.ContainsKey(node))
                        return new FakeShellAnswer(3, [$"réseau déjà appliqué sur {node}, en attente de « Garder »"]);
                    if (!_PendingNetwork.ContainsKey(node))
                        return new FakeShellAnswer(3, [$"aucun changement réseau en attente sur {node}"]);
                    _NetGuards[node] = ([.. Network(node).Select(i => new Dictionary<string, object?>(i))], DateTimeOffset.UtcNow.AddSeconds(seconds));
                    return new FakeShellAnswer(0, [$"guard={seconds}"]);
                case "net-keep":
                    _NetGuards.Remove(node);
                    _NetGuardDone.Remove(node);
                    return new FakeShellAnswer(0, ["kept=1"]);
                default:
                    RestoreNetGuard(node, _NetGuards[node].Saved);
                    return new FakeShellAnswer(0, ["reverted=1"]);
            }
        }
    }
}
