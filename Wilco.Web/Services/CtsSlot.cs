namespace Wilco.Services;

/// <summary>
///     Slot for a component's cancellation token: typing delay, read replaced by the next one, lifetime of the page.
///     A source is never cancelled after being disposed: each source leaves the slot by atomic exchange, then is cancelled and
///     disposed only once by whoever took it out. <see cref="Dispose" /> can be called several times and never throws (an exception
///     in a component's Dispose kills the Blazor circuit: "reload the page").
/// </summary>
public sealed class CtsSlot : IDisposable
{
    private static readonly CancellationToken _Cancelled = new(canceled: true);
    private CancellationTokenSource? _Current;
    private int _Disposed;

    /// <summary>Token of the current source, created on the first call; an already cancelled token once the slot is released.</summary>
    public CancellationToken Token
    {
        get
        {
            if (Volatile.Read(ref _Disposed) != 0)
                return _Cancelled;
            var current = Volatile.Read(ref _Current);
            if (current is null)
            {
                var fresh = new CancellationTokenSource();
                current = Interlocked.CompareExchange(ref _Current, fresh, null) ?? fresh;
                if (!ReferenceEquals(current, fresh))
                    fresh.Dispose();
                if (Volatile.Read(ref _Disposed) != 0)
                    Release(Interlocked.Exchange(ref _Current, null));
            }

            return TokenOf(current);
        }
    }

    /// <summary>Cancels and disposes the current source, puts in a new one and returns its token (an already cancelled token if the slot is
    /// released).</summary>
    public CancellationToken Renew()
    {
        var fresh = new CancellationTokenSource();
        var token = fresh.Token;
        Release(Interlocked.Exchange(ref _Current, fresh));
        if (Volatile.Read(ref _Disposed) != 0)
            Release(Interlocked.Exchange(ref _Current, null));
        return token;
    }

    /// <summary>Cancels and disposes the current source, if there is one; the next <see cref="Token" /> or <see cref="Renew" /> creates a new one.</summary>
    public void Cancel() => Release(Interlocked.Exchange(ref _Current, null));

    public void Dispose()
    {
        Interlocked.Exchange(ref _Disposed, 1);
        Release(Interlocked.Exchange(ref _Current, null));
    }

    private static CancellationToken TokenOf(CancellationTokenSource source)
    {
        try
        {
            return source.Token;
        }
        catch (ObjectDisposedException)
        {
            // Taken out and disposed in the meantime by another thread: it was cancelled before being disposed.
            return _Cancelled;
        }
    }

    private static void Release(CancellationTokenSource? source)
    {
        if (source is null)
            return;
        try
        {
            source.Cancel();
        }
        catch (AggregateException)
        {
            // A callback registered on the token threw: that is the business of whoever registered it, never of the disposal.
        }
        finally
        {
            source.Dispose();
        }
    }
}
