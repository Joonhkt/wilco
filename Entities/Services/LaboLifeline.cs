namespace Entities.Services;

/// <summary>
///     Life timeline of an environment (Lab settings page), as percentages of the width of the timeline: lifetime, delay before
///     deletion, width of an extension tile; the reminder, however, as a percentage of the lifetime (0: at creation, 100: at
///     expiry), the page keeping it between the creation and expiry labels whatever their width. Proportional to the days, with minimum
///     widths so that each field stays readable; beyond <see cref="LaboLifeline.MaxTiles" /> self-service extensions, a single tile groups them.
/// </summary>
public sealed record LaboLifelineLayout(double Lifetime, double Grace, double Reminder, double Tile, int Tiles, bool Grouped)
{
    /// <summary>Room left, to the right of the tiles, for the "Request to the administrators" tile.</summary>
    public double Request => Math.Round(100 - Lifetime - Tile * Tiles, 1);
}

public static class LaboLifeline
{
    /// <summary>Extension tiles drawn one by one; beyond, an "n ×" tile.</summary>
    public const int MaxTiles = 3;

    private const double LifetimeMin = 24;
    private const double LifetimeMax = 60;
    private const double GraceMin = 12;
    private const double TileMin = 14;
    private const double RequestMin = 16;

    public static LaboLifelineLayout Compute(int lifetimeDays, int graceDays, int reminderDays, int extensionDays, int maxExtensions)
    {
        var lifetime = Math.Max(1, lifetimeDays);
        var grace = Math.Max(0, graceDays);
        var extension = Math.Max(1, extensionDays);
        var extensions = Math.Max(0, maxExtensions);
        var tiles = extensions == 0 ? 0 : Math.Min(extensions, MaxTiles);
        var grouped = extensions > MaxTiles;
        if (grouped)
            tiles = 1;

        // Days drawn to the right of the expiry: the delay before deletion at the top, the extensions at the bottom, plus one extension
        // of room for the request to the administrators.
        double drawnExtensions = tiles == 0 ? 0 : extension * (grouped ? 2 : tiles);
        var right = Math.Max(grace, drawnExtensions) + extension;
        var lifetimeWidth = Math.Clamp(100.0 * lifetime / (lifetime + right), LifetimeMin, LifetimeMax);
        var perDay = (100 - lifetimeWidth) / right;
        var tileWidth = tiles == 0 ? 0 : Math.Max(TileMin, extension * perDay * (grouped ? 2 : 1));

        // The tiles and the request to the administrators fit to the right of the lifetime: the lifetime gives way first, then the tiles.
        if (tiles > 0)
        {
            lifetimeWidth = Math.Max(LifetimeMin, Math.Min(lifetimeWidth, 100 - RequestMin - tiles * tileWidth));
            tileWidth = Math.Min(tileWidth, (100 - RequestMin - lifetimeWidth) / tiles);
        }

        // Zero delay: the box keeps its minimum width, to remain adjustable ("+0 d").
        var graceWidth = Math.Min(100 - lifetimeWidth, Math.Max(GraceMin, grace * perDay));

        // "D-n" reminder: its place within the lifetime; the page puts it between the creation and the expiry (labels whose width varies
        // with the language), never on one of them.
        var reminder = 100.0 * (lifetime - Math.Min(Math.Max(0, reminderDays), lifetime)) / lifetime;

        return new LaboLifelineLayout(Round(lifetimeWidth), Round(graceWidth), Round(reminder), Round(tileWidth), tiles, grouped);
    }

    private static double Round(double value) => Math.Round(value, 1);
}
