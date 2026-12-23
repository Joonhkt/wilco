using System.Globalization;
using Entities.Services;
using Wilco.Contrats;

namespace Wilco.Connecteur.Zone;

/// <summary>
///     Line of the connector's order log: what is judged (number, datacenter, kind of body) and its outcome (status, code), never
///     the payload nor a secret. <see cref="Empreinte" /> = SHA-256(<see cref="Precedente" /> ‖ content): a line modified, removed or
///     inserted breaks the chain.
/// </summary>
public sealed record LigneJournal(
    long Numero,
    DateTimeOffset Horodatage,
    string Ordre,
    string Datacenter,
    string Corps,
    StatutResultat Statut,
    string Code,
    string Precedente,
    string Empreinte)
{
    /// <summary>Head of an empty chain.</summary>
    public const string Origine = "0000000000000000000000000000000000000000000000000000000000000000";

    /// <summary>Hashed content (fields separated by a tab, which is removed from the values).</summary>
    internal static string Contenu(long numero, DateTimeOffset horodatage, string ordre, string datacenter, string corps, StatutResultat statut,
        string code) =>
        string.Join('\t', numero.ToString(CultureInfo.InvariantCulture), horodatage.UtcTicks.ToString(CultureInfo.InvariantCulture), Net(ordre),
            Net(datacenter), Net(corps), statut.ToString(), Net(code));

    internal static string Hacher(string precedente, string contenu) =>
        TextRules.Sha256Hex(precedente + "\n" + contenu);

    private static string Net(string valeur) => valeur.Replace('\t', ' ').Replace('\n', ' ');
}

/// <summary>
///     Chained log of the orders judged by the connector, with outcomes kept for the core to ask again after a disconnection
///     (<paramref name="dureeIssue" />, 15 min by default). Pure core, injected clock, thread-safe.
/// </summary>
/// <param name="temps">Clock.</param>
/// <param name="dureeIssue">Time during which the outcome of an order remains readable by the core.</param>
/// <param name="sortie">Output of each line (host log), called under the lock in chain order.</param>
public sealed class JournalOrdres(TimeProvider temps, TimeSpan dureeIssue, Action<LigneJournal>? sortie = null)
{
    private readonly Lock _Verrou = new();
    private readonly Dictionary<string, (DateTimeOffset Quand, Resultat Resultat)> _Issues = new(StringComparer.Ordinal);
    private long _Numero;

    public JournalOrdres(TimeProvider temps, Action<LigneJournal>? sortie = null) : this(temps, TimeSpan.FromMinutes(15), sortie)
    {
    }

    /// <summary>Fingerprint of the last line (sent to the core in <see cref="Bonjour.DerniereTeteAudit" />).</summary>
    public string Tete { get; private set; } = LigneJournal.Origine;

    /// <summary>Logs a judged order, accepted or refused, and keeps its outcome (if its number is known, readings excluded) for the core to ask again.</summary>
    /// <param name="ordre">Order number (empty if the envelope could not be read).</param>
    /// <param name="datacenter">Targeted datacenter, empty if unknown.</param>
    /// <param name="corps">Kind of body (ecriture, autoriser…).</param>
    /// <param name="resultat">Outcome.</param>
    public LigneJournal Noter(string ordre, string datacenter, string corps, Resultat resultat)
    {
        ArgumentNullException.ThrowIfNull(resultat);
        var maintenant = temps.GetUtcNow();
        lock (_Verrou)
        {
            var numero = ++_Numero;
            var code = resultat.Code ?? "";
            var empreinte = LigneJournal.Hacher(Tete, LigneJournal.Contenu(numero, maintenant, ordre, datacenter, corps, resultat.Statut, code));
            var ligne = new LigneJournal(numero, maintenant, ordre, datacenter, corps, resultat.Statut, code, Tete, empreinte);
            Tete = empreinte;
            Purger(maintenant);
            // A reading can be redone without risk: its outcome (whole data) is not kept (no. 50); the line stays in the chain.
            if (ordre.Length > 0 && corps != "lecture")
                _Issues.TryAdd(ordre, (maintenant, resultat));
            sortie?.Invoke(ligne);
            return ligne;
        }
    }

    /// <summary>Outcome of an order judged less than the retention time ago, null otherwise (never received, or forgotten).</summary>
    public Resultat? Issue(string ordre)
    {
        lock (_Verrou)
        {
            Purger(temps.GetUtcNow());
            return _Issues.TryGetValue(ordre, out var issue) ? issue.Resultat : null;
        }
    }

    /// <summary>True if each line is properly chained to the previous one from <paramref name="depart" /> (none modified, removed, inserted).</summary>
    public static bool VerifierChaine(IReadOnlyList<LigneJournal> lignes, string depart = LigneJournal.Origine)
    {
        var precedente = depart;
        long? numero = null;
        foreach (var ligne in lignes)
        {
            if (ligne.Precedente != precedente || (numero is { } n && ligne.Numero != n + 1))
                return false;
            var attendue = LigneJournal.Hacher(precedente,
                LigneJournal.Contenu(ligne.Numero, ligne.Horodatage, ligne.Ordre, ligne.Datacenter, ligne.Corps, ligne.Statut, ligne.Code));
            if (ligne.Empreinte != attendue)
                return false;
            precedente = ligne.Empreinte;
            numero = ligne.Numero;
        }

        return true;
    }

    private void Purger(DateTimeOffset maintenant)
    {
        foreach (var id in _Issues.Where(i => maintenant - i.Value.Quand > dureeIssue).Select(i => i.Key).ToList())
            _Issues.Remove(id);
    }
}
