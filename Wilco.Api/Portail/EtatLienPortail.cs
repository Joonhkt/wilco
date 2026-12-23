namespace Wilco.Api.Portail;

/// <summary>
///     What the core knows about the /sync link to the portal (wilco Status page, Health): configured or not, open or cut, duration of the last
///     exchange (the "ping"), expiry of the certificate presented by the portal. Written by <see cref="SynchroPortail" />, read by Status.
/// </summary>
public sealed class EtatLienPortail(TimeProvider temps)
{
    private readonly Lock _Verrou = new();
    private bool _Configure;
    private bool _Connecte;
    private DateTimeOffset? _Depuis;
    private DateTimeOffset? _DernierEchange;
    private DateTimeOffset? _Echeance;
    private TimeSpan? _Ping;
    private string? _Hote;
    private (int Pages, IReadOnlyList<string> Allegees, IReadOnlyList<string> Ecartees) _Poussee = (0, [], []);

    /// <summary>Last view pushed: number of messages, clients slimmed down and set aside (alert of the wilco Status page).</summary>
    public (int Pages, IReadOnlyList<string> Allegees, IReadOnlyList<string> Ecartees) DernierePoussee()
    {
        lock (_Verrou)
            return _Poussee;
    }

    public void Poussee(int pages, IReadOnlyList<string> allegees, IReadOnlyList<string> ecartees)
    {
        lock (_Verrou)
            _Poussee = (pages, allegees, ecartees);
    }

    /// <summary>Consistent snapshot of the measurements.</summary>
    public (bool Configure, bool Connecte, DateTimeOffset? Depuis, DateTimeOffset? DernierEchange, DateTimeOffset? Echeance, TimeSpan? Ping, string? Hote) Lire()
    {
        lock (_Verrou)
            return (_Configure, _Connecte, _Depuis, _DernierEchange, _Echeance, _Ping, _Hote);
    }

    /// <summary>A portal address is configured: the page shows the DMZ.</summary>
    public void Configurer(string hote)
    {
        lock (_Verrou)
        {
            _Configure = true;
            _Hote = hote;
        }
    }

    /// <summary>Link open; <paramref name="echeance" />: end of the certificate that the portal presented.</summary>
    public void Ouvert(DateTimeOffset? echeance)
    {
        lock (_Verrou)
        {
            _Connecte = true;
            _Depuis = temps.GetUtcNow();
            _DernierEchange = _Depuis;
            _Echeance = echeance;
            _Ping = null;
        }
    }

    /// <summary>A successful exchange round: its duration is the ping.</summary>
    public void Echange(TimeSpan duree)
    {
        lock (_Verrou)
        {
            _Ping = duree;
            _DernierEchange = temps.GetUtcNow();
        }
    }

    /// <summary>Link cut (the last exchange and the expiry remain known).</summary>
    public void Coupe()
    {
        lock (_Verrou)
            _Connecte = false;
    }
}
