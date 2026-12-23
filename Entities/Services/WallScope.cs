using Entities.Models;

namespace Entities.Services;

/// <summary>Definition of a wall as seen by a limited reader: pure core.</summary>
public static class WallScope
{
    /// <summary>
    ///     A block reserved for datacenters the reader does not touch disappears (its title would tell what they do not see); a shared block
    ///     only keeps its visible datacenters. <paramref name="visible" /> null: no limit. A block without a named datacenter ("all") stays:
    ///     its data is filtered separately.
    /// </summary>
    public static WallDto Restrict(WallDto wall, IReadOnlySet<int>? visible)
    {
        if (visible is null)
            return wall;
        var blocks = new List<WallBlockDto>();
        foreach (var block in wall.Blocks)
        {
            if (block.DatacenterIds is not { Count: > 0 } ids)
            {
                blocks.Add(block);
                continue;
            }

            var kept = ids.Where(visible.Contains).ToList();
            if (kept.Count > 0)
                blocks.Add(block with { DatacenterIds = kept });
        }

        return wall with { Blocks = blocks };
    }

    private static bool SameHidden(WallBlockDto a, WallBlockDto b) =>
        a.Kind == b.Kind && a.Module == b.Module && a.Title == b.Title && a.Page == b.Page && a.Column == b.Column
        && a.DatacenterIds is not null && b.DatacenterIds is not null && a.DatacenterIds.SequenceEqual(b.DatacenterIds);

    /// <summary>
    ///     Wall to be saved by a limited reader: the blocks they do not see (reserved for datacenters they do not touch) stay
    ///     in the shared wall, and a block of which they saw only part of the datacenters gets its own back. <paramref name="visible" /> null: no limit.
    /// </summary>
    public static IReadOnlyList<WallBlockDto> Merge(IReadOnlyList<WallBlockDto> existing, IReadOnlyList<WallBlockDto> incoming, IReadOnlySet<int>? visible)
    {
        if (visible is null)
            return incoming;
        // Shared blocks the person saw reduced to their datacenters: taken as they are (same type, module and title), they get theirs back.
        var shared = existing.Where(b => b.DatacenterIds is { Count: > 1 }).ToList();
        var merged = new List<WallBlockDto>(incoming.Count);
        foreach (var block in incoming)
        {
            var original = block.DatacenterIds is { Count: > 0 } ids
                ? shared.FirstOrDefault(e => e.Kind == block.Kind && e.Module == block.Module && e.Title == block.Title
                                             && e.DatacenterIds!.Count > ids.Count && e.DatacenterIds.Where(visible.Contains).SequenceEqual(ids))
                : null;
            if (original is null)
            {
                merged.Add(block);
                continue;
            }

            shared.Remove(original);
            merged.Add(block with { DatacenterIds = original.DatacenterIds });
        }

        // Blocks reserved for datacenters the person does not touch: never seen by them, never removed by them; each one resumes its original
        // rank (the list order is that of its column) and is never put twice, even if the person sends one back.
        for (var i = 0; i < existing.Count; i++)
        {
            var hidden = existing[i];
            if (hidden.DatacenterIds is { Count: > 0 } ids && !ids.Any(visible.Contains) && !merged.Any(b => SameHidden(b, hidden)))
                merged.Insert(Math.Min(i, merged.Count), hidden);
        }

        return merged;
    }

    /// <summary>
    ///     Wall seen in lists and opened by its name (PO "Cacher"): a limited account only sees the main wall (everyone's)
    ///     and the walls it created; a wall of someone else, or of unknown author (created before 1.0), answers like a wall that does not exist.
    /// </summary>
    public static bool Sees(bool isMain, string? owner, string? caller, bool limited) =>
        !limited || isMain || (!string.IsNullOrEmpty(owner) && string.Equals(owner, caller, StringComparison.Ordinal));
}
