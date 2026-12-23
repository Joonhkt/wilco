namespace Entities.Services;

/// <summary>
///     Pure core of the "Back" button (VM page) and of the "← client" of the breadcrumb: the pages visited in the circuit, one entry per page
///     (a change of the query only, a tab or a filter, replaces the address of the current page instead of adding one). The previous
///     page is the last one whose path differs from that of the displayed page. Going back to the previous page (browser back, breadcrumb
///     link) takes it up again instead of stacking it: the same page keeps the same trail, whatever path was taken to return to it.
/// </summary>
public sealed class NavigationTrail
{
    private readonly List<string> _Entries = [];
    private readonly int _Capacity;

    public NavigationTrail(int capacity = 50) => _Capacity = Math.Max(2, capacity);

    /// <summary>Notes the displayed address (relative, "vms?dc=paris" or "/inventory?dc=paris").</summary>
    public void Visit(string url)
    {
        ArgumentNullException.ThrowIfNull(url);
        var normalized = "/" + url.TrimStart('/');
        if (_Entries.Count >= 2 && Path(_Entries[^2]) == Path(normalized))
        {
            // Return to the previous page: the page left comes off the stack, the one before becomes the displayed page again.
            _Entries.RemoveAt(_Entries.Count - 1);
            _Entries[^1] = normalized;
        }
        else if (_Entries.Count > 0 && Path(_Entries[^1]) == Path(normalized))
            _Entries[^1] = normalized;
        else
            _Entries.Add(normalized);
        if (_Entries.Count > _Capacity)
            _Entries.RemoveAt(0);
    }

    /// <summary>Address of the previous page (with its query: filters, tab), null if it is unknown (page opened directly).</summary>
    public string? Previous => _Entries.Count >= 2 ? _Entries[^2] : null;

    /// <summary>Goes back one page: the current entry is removed (the return that follows adds it again as the displayed page).</summary>
    public void Back()
    {
        if (_Entries.Count > 0)
            _Entries.RemoveAt(_Entries.Count - 1);
        if (_Entries.Count > 0)
            _Entries.RemoveAt(_Entries.Count - 1);
    }

    /// <summary>Path of an address, without query or fragment ("/inventory").</summary>
    public static string Path(string url)
    {
        ArgumentNullException.ThrowIfNull(url);
        var end = url.IndexOfAny(['?', '#']);
        return (end < 0 ? url : url[..end]).TrimEnd('/') is { Length: > 0 } path ? path : "/";
    }

    /// <summary>
    ///     Code of the client whose page is the address ("/clients/DELTA?tab=vms": "DELTA"); null for another page, the registry, the
    ///     catalogue or the deployment wizard. Used to return to the client one comes from (breadcrumb).
    /// </summary>
    public static string? ClientCode(string? url)
    {
        if (string.IsNullOrEmpty(url))
            return null;
        var segments = Path("/" + url.TrimStart('/')).Split('/', StringSplitOptions.RemoveEmptyEntries);
        return segments is ["clients", var code, ..] && code is not ("registry" or "catalog" or "new") ? Uri.UnescapeDataString(code) : null;
    }

    /// <summary>The address is that of the VM inventory ("/inventory", filters included).</summary>
    public static bool IsInventory(string url) => string.Equals(Path("/" + url.TrimStart('/')), "/inventory", StringComparison.Ordinal);
}
