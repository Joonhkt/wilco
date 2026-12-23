namespace Entities.Services;

/// <summary>Pure rules of the Reports page: reload with nothing to reload, PBS list read, address fragment of a section.</summary>
public static class ReportsPageRules
{
    /// <summary>
    ///     No report component is displayed for this report (DR Capacity, Updates): datacenter list not read or empty
    ///     (Updates stay displayed if there are PBS). "Read now" then has nothing to reload and must not stay greyed out.
    /// </summary>
    /// <param name="report">Open report ("pra", "updates", other).</param>
    /// <param name="datacenters">Datacenters read in full; null: list not read (reading or in error).</param>
    /// <param name="pbsServers">PBS servers read.</param>
    public static bool NothingToRead(string? report, int? datacenters, int pbsServers) =>
        report is "pra" or "updates" && (datacenters is null or 0) && (report != "updates" || pbsServers == 0 || datacenters is null);

    /// <summary>Key of the PBS list: changes when a server arrives or leaves, so that the Updates report reloads its PBS.</summary>
    public static string PbsKey(IEnumerable<string> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        return string.Join('|', ids);
    }

    /// <summary>
    ///     The address fragment ("#site-paris", "#site-paris-vlan") targets this section (its anchor) or its VLAN block: the section is
    ///     then not hidden by "Only items to handle".
    /// </summary>
    public static bool FragmentTargets(string? fragment, string anchor)
    {
        ArgumentNullException.ThrowIfNull(anchor);
        var target = (fragment ?? "").TrimStart('#');
        return target.Length > 0 && (target == anchor || target == anchor + "-vlan");
    }
}
