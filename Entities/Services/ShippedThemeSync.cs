namespace Entities.Services;

/// <summary>What is done with a theme shipped with the application at startup.</summary>
public enum ShippedThemeAction
{
    /// <summary>Same version as the one in the database: nothing.</summary>
    None,

    /// <summary>Missing from the database: imported.</summary>
    Import,

    /// <summary>In the database with another hash: replaced by the shipped version.</summary>
    Replace
}

/// <summary>
///     Pure core of the update of shipped themes: a shipped .zip (<c>themes/*.zip</c>) is compared, by hash
///     (<see cref="ThemeFolderRules.Fingerprint" />), with the theme of the same identifier in the database. No input/output.
/// </summary>
public static class ShippedThemeSync
{
    /// <summary>
    ///     <paramref name="storedVersion" />: hash of the theme in the database, null if there is none; <paramref name="shippedVersion" />:
    ///     hash of the shipped .zip. Missing: import; other hash: replace; same hash: nothing.
    /// </summary>
    public static ShippedThemeAction Decide(string? storedVersion, string shippedVersion) =>
        storedVersion is null ? ShippedThemeAction.Import
        : string.Equals(storedVersion, shippedVersion, StringComparison.Ordinal) ? ShippedThemeAction.None
        : ShippedThemeAction.Replace;
}
