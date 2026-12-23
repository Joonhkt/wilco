namespace Entities.Services;

/// <summary>Reports › Installed: the search follows the address ("?q=", "?dc="), browser Back or link to the open page included.</summary>
public static class InstalledSearchRules
{
    /// <summary>
    ///     Search carried by the address (package, datacenter as written); null if the address is not that of Installed, or if it is the one that
    ///     the search has just set itself (<paramref name="own" />: typing may have continued since, the field does not go backwards).
    /// </summary>
    public static (string Query, string Datacenter)? Followed(string location, string? own)
    {
        if (string.Equals(location, own, StringComparison.Ordinal) || !Uri.TryCreate(location, UriKind.Absolute, out var uri)
            || !uri.AbsolutePath.TrimEnd('/').EndsWith("/reports/installed", StringComparison.Ordinal))
            return null;
        var query = System.Web.HttpUtility.ParseQueryString(uri.Query);
        return ((query["q"] ?? "").Trim(), query["dc"] ?? "");
    }
}
