using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text.Json;
using Wilco.Connecteur.Coffre;
using Wilco.Contrats;

namespace Wilco.Api.Tunnel;

/// <summary>
///     Signing key of the core's orders: in the vault (never in the database, a log or a DTO), so the same after
///     a restart; enrolled connectors still recognize it. Rotation: new key announced signed by the old one, the old one
///     accepted during the overlap; announcements still in overlap are sent again at each connection of a connector. Without vault
///     (tests): in memory. Thread-safe.
/// </summary>
public sealed class ClesCoeur : IDisposable
{
    private static readonly CleSecret _Coffre = CleSecret.DuCoeur("signature-coeur");
    private static readonly JsonSerializerOptions _Json = new() { WriteIndented = false };

    /// <summary>
    ///     Duration during which an announcement is still replayed after the end of its overlap (no. 6): a connector switched off longer than
    ///     the overlap still learns the new key when it reconnects (its own copy of the old key has no end).
    /// </summary>
    public static readonly TimeSpan GardeApresFin = TimeSpan.FromDays(30);
    private readonly Lock _Verrou = new();
    private readonly ICoffreSecrets? _CoffreSecrets;
    private readonly TimeProvider _Temps;
    private readonly List<ECDsa> _ALiberer = [];
    private ECDsa _Cle;
    private SignataireOrdres _Signataire;
    private List<AnnonceGardee> _Annonces;
    private ECDsa? _Preparee;

    private ClesCoeur(ICoffreSecrets? coffre, TimeProvider temps, ECDsa cle, List<AnnonceGardee> annonces)
    {
        _CoffreSecrets = coffre;
        _Temps = temps;
        _Cle = cle;
        _ALiberer.Add(cle);
        _Signataire = new SignataireOrdres(KidDe(cle), cle);
        _Annonces = annonces;
    }

    /// <summary>
    ///     Key read again from the vault, or born and stored at first startup; without vault, in memory. Never recreated when connectors are
    ///     linked (<paramref name="creationInterdite" />, no. 42): they would not recognize it.
    /// </summary>
    public static ClesCoeur ChargerOuCreer(ICoffreSecrets? coffre, TimeProvider temps, bool creationInterdite = false)
    {
        ArgumentNullException.ThrowIfNull(temps);
        if (coffre?.Lire(_Coffre) is { } texte && JsonSerializer.Deserialize<Rangement>(texte, _Json) is { Pem.Length: > 0 } rangement)
        {
            var cle = ECDsa.Create();
            cle.ImportFromPem(rangement.Pem);
            return new ClesCoeur(coffre, temps, cle, [.. rangement.Annonces ?? []]);
        }

        if (coffre is not null && creationInterdite)
            throw new InvalidOperationException(ServiceEnrolement.RestaurerCoffre);
        var cles = new ClesCoeur(coffre, temps, ECDsa.Create(ECCurve.NamedCurves.nistP256), []);
        cles.Ranger();
        return cles;
    }

    /// <summary>After a rotation (outside the lock): the announcement, for the connector's keyring in memory.</summary>
    public event Action<EnveloppeSignee>? Renouvelee;

    /// <summary>Identifier of the current key.</summary>
    public string Kid
    {
        get
        {
            lock (_Verrou)
                return _Signataire.Kid;
        }
    }

    /// <summary>Current public key (SPKI DER), given to the connector at enrollment.</summary>
    public byte[] ClePublique
    {
        get
        {
            lock (_Verrou)
                return _Cle.ExportSubjectPublicKeyInfo();
        }
    }

    /// <summary>Signer of the current key (to be taken again at each order: it changes on rotation).</summary>
    public SignataireOrdres Signataire
    {
        get
        {
            lock (_Verrou)
                return _Signataire;
        }
    }

    /// <summary>
    ///     Announcements whose overlap is still running or ended less than <see cref="GardeApresFin" /> ago, from the oldest to the
    ///     most recent: sent again at each connection (a connector that already knows them changes nothing).
    /// </summary>
    public IReadOnlyList<EnveloppeSignee> Annonces
    {
        get
        {
            var maintenant = _Temps.GetUtcNow();
            lock (_Verrou)
                return [.. _Annonces.Where(a => Gardee(a, maintenant)).Select(a => a.Enveloppe)];
        }
    }

    /// <summary>
    ///     Birth time of the current key: that of the rotation that announced it; null for the original key (or when its announcement
    ///     is no longer kept).
    /// </summary>
    public DateTimeOffset? Depuis
    {
        get
        {
            lock (_Verrou)
            {
                if (_Annonces.Count == 0)
                    return null;
                var annonce = SerialisationContrat.LireAnnonce(Base64Url.DecodeFromChars(_Annonces[^1].Enveloppe.Charge));
                return annonce?.Kid == _Signataire.Kid ? annonce.Emise : null;
            }
        }
    }

    /// <summary>End of the overlap of the replaced key <paramref name="kid" />, null if it was not replaced (or no longer kept).</summary>
    public DateTimeOffset? FinDe(string kid)
    {
        lock (_Verrou)
            return _Annonces.LastOrDefault(a => a.Enveloppe.Kid == kid)?.Fin;
    }

    /// <summary>
    ///     Rotation: new key, announcement signed by the old one (accepted until now + <paramref name="recouvrement" />), stored in the
    ///     vault before being used. Returns the announcement, to push to the connectors.
    /// </summary>
    /// <param name="recouvrement">Duration during which the old key remains accepted.</param>
    /// <param name="preuve">
    ///     Signature of the rotation by an admin passkey (production arming by passkey), bound to the prepared key (<see cref="Preparer" />):
    ///     the new key is then that one, and the proof goes into the announcement. Null: new key drawn here, announcement without proof.
    /// </param>
    public EnveloppeSignee Renouveler(TimeSpan recouvrement, PreuvePasskey? preuve = null)
    {
        if (recouvrement <= TimeSpan.Zero || recouvrement > AnnonceCle.RecouvrementMax)
            throw new ArgumentOutOfRangeException(nameof(recouvrement));
        var maintenant = _Temps.GetUtcNow();
        EnveloppeSignee enveloppe;
        lock (_Verrou)
        {
            ECDsa nouvelle;
            if (preuve is null)
                nouvelle = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            else if (_Preparee is { } preparee && preuve.Datacenter == KidDe(preparee))
                nouvelle = preparee;
            else
                throw new InvalidOperationException("La passkey a signé une autre clé que celle préparée.");
            var annonce = new AnnonceCle(AnnonceCle.NatureAttendue, KidDe(nouvelle), Base64Url.EncodeToString(nouvelle.ExportSubjectPublicKeyInfo()),
                _Signataire.Kid, maintenant, maintenant + recouvrement, preuve);
            enveloppe = _Signataire.Signer(annonce);
            List<AnnonceGardee> annonces = [.. _Annonces.Where(a => Gardee(a, maintenant)), new AnnonceGardee(enveloppe, annonce.FinPrecedente)];
            // Stored in the vault BEFORE being used: a failing vault leaves the key in service and the prepared key as they are.
            try
            {
                Ranger(nouvelle, annonces);
            }
            catch
            {
                if (preuve is null)
                    nouvelle.Dispose();
                throw;
            }

            if (preuve is not null)
                _Preparee = null;
            _Annonces = annonces;
            // The old key stays alive until the end: an order signed just before can still be verified elsewhere.
            _ALiberer.Add(nouvelle);
            _Cle = nouvelle;
            _Signataire = new SignataireOrdres(annonce.Kid, nouvelle);
        }

        Renouvelee?.Invoke(enveloppe);
        return enveloppe;
    }

    /// <summary>
    ///     Prepares the next key, to be signed by an admin passkey before the rotation (<see cref="Renouveler" />): returns its
    ///     identifier and public key (SPKI, base64url). A preparation replaces the previous one; nothing changes before the rotation.
    /// </summary>
    public (string Kid, string ClePublique) Preparer()
    {
        var cle = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        lock (_Verrou)
        {
            _Preparee?.Dispose();
            _Preparee = cle;
            return (KidDe(cle), Base64Url.EncodeToString(cle.ExportSubjectPublicKeyInfo()));
        }
    }

    /// <summary>Identifier of a key: derived from its public key (stable from one startup to the next).</summary>
    public static string KidDe(ECDsa cle) => "coeur-" + Convert.ToHexStringLower(SHA256.HashData(cle.ExportSubjectPublicKeyInfo()))[..16];

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_Verrou)
        {
            foreach (var cle in _ALiberer.Where(c => !ReferenceEquals(c, _Cle)))
                cle.Dispose();
            _ALiberer.Clear();
            _Cle.Dispose();
            _Preparee?.Dispose();
        }
    }

    /// <summary>Never the key.</summary>
    public override string ToString() => $"{nameof(ClesCoeur)} {{ Kid = {Kid} }}";

    private static bool Gardee(AnnonceGardee annonce, DateTimeOffset maintenant) => annonce.Fin + GardeApresFin > maintenant;

    private void Ranger() => Ranger(_Cle, _Annonces);

    private void Ranger(ECDsa cle, List<AnnonceGardee> annonces) =>
        _CoffreSecrets?.Ecrire(_Coffre, JsonSerializer.Serialize(new Rangement(cle.ExportPkcs8PrivateKeyPem(), annonces), _Json));

    /// <summary>Announcement kept in the vault with the end of its overlap.</summary>
    private sealed record AnnonceGardee(EnveloppeSignee Enveloppe, DateTimeOffset Fin);

    /// <summary>Content of the vault: current private key (PKCS#8 PEM) and announcements.</summary>
    private sealed record Rangement(string Pem, List<AnnonceGardee>? Annonces)
    {
        public override string ToString() => $"{nameof(Rangement)} {{ Annonces = {Annonces?.Count ?? 0} }}";
    }
}
