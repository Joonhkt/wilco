using Entities.Models;

namespace Entities.Services;

/// <summary>A VM seen in another pool than at the previous reading (<see cref="From" /> / <see cref="To" />: null = no pool).</summary>
public sealed record PoolMove(int VmId, string Name, string? From, string? To);

/// <summary>Pure core of the 92·84 audit line: which VMs changed pool, and who gains or loses their view.</summary>
public static class PoolChangeRules
{
    /// <summary>
    ///     VMs present in both readings whose pool has changed (a VM seen for the first time, or disappeared, is not a change; empty and absent pool
    ///     are the same "no pool").
    /// </summary>
    public static IReadOnlyList<PoolMove> Moves(IReadOnlyDictionary<int, string?> before, IEnumerable<(int VmId, string Name, string? Pool)> now) =>
    [
        .. now.Where(g => before.TryGetValue(g.VmId, out var old) && !string.Equals(Norm(old), Norm(g.Pool), StringComparison.Ordinal))
            .Select(g => new PoolMove(g.VmId, g.Name, Norm(before[g.VmId]), Norm(g.Pool)))
    ];

    /// <summary>
    ///     Who gains and who loses the view of the VM: those who hold a group of the new pool without holding a group of the old one, and
    ///     the reverse; those who see it anyway (group of the datacenter or of the VM) do not change. A person, a group of
    ///     people or a key counts once.
    /// </summary>
    public static (IReadOnlyList<ObjectHolderDto> Gain, IReadOnlyList<ObjectHolderDto> Lose) Who(IEnumerable<ObjectHolderDto> from, IEnumerable<ObjectHolderDto> to,
        IEnumerable<ObjectHolderDto> always)
    {
        var old = from.DistinctBy(Key).ToList();
        var next = to.DistinctBy(Key).ToList();
        var kept = always.Select(Key).ToHashSet();
        var oldKeys = old.Select(Key).ToHashSet();
        var nextKeys = next.Select(Key).ToHashSet();
        return ([.. next.Where(h => !oldKeys.Contains(Key(h)) && !kept.Contains(Key(h)))], [.. old.Where(h => !nextKeys.Contains(Key(h)) && !kept.Contains(Key(h)))]);
    }

    private static (ObjectHolderKind, string) Key(ObjectHolderDto holder) => (holder.Kind, holder.Id);

    private static string? Norm(string? pool) => string.IsNullOrWhiteSpace(pool) ? null : pool;
}
