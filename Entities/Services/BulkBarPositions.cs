namespace Entities.Services;

/// <summary>
///     Position of the bulk action bar, pure core: at the bottom of the screen (by default) or at the top, below the page header. The
///     person's choice (My account), otherwise the one from Settings › Interface, otherwise at the bottom.
/// </summary>
public static class BulkBarPositions
{
    public const string Bottom = "bottom";
    public const string Top = "top";

    /// <summary>Known code (spaces and case ignored), null otherwise.</summary>
    public static string? Normalize(string? position) => position?.Trim().ToLowerInvariant() switch
    {
        Bottom => Bottom,
        Top => Top,
        _ => null
    };

    /// <summary>Position used: the person's choice, otherwise the one from Settings, otherwise at the bottom.</summary>
    public static string Effective(string? chosen, string? fallback) => Normalize(chosen) ?? Normalize(fallback) ?? Bottom;
}
