using Entities.Localization;

namespace Wilco.Pages.Help;

/// <summary>A page in the help contents (tile, menu, search result).</summary>
/// <param name="Slug">Page (docs/{slug}.md).</param>
/// <param name="Label">Short label: the link text in docs/README.md, otherwise the title.</param>
/// <param name="Title">Page title (first "#").</param>
/// <param name="Description">What docs/README.md says about it after the dash, or null.</param>
/// <param name="Icon">Bootstrap icon (<see cref="Entities.Services.HelpIcons" />).</param>
/// <param name="Href">Address of the page in the open help.</param>
public sealed record HelpTile(string Slug, string Label, string Title, string? Description, string Icon, string Href)
{
    /// <summary>On hover: the title, and the contents description without its final period.</summary>
    public string Tooltip => Description is { Length: > 0 } description ? Text.T("{0} : {1}", Title, description.TrimEnd('.', ' ')) : Title;
}
