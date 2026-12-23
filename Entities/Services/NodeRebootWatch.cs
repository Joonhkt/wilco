namespace Entities.Services;

/// <summary>
///     Return of a rebooting host ("Fix" the card names of a new host: reboot 5 s after the response), based on the SSH key tried at
///     intervals: the host is back only after having been seen unreachable once. Still reachable right after the request, it has not
///     rebooted yet: its checks read again would show the previous state.
/// </summary>
public sealed class NodeRebootWatch
{
    /// <summary>The host has been seen unreachable (shutdown in progress or rebooting).</summary>
    public bool SeenDown { get; private set; }

    /// <summary>One attempt with the key: true when the host is back (reachable after having been seen unreachable).</summary>
    public bool Back(bool reachable)
    {
        if (!reachable)
            SeenDown = true;
        return reachable && SeenDown;
    }

    /// <summary>Bounded wait: true when <paramref name="limit" /> has elapsed since <paramref name="since" /> (the host has not come back).</summary>
    public static bool GaveUp(DateTimeOffset since, DateTimeOffset now, TimeSpan limit) => now - since >= limit;
}
