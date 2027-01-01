namespace Entities.Services;

/// <summary>
///     Parallel reads (Logs): at most <c>limit</c> at a time, a separate timeout for each (counted from its start),
///     and a read that is too slow returns its "timed out" value without holding back the others. The results are in the order of the inputs.
/// </summary>
public static class BoundedParallel
{
    public static async Task<IReadOnlyList<TOut>> MapAsync<TIn, TOut>(IReadOnlyList<TIn> items, int limit, TimeSpan timeout,
        Func<TIn, CancellationToken, Task<TOut>> work, Func<TIn, TOut> onTimeout, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(work);
        ArgumentNullException.ThrowIfNull(onTimeout);
        using var gate = new SemaphoreSlim(Math.Max(1, limit));
        return await Task.WhenAll(items.Select(async item =>
        {
            await gate.WaitAsync(ct);
            try
            {
                using var source = CancellationTokenSource.CreateLinkedTokenSource(ct);
                source.CancelAfter(timeout);
                try
                {
                    return await work(item, source.Token);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    return onTimeout(item);
                }
            }
            finally
            {
                gate.Release();
            }
        }));
    }

    /// <summary>
    ///     Reads that bound their own time (Proxmox, SSH): at most <paramref name="limit" /> at a time, results in the order of the inputs.
    /// </summary>
    public static async Task<TOut[]> MapAsync<TIn, TOut>(IEnumerable<TIn> items, int limit, Func<TIn, Task<TOut>> work, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(work);
        using var gate = new SemaphoreSlim(Math.Max(1, limit));
        return await Task.WhenAll(items.Select(async item =>
        {
            await gate.WaitAsync(ct);
            try
            {
                return await work(item);
            }
            finally
            {
                gate.Release();
            }
        }));
    }

    /// <summary>
    ///     A time-bounded secondary read (list of Docker containers in the Logs): past the timeout, the fallback value,
    ///     without holding back the rest; a cancellation by the caller remains a cancellation.
    /// </summary>
    public static async Task<T> WithinAsync<T>(Func<CancellationToken, Task<T>> work, TimeSpan timeout, T fallback, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(work);
        using var source = CancellationTokenSource.CreateLinkedTokenSource(ct);
        source.CancelAfter(timeout);
        try
        {
            return await work(source.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return fallback;
        }
    }
}
