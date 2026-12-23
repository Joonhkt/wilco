namespace Entities.Services;

/// <summary>
///     Arcs of the RAM ring of a plan (pure core, tested; the RAM gained on the node the VM
///     leaves is also seen): the kept share (0 → the smaller of before and after), then either the added share (before → after, node where the
///     VM arrives), or
///     the freed share (after → before, node the VM leaves), at the same place and with the same thickness. Fractions 0..1, bounded.
/// </summary>
/// <param name="Kept">Kept share, from the top of the ring.</param>
/// <param name="ChangeFrom">Start of the added or freed share (= <paramref name="Kept" />).</param>
/// <param name="Added">Added length (0 if nothing arrives in net).</param>
/// <param name="Freed">Freed length (0 if nothing leaves in net).</param>
public sealed record RamRingArcs(double Kept, double ChangeFrom, double Added, double Freed)
{
    /// <summary>Gap under which before and after are equal (no one-point arc).</summary>
    public const double Epsilon = 0.0005;

    public static RamRingArcs Of(double before, double after)
    {
        var b = Math.Clamp(double.IsFinite(before) ? before : 0, 0, 1);
        var a = Math.Clamp(double.IsFinite(after) ? after : 0, 0, 1);
        var kept = Math.Min(a, b);
        var added = a - b > Epsilon ? a - b : 0;
        var freed = b - a > Epsilon ? b - a : 0;
        return new RamRingArcs(kept, kept, added, freed);
    }

    /// <summary>Bytes of the added or freed share on a known capacity (0 if unknown).</summary>
    public long ChangeBytes(long totalBytes) => totalBytes > 0 ? (long)Math.Round((Added + Freed) * totalBytes) : 0;
}
