namespace Entities.Services;

/// <summary>
///     Lines of the "Advanced" screen of a key: what each one shows, and what changing one leaves of the others. "Write everything" and "Read
///     everything" next to other rights are shown on every line they open, and only broken up when one of these lines changes.
/// </summary>
public static class ApiTokenRightsEdit
{
    /// <summary>Does the key read (or write) this domain, by its own right or by "everything" (never for a right only given on purpose)?</summary>
    public static bool Has(IReadOnlySet<string> grants, string domain, bool write)
    {
        ArgumentNullException.ThrowIfNull(grants);
        var all = !ApiTokenScopes.IsExplicit(domain);
        return grants.Contains($"{domain}:w") || (all && grants.Contains(ApiTokenScopes.WriteAll))
                                             || (!write && (grants.Contains($"{domain}:r") || (all && grants.Contains(ApiTokenScopes.ReadAll))));
    }

    /// <summary>
    ///     Rights once a line is changed: 0 none, 1 read, 2 write. Taking a domain out of "everything" names the other domains one by one, among
    ///     those the person can give (<paramref name="available" />).
    /// </summary>
    public static HashSet<string> With(IReadOnlySet<string> grants, string domain, int level, IReadOnlyCollection<string> available)
    {
        ArgumentNullException.ThrowIfNull(grants);
        ArgumentNullException.ThrowIfNull(available);
        var result = new HashSet<string>(grants, StringComparer.Ordinal);
        if (!ApiTokenScopes.IsExplicit(domain))
        {
            var named = ApiTokenScopes.Domains.Where(d => !ApiTokenScopes.IsExplicit(d)).ToList();
            if (result.Remove(ApiTokenScopes.WriteAll))
            {
                result.UnionWith(named.Select(d => $"{d}:w").Where(available.Contains));
                // Write not in reach of the person: their reading and their tools one by one stay.
                result.UnionWith(named.Where(d => !result.Contains($"{d}:w")).Select(d => $"{d}:r").Where(available.Contains));
                if (!result.Contains($"{ApiTokenScopes.Tools}:w"))
                    result.UnionWith(available.Where(g => g.StartsWith(ApiTokenScopes.ToolPrefix, StringComparison.Ordinal)));
            }

            if (result.Remove(ApiTokenScopes.ReadAll))
                result.UnionWith(named.Where(d => !result.Contains($"{d}:w")).Select(d => $"{d}:r").Where(available.Contains));
        }

        result.Remove($"{domain}:r");
        result.Remove($"{domain}:w");
        if (level > 0)
            result.Add(level == 2 ? $"{domain}:w" : $"{domain}:r");
        return result;
    }
}
