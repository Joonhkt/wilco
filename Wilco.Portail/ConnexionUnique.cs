namespace Wilco.Portail;

/// <summary>
///     A single connection from the core at a time, but the most recent wins: when a new authenticated connection arrives, the old one is
///     cancelled (<see cref="Occupation.Remplacee" />) and the new one takes its place as soon as it is freed, at the latest after the
///     given delay. After a network outage, the core therefore no longer waits for the old dead socket to be detected.
/// </summary>
public sealed class ConnexionUnique(TimeSpan delai) : IDisposable
{
    private readonly SemaphoreSlim _Place = new(1, 1);
    private readonly Lock _Verrou = new();
    private CancellationTokenSource? _Courante;
    private long _Generation;

    public void Dispose()
    {
        lock (_Verrou)
            _Courante?.Dispose();
        _Place.Dispose();
    }

    /// <summary>The slot, or null if the occupant did not give it back in time (or if the request is abandoned).</summary>
    public async Task<Occupation?> OccuperAsync(CancellationToken ct)
    {
        long mienne;
        lock (_Verrou)
        {
            _Courante?.Cancel();
            mienne = ++_Generation;
        }

        try
        {
            if (!await _Place.WaitAsync(delai, ct))
            {
                Abandonner(mienne);
                return null;
            }
        }
        catch (OperationCanceledException)
        {
            Abandonner(mienne);
            return null;
        }

        var annulation = CancellationTokenSource.CreateLinkedTokenSource(ct);
        bool depassee;
        lock (_Verrou)
        {
            // A more recent connection is waiting too: the most recent wins, this one gives the slot back and gives up.
            depassee = _Generation != mienne;
            if (!depassee)
                _Courante = annulation;
        }

        if (depassee)
        {
            annulation.Dispose();
            _Place.Release();
            return null;
        }

        return new Occupation(this, annulation);
    }

    // The most recent request gives up: the previous one, still waiting, becomes the most recent again.
    private void Abandonner(long mienne)
    {
        lock (_Verrou)
            if (_Generation == mienne)
                _Generation--;
    }

    private void Liberer(CancellationTokenSource annulation)
    {
        lock (_Verrou)
            if (ReferenceEquals(_Courante, annulation))
                _Courante = null;
        annulation.Dispose();
        _Place.Release();
    }

    /// <summary>The slot taken; give it back (Dispose) at the end of the connection.</summary>
    public sealed class Occupation : IDisposable
    {
        private readonly ConnexionUnique _Parent;
        private readonly CancellationTokenSource _Annulation;
        private int _Rendue;

        internal Occupation(ConnexionUnique parent, CancellationTokenSource annulation)
        {
            _Parent = parent;
            _Annulation = annulation;
        }

        /// <summary>Cancelled when the connection is abandoned by the client or replaced by a more recent one.</summary>
        public CancellationToken Remplacee => _Annulation.Token;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _Rendue, 1) == 0)
                _Parent.Liberer(_Annulation);
        }
    }
}
