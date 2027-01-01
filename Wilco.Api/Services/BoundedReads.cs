namespace Wilco.Api.Services;

/// <summary>Reads run a few at a time: appliances, nodes, VMs or lists are never all asked at once.</summary>
internal static class BoundedReads
{
    /// <summary>Like <see cref="Task.WhenAll{TResult}(IEnumerable{Task{TResult}})" /> (same order), at most <paramref name="parallel" /> at a time.</summary>
    public static async Task<TResult[]> WhenAllAsync<T, TResult>(IReadOnlyCollection<T> items, long parallel, Func<T, Task<TResult>> read, CancellationToken ct)
    {
        using var gate = new SemaphoreSlim((int)Math.Clamp(parallel, 1, int.MaxValue));
        return await Task.WhenAll(items.Select(async item =>
        {
            await gate.WaitAsync(ct);
            try
            {
                return await read(item);
            }
            finally
            {
                gate.Release();
            }
        }));
    }
}
