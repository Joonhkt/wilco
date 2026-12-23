namespace Entities.Services;

/// <summary>
///     Stalled Windows installation (pure core): Windows Setup waiting on screen (edition absent from the ISO, key refused, language) no
///     longer writes to its disk. Less than <c>minBytes</c> written during <c>window</c>: stalled. The Proxmox counter (<c>diskwrite</c>) is
///     cumulative since the start of the QEMU process; if it goes backwards (VM restarted outside the guest) or is missing, the starting
///     point restarts from there.
/// </summary>
public sealed class WindowsInstallWatch(TimeSpan window, long minBytes)
{
    private DateTimeOffset? _Since;
    private long _Base;

    /// <summary>Monitoring off (duration 0 in the setting).</summary>
    public bool Disabled => window <= TimeSpan.Zero;

    /// <summary>Reading of the write counter; true when the installation has written almost nothing for <c>window</c>.</summary>
    public bool Observe(DateTimeOffset now, long? written)
    {
        if (Disabled || written is not { } bytes)
        {
            _Since = null;
            return false;
        }

        if (_Since is null || bytes < _Base || bytes - _Base >= minBytes)
        {
            _Since = now;
            _Base = bytes;
            return false;
        }

        return now - _Since.Value >= window;
    }
}
