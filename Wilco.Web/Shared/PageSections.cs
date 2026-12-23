namespace Wilco.Shared;

/// <summary>Slots that the layout opens to the pages.</summary>
public static class PageSections
{
    /// <summary>Page actions, rendered to the right of the breadcrumb.</summary>
    public const string Actions = "page-actions";

    /// <summary>
    ///     Bulk action bar placed at the top: below the header of each page that has a bar (BulkBar), never twice on
    ///     a page (BulkBarLayoutTests).
    /// </summary>
    public const string BulkBarTop = "bulk-bar-top";
}

/// <summary>Path helpers for Blazor navigation.</summary>
internal static class UriPathHelper
{
    /// <summary>Removes the query string and fragment from a relative path.</summary>
    public static string WithoutQueryOrFragment(string path)
    {
        var cut = path.AsSpan().IndexOfAny('?', '#');
        return cut < 0 ? path : path[..cut];
    }
}
