namespace Entities.Services;

/// <summary>
///     Read done once and shared (session rights…), but retried at the next request if it failed (API restarted,
///     outage): without this, a failed first load would stay frozen until the page is reloaded. Pure core, tested.
/// </summary>
public sealed class RetriedLoad<T>(Func<Task<(bool Ok, T? Value)>> load) where T : class
{
    private Task<(bool Ok, T? Value)>? _Loading;

    /// <summary>Result of the running or successful read; a failed read is relaunched.</summary>
    public async Task<T?> GetAsync()
    {
        var loading = _Loading;
        if (loading is null || (loading.IsCompleted && (loading.IsFaulted || !loading.Result.Ok)))
            _Loading = loading = load();
        return (await loading).Value;
    }

    /// <summary>Reads again without waiting for a failure (after a change of rights or of "view as").</summary>
    public async Task<T?> ReloadAsync()
    {
        var loading = _Loading = load();
        return (await loading).Value;
    }
}
