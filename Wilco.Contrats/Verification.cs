using System.Buffers.Text;

namespace Wilco.Contrats;

/// <summary>Reason why the connector verifier refused an order.</summary>
public enum CodeRefus
{
    /// <summary>Unreadable or oversized envelope or payload, or invalid field.</summary>
    Malforme,
    /// <summary>Version outside N and N-1, or differing between the envelope and the payload.</summary>
    VersionRefusee,
    /// <summary>Core key unknown to this connector.</summary>
    CleInconnue,
    /// <summary>Core key revoked.</summary>
    CleRevoquee,
    /// <summary>Signature fausse.</summary>
    SignatureFausse,
    /// <summary>Order addressed to another connector.</summary>
    AutreDestinataire,
    /// <summary>Order expired.</summary>
    Expire,
    /// <summary>Validity duration beyond the maximum.</summary>
    DureeTropLongue,
    /// <summary>Issued in the future (beyond the tolerated clock skew).</summary>
    EmisDansLeFutur,
    /// <summary>Issued before the connector started (its seen numbers are lost on restart).</summary>
    EmisAvantDemarrage,
    /// <summary>Number already seen: replay.</summary>
    NumeroDejaVu,
    /// <summary>Too many numbers in memory: refuse rather than forget.</summary>
    RegistreSature,
    /// <summary>
    ///     Action that this connector cannot do remotely yet (or for which it does not have the target): refused rather than sent through another
    ///     route (the core has no route to a production).
    /// </summary>
    NonDisponibleADistance,
    /// <summary>Order in the name of the client portal's service account that does not carry a portal action.</summary>
    HorsPortail,
}

/// <summary>Outcome of the verification: the order read (accepted) or the refusal code.</summary>
public sealed record VerificationOrdre(Ordre? Ordre, CodeRefus? Refus)
{
    /// <summary>True if the order is accepted.</summary>
    public bool EstAccepte => Ordre is not null;

    internal static VerificationOrdre Accepte(Ordre ordre) => new(ordre, null);

    internal static VerificationOrdre Refuse(CodeRefus code) => new(null, code);
}

/// <summary>Verifier settings (read later from <c>ZoneSettings</c>; design default values).</summary>
public sealed record OptionsVerification
{
    /// <summary>Version N of the connector.</summary>
    public int VersionCourante { get; init; } = VersionsContrat.Courante;

    /// <summary>Maximum gap between issue and expiry.</summary>
    public TimeSpan ExpirationMax { get; init; } = TimeSpan.FromSeconds(120);

    /// <summary>Tolerated lead of the core clock over the connector clock.</summary>
    public TimeSpan DecalageHorloge { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>Maximum size of the decoded payload, in bytes.</summary>
    public int TailleMaxCharge { get; init; } = 256 * 1024;

    /// <summary>Maximum number of numbers kept in memory.</summary>
    public int CapaciteNumeros { get; init; } = 100_000;

    /// <summary>
    ///     True: also refuses the orders issued within the <see cref="DecalageHorloge" /> following startup (a core running ahead may have had
    ///     them executed just before a restart: their number is lost). Reserved to the remote connector; the connector in the app
    ///     resumes jobs when it starts and keeps the simple guard.
    /// </summary>
    public bool GardeDemarrageAvecDecalage { get; init; }
}

/// <summary>
///     Order verifier on the connector side (pure core, injected clock). Refuses: bad signature, unknown or revoked <c>kid</c>,
///     other recipient, expired, issued before startup, number already seen, version outside N/N-1. Only reads the payload after the signature.
///     A number is only consumed by an accepted order. Thread-safe.
/// </summary>
public sealed class VerificateurOrdres
{
    private readonly string _Connecteur;
    private readonly TrousseauCles _Trousseau;
    private readonly OptionsVerification _Options;
    private readonly TimeProvider _Temps;
    private readonly DateTimeOffset _Demarrage;
    private readonly RegistreNumeros _Numeros;

    /// <summary>Verifier of connector <paramref name="connecteur" />; its startup is the time of its creation.</summary>
    public VerificateurOrdres(string connecteur, TrousseauCles trousseau, OptionsVerification options, TimeProvider temps)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connecteur);
        ArgumentNullException.ThrowIfNull(trousseau);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(temps);
        _Connecteur = connecteur;
        _Trousseau = trousseau;
        _Options = options;
        _Temps = temps;
        _Demarrage = options.GardeDemarrageAvecDecalage ? temps.GetUtcNow() + options.DecalageHorloge : temps.GetUtcNow();
        _Numeros = new RegistreNumeros(options.CapaciteNumeros, temps);
    }

    /// <summary>Verifies the envelope and returns the accepted order, or the refusal code.</summary>
    public VerificationOrdre Verifier(EnveloppeSignee? enveloppe)
    {
        if (enveloppe is null || string.IsNullOrEmpty(enveloppe.Kid) || enveloppe.Charge is null || enveloppe.Sig is null)
            return VerificationOrdre.Refuse(CodeRefus.Malforme);
        if (!VersionsContrat.EstAcceptee(enveloppe.V, _Options.VersionCourante))
            return VerificationOrdre.Refuse(CodeRefus.VersionRefusee);
        if (Base64Url.GetMaxDecodedLength(enveloppe.Charge.Length) > _Options.TailleMaxCharge)
            return VerificationOrdre.Refuse(CodeRefus.Malforme);
        if (!Decoder(enveloppe.Charge, out byte[] charge) || !Decoder(enveloppe.Sig, out byte[] sig))
            return VerificationOrdre.Refuse(CodeRefus.Malforme);

        EtatCle etat = _Trousseau.Verifier(enveloppe.Kid, charge, sig, out bool signatureValide, _Temps.GetUtcNow());
        if (etat == EtatCle.Inconnue)
            return VerificationOrdre.Refuse(CodeRefus.CleInconnue);
        if (etat == EtatCle.Revoquee)
            return VerificationOrdre.Refuse(CodeRefus.CleRevoquee);
        if (!signatureValide)
            return VerificationOrdre.Refuse(CodeRefus.SignatureFausse);

        // Charge authentique : on peut la lire.
        Ordre? ordre = SerialisationContrat.LireOrdre(charge);
        if (ordre is null || !EstBienForme(ordre))
            return VerificationOrdre.Refuse(CodeRefus.Malforme);
        if (ordre.V != enveloppe.V)
            return VerificationOrdre.Refuse(CodeRefus.VersionRefusee);
        if (!string.Equals(ordre.Connecteur, _Connecteur, StringComparison.Ordinal))
            return VerificationOrdre.Refuse(CodeRefus.AutreDestinataire);

        DateTimeOffset maintenant = _Temps.GetUtcNow();
        if (ordre.Expire <= ordre.Emis)
            return VerificationOrdre.Refuse(CodeRefus.Malforme);
        if (ordre.Expire - ordre.Emis > _Options.ExpirationMax)
            return VerificationOrdre.Refuse(CodeRefus.DureeTropLongue);
        if (maintenant > ordre.Expire)
            return VerificationOrdre.Refuse(CodeRefus.Expire);
        if (ordre.Emis > maintenant + _Options.DecalageHorloge)
            return VerificationOrdre.Refuse(CodeRefus.EmisDansLeFutur);
        // Scope revocation: replaying it only revokes again; the core sends it as soon as it reconnects, even right after a startup.
        if (ordre.Emis < _Demarrage && ordre.Corps is not RevoquerPortees)
            return VerificationOrdre.Refuse(CodeRefus.EmisAvantDemarrage);

        return _Numeros.Consommer(ordre.Id, ordre.Expire) switch
        {
            ConsommationNumero.Neuf => VerificationOrdre.Accepte(ordre),
            ConsommationNumero.DejaVu => VerificationOrdre.Refuse(CodeRefus.NumeroDejaVu),
            ConsommationNumero.Expire => VerificationOrdre.Refuse(CodeRefus.Expire),
            _ => VerificationOrdre.Refuse(CodeRefus.RegistreSature),
        };
    }

    private static bool Decoder(string base64Url, out byte[] octets)
    {
        octets = [];
        if (!Base64Url.IsValid(base64Url))
            return false;
        octets = Base64Url.DecodeFromChars(base64Url);
        return true;
    }

    private static bool EstBienForme(Ordre ordre) =>
        NumeroOrdre.EstValide(ordre.Id)
        && !string.IsNullOrEmpty(ordre.Connecteur)
        && ordre.Emetteur is not null
        && Enum.IsDefined(ordre.Emetteur.Nature)
        && ordre.Corps switch
        {
            Ecriture e => Enum.IsDefined(e.Cible),
            OuvrirFlux f => Enum.IsDefined(f.Nature),
            null => false,
            _ => true,
        };
}

/// <summary>Outcome of consuming a number.</summary>
internal enum ConsommationNumero
{
    Neuf,
    DejaVu,
    Sature,
    /// <summary>Order that reached its deadline during verification: its number may have been purged, it is never new.</summary>
    Expire,
}

/// <summary>
///     Numbers already seen, kept until their order expires (beyond that, the order is refused as expired). Full: refused, never
///     forgotten early. Thread-safe.
/// </summary>
internal sealed class RegistreNumeros(int capacite, TimeProvider temps)
{
    private static readonly TimeSpan _IntervallePurge = TimeSpan.FromSeconds(10);

    private readonly Lock _Verrou = new();
    private readonly Dictionary<string, DateTimeOffset> _Vus = new(StringComparer.Ordinal);
    private DateTimeOffset _DernierePurge = DateTimeOffset.MinValue;

    internal int Nombre
    {
        get
        {
            lock (_Verrou)
                return _Vus.Count;
        }
    }

    internal ConsommationNumero Consommer(string numero, DateTimeOffset expire)
    {
        lock (_Verrou)
        {
            // Time read under the lock: a purge only removes numbers expired before it, so a purged number is expired here too
            // and its replay is refused as expired, never accepted as new.
            DateTimeOffset maintenant = temps.GetUtcNow();
            if (_Vus.ContainsKey(numero))
                return ConsommationNumero.DejaVu;
            if (expire < maintenant)
                return ConsommationNumero.Expire;
            if (_Vus.Count >= capacite || maintenant - _DernierePurge >= _IntervallePurge)
                Purger(maintenant);
            if (_Vus.Count >= capacite)
                return ConsommationNumero.Sature;
            _Vus[numero] = expire;
            return ConsommationNumero.Neuf;
        }
    }

    private void Purger(DateTimeOffset maintenant)
    {
        _DernierePurge = maintenant;
        foreach (KeyValuePair<string, DateTimeOffset> vu in _Vus.Where(v => v.Value < maintenant).ToList())
            _Vus.Remove(vu.Key);
    }
}
