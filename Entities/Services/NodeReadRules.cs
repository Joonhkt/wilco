namespace Entities.Services;

/// <summary>What a cached reading of a node does: read again and wait, serve the last one, or serve it and read again in the background.</summary>
public enum NodeReadUse
{
    Read,
    Serve,
    ServeAndRefresh
}

/// <summary>
///     Cached readings of the nodes (pure core, tested; the display of hosts must not wait for every reading): packages, versions,
///     subscription and certificates of the page, load graphs. A reading younger than the cache duration is served as is; up to twice
///     that, it is served at once and read again in the background; beyond that, after a failure, or with the Refresh button, it is
///     read again and waited for.
/// </summary>
public static class NodeReadRules
{
    public static NodeReadUse Decide(DateTimeOffset? readAt, bool failed, DateTimeOffset now, long keepSeconds, bool refresh)
    {
        if (refresh || failed || readAt is null || keepSeconds <= 0)
            return NodeReadUse.Read;
        var keep = TimeSpan.FromSeconds(keepSeconds);
        var age = now - readAt.Value;
        return age < keep ? NodeReadUse.Serve : age < keep * 2 ? NodeReadUse.ServeAndRefresh : NodeReadUse.Read;
    }

    /// <summary>
    ///     Preloading when a datacenter is opened: each node whose reading is no longer fresh is read again in the background, so that
    ///     its page opens at once. A failed reading (missing right) is not retried on every reload of the list: only when the page is
    ///     opened. Cache duration at 0: nothing is kept, so nothing to preload.
    /// </summary>
    public static bool Prefetches(DateTimeOffset? readAt, DateTimeOffset now, long keepSeconds) =>
        keepSeconds > 0 && Decide(readAt, false, now, keepSeconds, false) != NodeReadUse.Serve;
}
