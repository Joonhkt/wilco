namespace Wilco.Contrats;

/// <summary>Stage of an order tracked by the core.</summary>
public enum EtatOrdreEnVol
{
    /// <summary>Sent, no result yet.</summary>
    EnVol,
    /// <summary>Result received.</summary>
    Termine,
    /// <summary>Disconnection while in flight: outcome to ask the connector again, never replayed.</summary>
    IssueInconnue,
}

/// <summary>
///     Tracking of the orders sent by the core to a connector. On disconnection, orders in flight move to "unknown outcome":
///     they are never sent again (a number only leaves once); on return the core asks for their outcome again, kept
///     <paramref name="dureeIssue" /> (15 min by default) from the result or the disconnection. An order still in flight is kept up to
///     <see cref="PlafondEnVol" /> (beyond the longest orders: node update, moved ISO). Pure core, injected clock,
///     thread-safe.
/// </summary>
public sealed class OrdresEnVol(TimeProvider temps, TimeSpan dureeIssue)
{
    /// <summary>Age beyond which an order left in flight (without result or disconnection) is forgotten: bounds memory, never an ongoing order.</summary>
    public static readonly TimeSpan PlafondEnVol = TimeSpan.FromHours(6);

    private sealed record Suivi(DateTimeOffset Depart, EtatOrdreEnVol Etat, Resultat? Resultat)
    {
        /// <summary>Time of the last change of stage (departure, result or disconnection).</summary>
        public DateTimeOffset Depuis { get; init; } = Depart;
    }

    private readonly Lock _Verrou = new();
    private readonly Dictionary<string, Suivi> _Ordres = new(StringComparer.Ordinal);

    /// <summary>Tracking with the design retention time (15 min).</summary>
    public OrdresEnVol(TimeProvider temps) : this(temps, TimeSpan.FromMinutes(15))
    {
    }

    /// <summary>
    ///     Notes the departure of order <paramref name="id" />; false (do not send) if this number has already left. A reading is not tracked
    ///     (no. 50): there is nothing to avoid replaying, and its data does not stay 15 min in memory.
    /// </summary>
    public bool Envoyer(string id, bool lecture = false)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        if (lecture)
            return true;
        DateTimeOffset maintenant = temps.GetUtcNow();
        lock (_Verrou)
        {
            Purger(maintenant);
            return _Ordres.TryAdd(id, new Suivi(maintenant, EtatOrdreEnVol.EnVol, null));
        }
    }

    /// <summary>
    ///     Records the result received for an order in flight or with an unknown outcome (answer to asking again); false if the order is not
    ///     tracked or already finished.
    /// </summary>
    public bool Terminer(Resultat resultat)
    {
        ArgumentNullException.ThrowIfNull(resultat);
        lock (_Verrou)
        {
            if (!_Ordres.TryGetValue(resultat.Ordre, out Suivi? suivi) || suivi.Etat == EtatOrdreEnVol.Termine)
                return false;
            _Ordres[resultat.Ordre] = suivi with { Etat = EtatOrdreEnVol.Termine, Resultat = resultat, Depuis = temps.GetUtcNow() };
            return true;
        }
    }

    /// <summary>Link cut: orders in flight move to unknown outcome; returns their numbers, to ask for again on return.</summary>
    public IReadOnlyList<string> Couper()
    {
        DateTimeOffset maintenant = temps.GetUtcNow();
        lock (_Verrou)
        {
            List<string> inconnus = _Ordres.Where(o => o.Value.Etat == EtatOrdreEnVol.EnVol).Select(o => o.Key).ToList();
            foreach (string id in inconnus)
                _Ordres[id] = _Ordres[id] with { Etat = EtatOrdreEnVol.IssueInconnue, Depuis = maintenant };
            return inconnus;
        }
    }

    /// <summary>Session replaced: only the orders <paramref name="ids" /> still in flight move to unknown outcome (to ask for again); returns those.</summary>
    public IReadOnlyList<string> Couper(IEnumerable<string> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        DateTimeOffset maintenant = temps.GetUtcNow();
        lock (_Verrou)
        {
            List<string> inconnus = ids.Where(id => _Ordres.TryGetValue(id, out Suivi? suivi) && suivi.Etat == EtatOrdreEnVol.EnVol).ToList();
            foreach (string id in inconnus)
                _Ordres[id] = _Ordres[id] with { Etat = EtatOrdreEnVol.IssueInconnue, Depuis = maintenant };
            return inconnus;
        }
    }

    /// <summary>Stage of order <paramref name="id" />, null if it is not (or no longer) tracked.</summary>
    public EtatOrdreEnVol? Etat(string id)
    {
        lock (_Verrou)
            return _Ordres.TryGetValue(id, out Suivi? suivi) ? suivi.Etat : null;
    }

    /// <summary>Result received for order <paramref name="id" />, null otherwise.</summary>
    public Resultat? ResultatDe(string id)
    {
        lock (_Verrou)
            return _Ordres.TryGetValue(id, out Suivi? suivi) ? suivi.Resultat : null;
    }

    private void Purger(DateTimeOffset maintenant)
    {
        foreach (string id in _Ordres.Where(o => o.Value.Etat == EtatOrdreEnVol.EnVol
                         ? maintenant - o.Value.Depart > PlafondEnVol
                         : maintenant - o.Value.Depuis > dureeIssue).Select(o => o.Key).ToList())
            _Ordres.Remove(id);
    }
}
