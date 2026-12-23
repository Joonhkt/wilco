namespace Entities.Services;

/// <summary>
///     "Snapshot before a package update", pure core: the person's choice (My account › Preferences, also remembered
///     when they change the box of the window at launch), otherwise Yes. Stays Yes when opening the packages window, single or
///     in bulk (inventory, Vulnerabilities).
/// </summary>
public static class SnapshotBeforeUpdatePreference
{
    /// <summary>Default value: a snapshot before each update.</summary>
    public const bool Default = true;

    /// <summary>Initial state of the window's box: the remembered choice, otherwise Yes.</summary>
    public static bool Effective(bool? chosen) => chosen ?? Default;

    /// <summary>Should what the person has just launched be remembered: only if the box differs from the choice already remembered.</summary>
    public static bool ShouldRemember(bool current, bool launched) => current != launched;
}
