namespace Wilco.Api.Services;

/// <summary>
///     Gates with decreasing capacity, one per key (local-disk migrations of an emptied node): N runs at the same time at the start
///     (the person's choice), one less at each load-related failure, never below 1, never raised again as long as the key lives. The runs
///     in progress beyond the new capacity finish; only the following ones wait. A key lives as long as a step uses it.
/// </summary>
internal sealed class AdaptiveGates
{
    private readonly Lock _Lock = new();
    private readonly Dictionary<string, Entry> _Entries = new(StringComparer.Ordinal);

    /// <summary>Keys in use.</summary>
    public int Count
    {
        get
        {
            lock (_Lock)
                return _Entries.Count;
        }
    }

    /// <summary>Joins the key (without taking a slot); the first step sets the starting capacity (at least 1).</summary>
    public Holder Join(string key, int capacity)
    {
        lock (_Lock)
        {
            if (!_Entries.TryGetValue(key, out var entry))
                _Entries[key] = entry = new Entry(Math.Max(1, capacity));
            entry.Users++;
            return new Holder(this, key, entry);
        }
    }

    private void Leave(string key, Entry entry)
    {
        lock (_Lock)
        {
            if (--entry.Users <= 0)
                _Entries.Remove(key);
        }
    }

    internal sealed class Entry(int capacity)
    {
        private readonly Queue<TaskCompletionSource> _Waiting = new();
        public int Users { get; set; }
        public int Capacity { get; private set; } = capacity;
        public int Running { get; private set; }

        public bool TryTake()
        {
            lock (_Waiting)
            {
                if (Running >= Capacity || _Waiting.Count > 0)
                    return false;
                Running++;
                return true;
            }
        }

        public async Task TakeAsync(CancellationToken ct)
        {
            TaskCompletionSource waiter;
            lock (_Waiting)
            {
                if (Running < Capacity && _Waiting.Count == 0)
                {
                    Running++;
                    return;
                }

                waiter = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _Waiting.Enqueue(waiter);
            }

            await using (ct.Register(() => waiter.TrySetCanceled(ct)))
                await waiter.Task;
        }

        public void Give()
        {
            lock (_Waiting)
            {
                Running--;
                Wake();
            }
        }

        /// <summary>One slot less (floor 1); returns the remaining capacity.</summary>
        public int Lower()
        {
            lock (_Waiting)
                return Capacity = Math.Max(1, Capacity - 1);
        }

        private void Wake()
        {
            while (Running < Capacity && _Waiting.TryDequeue(out var next))
            {
                if (next.TrySetResult())
                    Running++;
            }
        }
    }

    /// <summary>Slot of a step on a key: taken or not, given back on request (question, new attempt), left at the end.</summary>
    public sealed class Holder : IDisposable
    {
        private readonly AdaptiveGates _Owner;
        private readonly string _Key;
        private readonly Entry _Entry;
        private bool _Disposed;

        internal Holder(AdaptiveGates owner, string key, Entry entry) => (_Owner, _Key, _Entry) = (owner, key, entry);

        /// <summary>A slot is held by this step.</summary>
        public bool Held { get; private set; }

        /// <summary>Current capacity of the key.</summary>
        public int Capacity => _Entry.Capacity;

        /// <summary>Takes a slot if one is free; false: must wait.</summary>
        public bool TryEnter() => Held || (Held = _Entry.TryTake());

        /// <summary>Waits for a slot.</summary>
        public async Task EnterAsync(CancellationToken ct)
        {
            if (Held)
                return;
            await _Entry.TakeAsync(ct);
            Held = true;
        }

        /// <summary>Gives the slot back (question, new attempt, end of the step).</summary>
        public void Exit()
        {
            if (!Held)
                return;
            Held = false;
            _Entry.Give();
        }

        /// <summary>Load-related failure: one slot less for the next ones (floor 1); returns the remaining capacity.</summary>
        public int Lower() => _Entry.Lower();

        public void Dispose()
        {
            if (_Disposed)
                return;
            _Disposed = true;
            Exit();
            _Owner.Leave(_Key, _Entry);
        }
    }
}
