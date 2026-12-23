namespace Wilco.Api.Services;

/// <summary>
///     In-process locks, one per key: a read-then-write in the database (a person's row, target of a mute, memory of a push) does not
///     interleave with another on the same key. A key is only kept while a call holds or waits for it.
/// </summary>
internal sealed class KeyedLocks
{
    private readonly Lock _Sync = new();
    private readonly Dictionary<string, Gate> _Gates = new(StringComparer.Ordinal);

    /// <summary>Keys held or awaited right now.</summary>
    internal int Count
    {
        get
        {
            lock (_Sync)
                return _Gates.Count;
        }
    }

    /// <summary>Waits for the lock of <paramref name="key" />; it is returned on Dispose.</summary>
    public async Task<IDisposable> EnterAsync(string key, CancellationToken ct)
    {
        Gate? gate;
        lock (_Sync)
        {
            if (!_Gates.TryGetValue(key, out gate))
                _Gates[key] = gate = new Gate();
            gate.Users++;
        }

        try
        {
            await gate.Semaphore.WaitAsync(ct);
        }
        catch
        {
            Leave(key, gate, false);
            throw;
        }

        return new Held(this, key, gate);
    }

    private void Leave(string key, Gate gate, bool held)
    {
        if (held)
            gate.Semaphore.Release();
        lock (_Sync)
        {
            if (--gate.Users > 0)
                return;
            _Gates.Remove(key);
            gate.Semaphore.Dispose();
        }
    }

    private sealed class Gate
    {
        public SemaphoreSlim Semaphore { get; } = new(1, 1);

        /// <summary>Calls holding or waiting for this lock (under the table lock).</summary>
        public int Users { get; set; }
    }

    private sealed class Held(KeyedLocks owner, string key, Gate gate) : IDisposable
    {
        private int _Released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _Released, 1) == 0)
                owner.Leave(key, gate, true);
        }
    }
}
