using Entities.Models;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>
///     Progress of the "Ceph healthy" step of a maintenance (pure core, tested), for its bar. Two phases: the OSDs come back first (they
///     weigh 10%: OSDs in service over total), then the PGs become "active+clean" again (90%: clean PGs over total). As long as OSDs
///     are missing, the PGs do not count (the percentage does not go back when returning OSDs undo PGs). Never full as long as Ceph is
///     not healthy: 99% at most, the finished step does the rest.
/// </summary>
public static class CephRecoveryProgress
{
    /// <summary>Weight of the returned OSDs in the progress; the rest goes to the clean PGs.</summary>
    public const double OsdShare = 0.10;

    private const double Ceiling = 0.99;

    /// <summary>Progress from 0 to 1; null when Ceph said nothing (neither OSDs nor PGs read).</summary>
    public static double? Fraction(CephRecoveryDto state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.OsdTotal <= 0 && state.PgTotal <= 0)
            return null;
        var osdBack = state.OsdTotal <= 0 || state.OsdUp >= state.OsdTotal;
        var osd = osdBack ? 1 : Math.Clamp(state.OsdUp / (double)state.OsdTotal, 0, 1);
        var fraction = osdBack
            ? OsdShare + (1 - OsdShare) * (state.PgTotal <= 0 ? 1 : Math.Clamp(state.PgClean / (double)state.PgTotal, 0, 1))
            : OsdShare * osd;
        return Math.Min(fraction, Ceiling);
    }

    /// <summary>Whole percentage (halves round up), 99 at most; null when the fraction is unknown.</summary>
    public static int? Percent(CephRecoveryDto state) =>
        Fraction(state) is { } fraction ? Math.Min(99, (int)Math.Round(fraction * 100, MidpointRounding.AwayFromZero)) : null;

    /// <summary>"441 / 505 clean PGs · 2 OSDs down"; only what is missing for the OSDs; empty when nothing was read.</summary>
    public static string Label(CephRecoveryDto state)
    {
        ArgumentNullException.ThrowIfNull(state);
        var parts = new List<string>();
        if (state.PgTotal > 0)
            parts.Add(T("{0} / {1} PG propres", state.PgClean, state.PgTotal));
        if (state.OsdTotal > state.OsdUp)
            parts.Add(T("{0} OSD hors service", state.OsdTotal - state.OsdUp));
        return string.Join(" · ", parts);
    }
}
