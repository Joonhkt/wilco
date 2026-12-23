using Wilco.Contrats;

namespace Wilco.Portail;

/// <summary>
///     Screen settings pushed by the core (<see cref="ReglagesEcransPortail" />), held in memory: the core sends them again on every
///     connection, so the portal has nothing to write to its disk. Before the first push, those of the portal configuration
///     (<see cref="ReglagesPortail.Lire" />, its defaults) are used.
/// </summary>
public sealed class ReglagesPoussesPortail
{
    private volatile ReglagesEcransPortail? _Courants;

    /// <summary>Takes the pushed settings if they are within bounds; if absent or refused, the previous ones remain.</summary>
    public void Recevoir(ReglagesEcransPortail? pousses)
    {
        if (pousses is not null && pousses.EstValide())
            _Courants = pousses;
    }

    /// <summary>The screen settings: those of the core if it pushed any, otherwise <paramref name="base" />.</summary>
    public ReglagesPortail Sur(ReglagesPortail @base) => _Courants is { } c
        ? @base with
        {
            SeuilAlertePourcent = c.SeuilAlertePourcent,
            DonneesAnciennesSecondes = c.DonneesAnciennesSecondes,
            ContactSupport = string.IsNullOrWhiteSpace(c.ContactSupport) ? null : c.ContactSupport.Trim()
        }
        : @base;
}
