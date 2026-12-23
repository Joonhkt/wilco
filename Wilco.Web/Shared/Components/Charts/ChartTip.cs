namespace Wilco.Shared.Components.Charts;

/// <summary>
///     Detail tooltip of a chart element: to be placed with <c>@attributes="ChartTip.Attrs(...)"</c> on a
///     <c>class="ctip" tabindex="0"</c> element; the common <c>[data-tip]</c> tooltip of hover-menus.js shows it on hover and keyboard focus.
///     The first line (the name) is bold, the following ones below.
/// </summary>
public static class ChartTip
{
    /// <summary><c>data-tip</c> (first non-empty line) and <c>data-tip-sub</c> (the others, one per line) attributes.</summary>
    public static Dictionary<string, object> Attrs(params string?[] lines)
    {
        var kept = lines.Where(l => !string.IsNullOrWhiteSpace(l)).ToList();
        return new Dictionary<string, object>
        {
            ["data-tip"] = kept.Count > 0 ? kept[0]! : "",
            ["data-tip-sub"] = string.Join('\n', kept.Skip(1))
        };
    }
}
