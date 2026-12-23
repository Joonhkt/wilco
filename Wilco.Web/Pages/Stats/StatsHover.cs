namespace Wilco.Pages.Stats;

/// <summary>
///     Synchronized hover of the charts of a stats page (the mouse is everywhere at once, with the info):
///     the time hovered in one chart, read by all the others, which draw their line
///     and bubble there. The page creates it and cascades it; notifications are grouped to one per screen frame (60 Hz).
/// </summary>
public sealed class StatsHover
{
    private const int FrameMilliseconds = 16;
    private int _Pending;

    /// <summary>Hovered time; null when no chart is hovered.</summary>
    public DateTimeOffset? At { get; private set; }

    /// <summary>Hovered chart (it already shows its own line and bubble, without waiting for the server).</summary>
    public object? Source { get; private set; }

    /// <summary>Raised at most once per screen frame, with the latest time.</summary>
    public event Action? Changed;

    public void Set(DateTimeOffset at, object source)
    {
        if (At == at && ReferenceEquals(Source, source))
            return;
        (At, Source) = (at, source);
        Schedule();
    }

    /// <summary>The <paramref name="source" /> chart is no longer hovered; no effect if another one has already taken over.</summary>
    public void Clear(object source)
    {
        if (!ReferenceEquals(Source, source))
            return;
        (At, Source) = (null, null);
        Schedule();
    }

    private void Schedule()
    {
        if (Interlocked.Exchange(ref _Pending, 1) == 1)
            return;
        _ = FlushAsync();
    }

    private async Task FlushAsync()
    {
        await Task.Delay(FrameMilliseconds);
        Volatile.Write(ref _Pending, 0);
        Changed?.Invoke();
    }
}
