namespace Wilco.Api.Services;

/// <summary>
///     Last read of each key, forgotten on any modification: a read started before the forgetting (migration finished during
///     the read) is not kept, it would put the previous state back.
/// </summary>
internal sealed class GuardedLatest<T>
{
    private readonly Lock _Lock = new();
    private readonly Dictionary<string, T> _Values = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _Generations = new(StringComparer.Ordinal);

    /// <summary>Generation of the key at the start of a read, to hand back to <see cref="TrySet" />.</summary>
    public long Begin(string key)
    {
        lock (_Lock)
            return _Generations.GetValueOrDefault(key);
    }

    /// <summary>Keeps the read if the key has not been forgotten since it started.</summary>
    public bool TrySet(string key, long generation, T value)
    {
        lock (_Lock)
        {
            if (_Generations.GetValueOrDefault(key) != generation)
                return false;
            _Values[key] = value;
            return true;
        }
    }

    /// <summary>All the last reads kept.</summary>
    public IReadOnlyList<T> Values()
    {
        lock (_Lock)
            return [.. _Values.Values];
    }

    public bool TryGet(string key, out T value)
    {
        lock (_Lock)
            return _Values.TryGetValue(key, out value!);
    }

    /// <summary>Forgets the key; reads in progress will not be kept.</summary>
    public void Forget(string key)
    {
        lock (_Lock)
        {
            _Values.Remove(key);
            _Generations[key] = _Generations.GetValueOrDefault(key) + 1;
        }
    }
}
