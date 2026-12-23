namespace Wilco.Shared.Components;

/// <summary>
///     Tab of a page (<see cref="DetailTabs" />): key, label, small Bootstrap icon in front, optional counter badge.
///     With <see cref="Href" />, the tab is a link (view in the address); without it, a button that calls <c>DetailTabs.OnSelect</c>.
/// </summary>
/// <param name="Key">Key of the view (compared to <c>DetailTabs.Current</c>).</param>
/// <param name="Label">Short label.</param>
/// <param name="Icon">Icon class (<c>bi-grid</c>…).</param>
/// <param name="Badge">Counter or short text in a badge; null: no badge.</param>
/// <param name="BadgeTone">Badge color: <c>ok</c>, <c>warning</c>, <c>critical</c>; null: neutral.</param>
/// <param name="BadgeTitle">Tooltip of the badge.</param>
/// <param name="Href">Address of the view; null: button.</param>
public sealed record SheetTab(
    string Key,
    string Label,
    string Icon,
    string? Badge = null,
    string? BadgeTone = null,
    string? BadgeTitle = null,
    string? Href = null);
