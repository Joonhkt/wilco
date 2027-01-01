using System.Buffers.Text;
using System.Security.Cryptography;

namespace Wilco.Contrats;

/// <summary>
///     Signed envelope of an order: <c>{ v, kid, charge, sig }</c>. The bytes of the payload are signed (UTF-8 JSON, in base64url), without
///     canonicalization; the verifier only reads the verified payload.
/// </summary>
/// <param name="V">Contract version (must be the one written in the payload).</param>
/// <param name="Kid">Identifier of the core key that signed.</param>
/// <param name="Charge">Bytes of the order, in base64url.</param>
/// <param name="Sig">ECDSA P-256 / SHA-256 signature of these bytes (IEEE P1363 format, 64 bytes), in base64url.</param>
public sealed record EnveloppeSignee(int V, string Kid, string Charge, string Sig)
{
    /// <summary>Never the content of the order (a form may carry a secret).</summary>
    public override string ToString() => $"EnveloppeSignee {{ V = {V}, Kid = {Kid}, Charge = {Charge.Length} car. }}";
}

/// <summary>Common checks of the contract keys.</summary>
internal static class ClesContrat
{
    /// <summary>OID of the P-256 curve (secp256r1), the one of ES256 passkeys.</summary>
    private const string _OidP256 = "1.2.840.10045.3.1.7";

    /// <summary>Size of an ECDSA P-256 signature in IEEE P1363 format.</summary>
    internal const int TailleSignature = 64;

    internal static bool EstP256(ECDsa cle)
    {
        ECCurve courbe = cle.ExportParameters(false).Curve;
        return courbe.IsNamed && courbe.Oid.Value == _OidP256;
    }
}

/// <summary>Signs the orders with the core's private key (ECDSA P-256 / SHA-256). Does not dispose of the received key.</summary>
public sealed class SignataireOrdres
{
    private readonly string _Kid;
    private readonly ECDsa _Cle;

    /// <summary>Signer for key <paramref name="kid" />; refuses a key that is not on P-256.</summary>
    public SignataireOrdres(string kid, ECDsa clePrivee)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(kid);
        ArgumentNullException.ThrowIfNull(clePrivee);
        if (!ClesContrat.EstP256(clePrivee))
            throw new ArgumentException("La clé du cœur doit être ECDSA P-256.", nameof(clePrivee));
        _Kid = kid;
        _Cle = clePrivee;
    }

    /// <summary>Identifier of the signing key.</summary>
    public string Kid => _Kid;

    /// <summary>Signed envelope of the order, in the version written in the order.</summary>
    public EnveloppeSignee Signer(Ordre ordre)
    {
        ArgumentNullException.ThrowIfNull(ordre);
        return Signer(ordre.V, SerialisationContrat.Ecrire(ordre));
    }

    /// <summary>Announcement of a new core key, signed by this one (the previous one).</summary>
    public EnveloppeSignee Signer(AnnonceCle annonce)
    {
        ArgumentNullException.ThrowIfNull(annonce);
        if (!string.Equals(annonce.Precedente, _Kid, StringComparison.Ordinal))
            throw new ArgumentException("Une annonce est signée par la clé qu'elle remplace.", nameof(annonce));
        return Signer(VersionsContrat.Courante, SerialisationContrat.Ecrire(annonce));
    }

    private EnveloppeSignee Signer(int v, byte[] charge)
    {
        return new EnveloppeSignee(v, _Kid, Base64Url.EncodeToString(charge), Base64Url.EncodeToString(Signature(charge)));
    }

    /// <summary>Signature of these bytes, 64 bytes: the orders of the modules have an envelope of their own.</summary>
    internal byte[] Signature(byte[] charge) => _Cle.SignData(charge, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
}

/// <summary>
///     Announcement of a new core key (rotation), signed by the key it replaces: the connector adds it to its keyring
///     and no longer accepts the old one beyond <see cref="FinPrecedente" /> (adjustable overlap, 24 h by default).
/// </summary>
/// <param name="Nature">Always <see cref="NatureAttendue" />: an order envelope never passes for an announcement.</param>
/// <param name="Kid">Identifier of the new key.</param>
/// <param name="ClePublique">New public key (SPKI DER, base64url).</param>
/// <param name="Precedente">Identifier of the replaced key, the one signing the announcement.</param>
/// <param name="Emise">Time of the rotation.</param>
/// <param name="FinPrecedente">End of the overlap: the old key is refused afterwards.</param>
/// <param name="Preuve">
///     Signature of the rotation by an admin passkey (production arming by passkey): scope "wilco-rotation-v1" bound to
///     <see cref="Kid" /> and <see cref="ClePublique" />. Null otherwise; absent from the JSON when it is null (contract 1, optional).
/// </param>
public sealed record AnnonceCle(string Nature, string Kid, string ClePublique, string Precedente, DateTimeOffset Emise, DateTimeOffset FinPrecedente,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    PreuvePasskey? Preuve = null)
{
    /// <summary>Kind of a key announcement.</summary>
    public const string NatureAttendue = "annonce-cle-coeur";

    /// <summary>Longest overlap accepted by a connector.</summary>
    public static readonly TimeSpan RecouvrementMax = TimeSpan.FromDays(30);
}

/// <summary>Outcome of a key announcement received by a connector.</summary>
public enum IssueAnnonce
{
    /// <summary>New key added; the old one now has an end.</summary>
    Acceptee,

    /// <summary>Key already known (announcement sent again at each connection): nothing changes.</summary>
    DejaConnue,

    /// <summary>Bad signature, signing key unknown, revoked or expired, malformed announcement or revoked key: nothing changes.</summary>
    Refusee,
}

/// <summary>Known public key of a keyring, for saving it (SPKI in base64url, end if any).</summary>
public sealed record CleConnue(string Kid, string ClePublique, DateTimeOffset? Fin);

/// <summary>Savable state of a <see cref="TrousseauCles" />: valid keys and revoked identifiers (never a private key).</summary>
public sealed record EtatTrousseau(IReadOnlyList<CleConnue> Cles, IReadOnlyList<string> Revoquees);

/// <summary>State of a core key in a <see cref="TrousseauCles" />.</summary>
public enum EtatCle
{
    Inconnue,
    Active,
    Revoquee,
}

/// <summary>
///     Public keys of the core known to a connector. A revoked key never comes back (same <c>kid</c> refused when added). Thread-safe.
/// </summary>
public sealed class TrousseauCles : IDisposable
{
    private readonly Lock _Verrou = new();
    private readonly Dictionary<string, ECDsa> _Actives = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> _Fins = new(StringComparer.Ordinal);
    private readonly HashSet<string> _Revoquees = new(StringComparer.Ordinal);
    private readonly List<ECDsa> _ALiberer = [];

    /// <summary>
    ///     Adds the public key (SubjectPublicKeyInfo DER) <paramref name="kid" />, valid until <paramref name="fin" /> if given;
    ///     refuses a key outside P-256 or an already seen kid.
    /// </summary>
    public void Ajouter(string kid, ReadOnlySpan<byte> clePubliqueSpki, DateTimeOffset? fin = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(kid);
        ECDsa cle = ECDsa.Create();
        try
        {
            cle.ImportSubjectPublicKeyInfo(clePubliqueSpki, out _);
            if (!ClesContrat.EstP256(cle))
                throw new ArgumentException("La clé du cœur doit être ECDSA P-256.", nameof(clePubliqueSpki));
            lock (_Verrou)
            {
                if (_Actives.ContainsKey(kid) || _Revoquees.Contains(kid))
                    throw new ArgumentException("Identifiant de clé déjà connu.", nameof(kid));
                _Actives[kid] = cle;
                if (fin is { } f)
                    _Fins[kid] = f;
                _ALiberer.Add(cle);
            }
        }
        catch
        {
            cle.Dispose();
            throw;
        }
    }

    /// <summary>Revokes the key: any order it signed is refused from now on.</summary>
    public void Revoquer(string kid)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(kid);
        lock (_Verrou)
        {
            _Actives.Remove(kid);
            _Fins.Remove(kid);
            _Revoquees.Add(kid);
        }
    }

    /// <summary>Identifiers of the active keys (end of overlap included).</summary>
    public IReadOnlyList<string> Actives
    {
        get
        {
            lock (_Verrou)
                return [.. _Actives.Keys.Order(StringComparer.Ordinal)];
        }
    }

    /// <summary>State of key <paramref name="kid" />; at <paramref name="maintenant" />, a key past its end is revoked.</summary>
    public EtatCle Etat(string kid, DateTimeOffset? maintenant = null)
    {
        lock (_Verrou)
        {
            if (maintenant is { } m)
                Expirer(kid, m);
            return _Revoquees.Contains(kid) ? EtatCle.Revoquee : _Actives.ContainsKey(kid) ? EtatCle.Active : EtatCle.Inconnue;
        }
    }

    /// <summary>
    ///     Verifies the signature of <paramref name="donnees" /> by the active key <paramref name="kid" /> (revoked if its end has passed at
    ///     <paramref name="maintenant" />). Under the lock: a concurrent revocation takes effect before or after, never during.
    /// </summary>
    internal EtatCle Verifier(string kid, ReadOnlySpan<byte> donnees, ReadOnlySpan<byte> signature, out bool signatureValide,
        DateTimeOffset? maintenant = null)
    {
        signatureValide = false;
        lock (_Verrou)
        {
            if (maintenant is { } m)
                Expirer(kid, m);
            if (_Revoquees.Contains(kid))
                return EtatCle.Revoquee;
            if (!_Actives.TryGetValue(kid, out ECDsa? cle))
                return EtatCle.Inconnue;
            signatureValide = signature.Length == ClesContrat.TailleSignature
                && cle.VerifyData(donnees, signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            return EtatCle.Active;
        }
    }

    /// <summary>
    ///     Announcement of a new key (rotation): accepted if signed by the head key (active, with no overlap end set), well formed, for the
    ///     key that signs it, with an overlap of at most <see cref="AnnonceCle.RecouvrementMax" />; the new key comes in, the old one
    ///     is no longer accepted after <see cref="AnnonceCle.FinPrecedente" />. An already known key changes nothing; a revoked key does not come back.
    /// </summary>
    /// <param name="enveloppe">Announcement signed by the head key.</param>
    /// <param name="maintenant">Time of judgment.</param>
    /// <param name="annonce">Announcement read, if its signature is valid.</param>
    /// <param name="garde">
    ///     One more check of an authentic and well-formed announcement, before adding the key (admin passkey on the rotation): false = refused.
    /// </param>
    public IssueAnnonce Accepter(EnveloppeSignee? enveloppe, DateTimeOffset maintenant, out AnnonceCle? annonce, Func<AnnonceCle, bool>? garde = null)
    {
        annonce = null;
        if (enveloppe is null || string.IsNullOrEmpty(enveloppe.Kid) || enveloppe.Charge is null || enveloppe.Sig is null
            || enveloppe.Charge.Length > 8192 || !Decoder(enveloppe.Charge, out byte[] charge) || !Decoder(enveloppe.Sig, out byte[] sig))
            return IssueAnnonce.Refusee;
        // Replayed announcement of an already active key (the signer may have expired since): nothing to change, nothing to report; this unverified
        // reading accepts nothing and does not get out.
        if (SerialisationContrat.LireAnnonce(charge) is { Kid: { Length: > 0 } dejaLue } && Etat(dejaLue) == EtatCle.Active)
            return IssueAnnonce.DejaConnue;
        if (Verifier(enveloppe.Kid, charge, sig, out bool signatureValide, maintenant) != EtatCle.Active || !signatureValide)
            return IssueAnnonce.Refusee;

        // Charge authentique : on peut la lire.
        AnnonceCle? lue = SerialisationContrat.LireAnnonce(charge);
        if (lue is null || lue.Nature != AnnonceCle.NatureAttendue || !string.Equals(lue.Precedente, enveloppe.Kid, StringComparison.Ordinal)
            || string.IsNullOrWhiteSpace(lue.Kid) || lue.Kid == lue.Precedente || lue.FinPrecedente < lue.Emise
            || lue.FinPrecedente - lue.Emise > AnnonceCle.RecouvrementMax || lue.FinPrecedente > maintenant + AnnonceCle.RecouvrementMax
            || !Decoder(lue.ClePublique, out byte[] spki))
            return IssueAnnonce.Refusee;
        annonce = lue;
        switch (Etat(lue.Kid))
        {
            case EtatCle.Active:
                return IssueAnnonce.DejaConnue;
            case EtatCle.Revoquee:
                return IssueAnnonce.Refusee;
        }

        if (garde is not null && !garde(lue))
            return IssueAnnonce.Refusee;

        // Only the head key announces: an already replaced key (end set), during its overlap, no longer introduces anything.
        lock (_Verrou)
        {
            if (_Fins.ContainsKey(enveloppe.Kid))
                return IssueAnnonce.Refusee;
        }

        try
        {
            Ajouter(lue.Kid, spki);
        }
        catch (Exception ex) when (ex is ArgumentException or CryptographicException)
        {
            return IssueAnnonce.Refusee;
        }

        lock (_Verrou)
        {
            if (_Actives.ContainsKey(enveloppe.Kid))
                _Fins[enveloppe.Kid] = _Fins.TryGetValue(enveloppe.Kid, out DateTimeOffset fin) && fin < lue.FinPrecedente ? fin : lue.FinPrecedente;
        }

        return IssueAnnonce.Acceptee;
    }

    /// <summary>State to save (public keys, ends, revoked identifiers).</summary>
    public EtatTrousseau Exporter()
    {
        lock (_Verrou)
        {
            return new EtatTrousseau(
                [
                    .. _Actives.OrderBy(c => c.Key, StringComparer.Ordinal).Select(c => new CleConnue(c.Key,
                        Base64Url.EncodeToString(c.Value.ExportSubjectPublicKeyInfo()), _Fins.TryGetValue(c.Key, out DateTimeOffset f) ? f : null))
                ],
                [.. _Revoquees.Order(StringComparer.Ordinal)]);
        }
    }

    /// <summary>Keyring re-read from its saved state; an unreadable key is ignored, a revocation is never lost.</summary>
    public static TrousseauCles Charger(EtatTrousseau etat)
    {
        ArgumentNullException.ThrowIfNull(etat);
        var trousseau = new TrousseauCles();
        foreach (string kid in etat.Revoquees.Where(k => !string.IsNullOrWhiteSpace(k)))
            trousseau.Revoquer(kid);
        foreach (CleConnue cle in etat.Cles)
        {
            if (trousseau.Etat(cle.Kid) != EtatCle.Inconnue || !Decoder(cle.ClePublique, out byte[] spki))
                continue;
            try
            {
                trousseau.Ajouter(cle.Kid, spki, cle.Fin);
            }
            catch (Exception ex) when (ex is ArgumentException or CryptographicException)
            {
                // Unreadable key: ignored (it cannot sign anything that would be accepted).
            }
        }

        return trousseau;
    }

    /// <summary>Under the lock: a key past its end becomes revoked.</summary>
    private void Expirer(string kid, DateTimeOffset maintenant)
    {
        if (_Fins.TryGetValue(kid, out DateTimeOffset fin) && maintenant >= fin)
        {
            _Actives.Remove(kid);
            _Fins.Remove(kid);
            _Revoquees.Add(kid);
        }
    }

    private static bool Decoder(string texte, out byte[] octets)
    {
        try
        {
            octets = Base64Url.DecodeFromChars(texte);
            return true;
        }
        catch (FormatException)
        {
            octets = [];
            return false;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_Verrou)
        {
            foreach (ECDsa cle in _ALiberer)
                cle.Dispose();
            _ALiberer.Clear();
            _Actives.Clear();
            _Fins.Clear();
        }
    }
}

/// <summary>Single-use numbers of the orders.</summary>
public static class NumeroOrdre
{
    /// <summary>Length of a number: 128 bits in hexadecimal.</summary>
    public const int Longueur = 32;

    /// <summary>New number, drawn by the cryptographic generator.</summary>
    public static string Nouveau() => RandomNumberGenerator.GetHexString(Longueur, lowercase: true);

    /// <summary>True for 32 lowercase hexadecimal digits.</summary>
    public static bool EstValide(string? numero) =>
        numero is { Length: Longueur } && numero.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
}

/// <summary>
///     Contract versions: the core speaks N and N-1; N only adds optional fields, any breaking change bumps N; a connector
///     older than N-1 is refused.
/// </summary>
public static class VersionsContrat
{
    /// <summary>Version N of this code.</summary>
    public const int Courante = 1;

    /// <summary>True if <paramref name="version" /> is N or N-1 (and at least 1).</summary>
    public static bool EstAcceptee(int version, int courante = Courante) => version >= 1 && (version == courante || version == courante - 1);

    /// <summary>
    ///     Version to speak with a connector announcing <paramref name="versionsConnecteur" />: the highest one accepted on both sides, or
    ///     null (connector refused, to be reported in wilco status).
    /// </summary>
    public static int? Negocier(IEnumerable<int> versionsConnecteur, int courante = Courante)
    {
        ArgumentNullException.ThrowIfNull(versionsConnecteur);
        int? retenue = null;
        foreach (int v in versionsConnecteur)
            if (EstAcceptee(v, courante) && (retenue is null || v > retenue))
                retenue = v;
        return retenue;
    }
}
