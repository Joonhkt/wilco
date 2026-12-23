namespace Entities.Services;

/// <summary>
///     Number of the reloads of a list: only the answer of the last requested reload is displayed. Filters changed quickly launch
///     several reads; an old answer arriving after the new one is ignored instead of mixing with it.
/// </summary>
public sealed class RequestSequence
{
    private long _Current;

    /// <summary>Number of the last requested reload (that of a next page of the same list).</summary>
    public long Current => Interlocked.Read(ref _Current);

    /// <summary>New reload, which replaces the previous ones: its number.</summary>
    public long Next() => Interlocked.Increment(ref _Current);

    /// <summary>Is the answer of read <paramref name="request" /> still awaited (no reload requested since)?</summary>
    public bool IsCurrent(long request) => request == Current;
}
