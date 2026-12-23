namespace Entities.Services;

/// <summary>Sidebar paths (pure core, tested): an entry is active on its page and on the sub-paths attached to it.</summary>
public static class NavPaths
{
    /// <summary>
    ///     Does the path start with this pattern? "*" stands for one non-empty segment: "/datacenters/*/vms/" covers the VM pages
    ///     ("/datacenters/abc/vms/100"), not the page of a node ("/datacenters/abc/nodes/pve1"). Case-insensitive.
    /// </summary>
    public static bool StartsWith(string path, string pattern)
    {
        var segments = path.Split('/');
        var expected = pattern.Split('/');
        if (segments.Length < expected.Length)
            return false;

        for (var i = 0; i < expected.Length; i++)
        {
            var match = expected[i] == "*"
                ? segments[i].Length > 0
                : i == expected.Length - 1
                    ? segments[i].StartsWith(expected[i], StringComparison.OrdinalIgnoreCase)
                    : string.Equals(segments[i], expected[i], StringComparison.OrdinalIgnoreCase);
            if (!match)
                return false;
        }

        return true;
    }
}
