namespace Entities.Services;

/// <summary>
///     Lane of a restore: the target storage on a node of a datacenter. Two restores that share a lane do not run at the same
///     time (Proxmox sets one lock per storage: "can't lock file '/var/lock/pve-manager/pve-storage-…' - got timeout").
///     <see cref="Storage" /> empty: unknown storage (unreadable backup configuration), all the lanes of the node.
/// </summary>
public readonly record struct RestoreLane(string Node, string Storage)
{
    /// <summary>The two lanes get in each other's way: same node and same storage, or one of the two does not know its storage.</summary>
    public bool Conflicts(RestoreLane other) =>
        string.Equals(Node, other.Node, StringComparison.Ordinal)
        && (Storage.Length == 0 || other.Storage.Length == 0 || string.Equals(Storage, other.Storage, StringComparison.Ordinal));
}

/// <summary>Position of a restore in the queue: <see cref="Rank" /> 1 = it has the turn (or is about to), 2 = one before it…</summary>
public readonly record struct RestoreRank(int Rank, int Total)
{
    /// <summary>It has the turn: no restore before it on its lanes.</summary>
    public bool IsTurn => Rank <= 1;
}

/// <summary>
///     Pure core of the restore queue: only one restore at a time per target storage and per node, the others
///     waiting in arrival order. A restore can occupy several lanes (disks on several original storages): it
///     waits until each is free ahead of it. No lock or clock: the caller protects the instance.
/// </summary>
public sealed class RestoreLine
{
    private readonly List<(string Id, IReadOnlyList<RestoreLane> Lanes)> _Line = [];

    /// <summary>Restores in the queue (the one that has the turn included).</summary>
    public int Count => _Line.Count;

    /// <summary>
    ///     Lanes of a restore on <paramref name="node" /> of a datacenter: one per target storage (without duplicates, stable order); without
    ///     a known storage, the "whole node" lane.
    /// </summary>
    public static IReadOnlyList<RestoreLane> Lanes(string datacenterId, string node, IEnumerable<string?> storages)
    {
        ArgumentNullException.ThrowIfNull(storages);
        var key = $"{datacenterId}/{node}";
        var lanes = storages.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s!.Trim()).Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal).Select(s => new RestoreLane(key, s)).ToList();
        return lanes.Count > 0 ? lanes : [new RestoreLane(key, "")];
    }

    /// <summary>Puts restore <paramref name="id" /> at the end of the queue; no effect if it is already there.</summary>
    public void Enter(string id, IReadOnlyList<RestoreLane> lanes)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        ArgumentNullException.ThrowIfNull(lanes);
        if (_Line.All(e => e.Id != id))
            _Line.Add((id, lanes));
    }

    /// <summary>Removes the restore (finished, failed or abandoned); false if it was not there.</summary>
    public bool Leave(string id) => _Line.RemoveAll(e => e.Id == id) > 0;

    /// <summary>Its position: ahead of it, the restores that arrived before and share one of its lanes; behind, those waiting for it.</summary>
    public RestoreRank Rank(string id)
    {
        var at = _Line.FindIndex(e => e.Id == id);
        if (at < 0)
            return new RestoreRank(0, _Line.Count);
        var mine = _Line[at].Lanes;
        var ahead = _Line.Take(at).Count(e => Shares(e.Lanes, mine));
        var behind = _Line.Skip(at + 1).Count(e => Shares(e.Lanes, mine));
        return new RestoreRank(ahead + 1, ahead + 1 + behind);
    }

    /// <summary>It has the turn: no restore before it on its lanes (a restore outside the queue does not wait either).</summary>
    public bool IsTurn(string id) => Rank(id) is { Rank: <= 1 };

    private static bool Shares(IReadOnlyList<RestoreLane> a, IReadOnlyList<RestoreLane> b) => a.Any(x => b.Any(x.Conflicts));
}
