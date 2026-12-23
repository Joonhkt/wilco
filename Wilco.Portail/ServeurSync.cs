using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Wilco.Contrats;

namespace Wilco.Portail;

/// <summary>
///     Portal side of the link: receives a message from the core, stores it, and answers with the requests never sent. The portal only
///     speaks in reply: it opens nothing and sends nothing on its own.
/// </summary>
public sealed class ServeurSync(MagasinPortail magasin, TimeProvider horloge, TimeSpan? validiteDemande = null, TimeSpan? conservation = null,
    AnnuairePortail? annuaire = null, ThemeActifPortail? theme = null, ReglagesPoussesPortail? reglagesPousses = null, TimeSpan? validiteRestauration = null)
{
    // Split push in progress: pages received in order, applied all at once on the last one.
    private PousseeVues? _Lot;
    private List<VueClient> _VuesDuLot = [];

    /// <summary>Processes a message from the core; null = message refused (type expected from the portal to the core, or unknown version).</summary>
    public DemandesPortail? Recevoir(MessageSync message)
    {
        switch (message)
        {
            case PousseeVues { V: RegleSync.Version } poussee
                when poussee.Vues.All(v => RegleSync.EstCodeClient(v.Client) && v.Serveurs.All(s => RegleSync.EstIdServeur(s.Id)))
                     && poussee.Annuaire?.EstBienFormee() != false:
                if (Assembler(poussee) is { } entiere)
                {
                    magasin.RemplacerVues(entiere, horloge.GetUtcNow());
                    // Push without a directory: the core has none (or no longer); login through the directory closes.
                    annuaire?.Remplacer(entiere.Annuaire);
                    // Core theme: taken if valid; if absent, the portal keeps the one it has.
                    theme?.Recevoir(entiere.Theme);
                    // Core screen settings: taken if they are within bounds; if absent or refused, the previous ones remain.
                    reglagesPousses?.Recevoir(entiere.Reglages);
                }

                break;
            case IssuesDemandes { V: RegleSync.Version } issues:
                magasin.AppliquerIssues(issues);
                // No outcome: the core confirms that the view already received is still the right one (nothing has changed).
                if (issues.Issues.Count == 0)
                    magasin.NoterConfirmation(horloge.GetUtcNow());
                break;
            default:
                return null;
        }

        var maintenant = horloge.GetUtcNow();
        if (conservation is { } duree)
            magasin.Purger(maintenant, duree);
        return new DemandesPortail(magasin.PrendreATransmettre(maintenant, validiteDemande, validiteRestauration));
    }

    /// <summary>
    ///     The whole push, or null as long as a split push is not complete. A page out of order, from another emission or wrongly numbered
    ///     drops the batch (the views kept remain the previous ones; the core sends everything again on the next round).
    /// </summary>
    private PousseeVues? Assembler(PousseeVues page)
    {
        if (page.Partie is null && page.Parties is null)
        {
            _Lot = null;
            return page;
        }

        var valable = page is { Partie: { } n, Parties: { } total } && total is >= 1 and <= DecoupageSync.PagesMax && n >= 1 && n <= total
                      && (n == 1 || (_Lot is { } lot && lot.Emise == page.Emise && lot.Parties == total && lot.Partie == n - 1 && page.Annuaire is null && page.Theme is null && page.Reglages is null));
        if (!valable)
        {
            _Lot = null;
            _VuesDuLot = [];
            return null;
        }

        if (page.Partie == 1)
        {
            _Lot = page;
            _VuesDuLot = [.. page.Vues];
        }
        else
        {
            _VuesDuLot.AddRange(page.Vues);
            _Lot = _Lot! with { Partie = page.Partie };
        }

        if (page.Partie != page.Parties)
            return null;
        var entiere = _Lot with { Vues = _VuesDuLot, Partie = null, Parties = null };
        _Lot = null;
        _VuesDuLot = [];
        return entiere;
    }
}

/// <summary>
///     Client certificate accepted on the synchronisation port: the core's only (pinned SHA-256 fingerprint), within its validity
///     period, and only on <see cref="RegleSync.Chemin" /> (certificate bound to the path).
/// </summary>
public static class ControleCertificat
{
    public static bool EstCoeur(X509Certificate2? certificat, IReadOnlyCollection<string> empreintes, DateTimeOffset maintenant)
    {
        if (certificat is null || empreintes.Count == 0)
            return false;
        if (maintenant < certificat.NotBefore.ToUniversalTime() || maintenant > certificat.NotAfter.ToUniversalTime())
            return false;
        var empreinte = Convert.ToHexString(certificat.GetCertHash(HashAlgorithmName.SHA256));
        return empreintes.Any(e => string.Equals(Normaliser(e), empreinte, StringComparison.Ordinal));
    }

    public static bool Autorise(string? chemin, X509Certificate2? certificat, IReadOnlyCollection<string> empreintes, DateTimeOffset maintenant) =>
        string.Equals(chemin, RegleSync.Chemin, StringComparison.Ordinal) && EstCoeur(certificat, empreintes, maintenant);

    private static string Normaliser(string empreinte) => empreinte.Replace(":", "", StringComparison.Ordinal).Trim().ToUpperInvariant();
}
