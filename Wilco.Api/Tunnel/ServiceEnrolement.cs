using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Exceptions;
using Wilco.Connecteur.Coffre;
using Wilco.Connecteur.Tunnel;
using Wilco.Contrats;

namespace Wilco.Api.Tunnel;

/// <summary>Step of a connector in "Add a production".</summary>
public enum EtatEnrolement
{
    /// <summary>Token issued, the VM has not sent its request yet.</summary>
    AttenteDemande,

    /// <summary>Request received: link code to compare, then the admin's passkey (or arming).</summary>
    AttenteLiaison,

    /// <summary>Linked: certificate issued, its datacenters go through its tunnel.</summary>
    Lie,

    /// <summary>Canceled before linking, or token expired.</summary>
    Annule,

    /// <summary>Removed: certificate revoked, tunnel closed.</summary>
    Revoque
}

/// <summary>
///     A connector enrolled or being enrolled. The token and the pickup ticket are only kept hashed (SHA-256); no private
///     key here (it never leaves the VM).
/// </summary>
public sealed record EnrolementConnecteur(
    string Id,
    string Nom,
    IReadOnlyList<string> Datacenters,
    EtatEnrolement Etat,
    DateTimeOffset Cree,
    DateTimeOffset Expire,
    string CreePar,
    string? JetonHache = null,
    string? Demande = null,
    string? Code = null,
    string? RetraitHache = null,
    string? Certificat = null,
    string? Serie = null,
    DateTimeOffset? FinCertificat = null,
    string? LiePar = null,
    IReadOnlyList<string>? SeriesRevoquees = null,
    string? SeriePrecedente = null,
    DateTimeOffset? FinPrecedente = null,
    DateTimeOffset? RetraitDonne = null)
{
    public override string ToString() => $"{nameof(EnrolementConnecteur)} {{ Id = {Id}, Etat = {Etat}, Serie = {Serie} }}";
}

/// <summary>Response to the VM's request: pickup ticket (once) and internal CA (PEM), which the VM compares with the pinned fingerprint.</summary>
public sealed record ReponseDemande(string Retrait, string Ac)
{
    public override string ToString() => $"{nameof(ReponseDemande)} {{ Retrait = *** }}";
}

/// <summary>Certificate pickup by the VM: pending, ready (PEM certificate) or refused.</summary>
public sealed record ReponseRetrait(string Etat, string? Certificat, string? Ac)
{
    public const string Attente = "attente";
    public const string Pret = "pret";
    public const string Refuse = "refuse";
}

/// <summary>
///     Enrollment of the connectors outside the stack:
///     <list type="bullet">
///         <item>"Add a production": single-use 256-bit token, valid 1 h, kept hashed;</item>
///         <item>the VM sends its request (CSR) with the token: link code computed on both sides (<see cref="Liaison" />);</item>
///         <item>the admin links (passkey, or arming without passkey): the internal CA signs a 30-day certificate, which the VM picks up
///         once;</item>
///         <item>renewal through the tunnel with the current certificate; revocation ("Remove the connector");</item>
///         <item>the tunnel only admits the CURRENT certificate of a linked connector (allowlist of serial numbers).</item>
///     </list>
///     State written to a JSON file in the data folder at each change (nothing secret: hashes and public PEMs), then kept in memory: a change that
///     cannot be written did not happen, and says so.
/// </summary>
public sealed partial class ServiceEnrolement
{
    /// <summary>Validity of the enrollment token (decision: 1 h).</summary>
    public static readonly TimeSpan DureeJeton = TimeSpan.FromHours(1);

    /// <summary>Renewal accepted when the certificate has less than this left.</summary>
    public static readonly TimeSpan AvantFin = TimeSpan.FromDays(10);

    /// <summary>A picked-up certificate can be requested again once within this delay (write failed on the VM).</summary>
    public static readonly TimeSpan GardeRetrait = TimeSpan.FromMinutes(10);

    /// <summary>Renewals given to one connector in an hour: each one issues a certificate and keeps a serial number for ever.</summary>
    internal const int RenouvellementsParHeure = 3;

    private static readonly JsonSerializerOptions _Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly Lock _Verrou = new();
    private readonly Dictionary<string, (DateTimeOffset Debut, int Donnes)> _Renouvellements = new(StringComparer.Ordinal);
    // Never modified in place: replaced after the file (Ranger).
    private Dictionary<string, EnrolementConnecteur> _Tous = new(StringComparer.Ordinal);
    private readonly string? _Fichier;
    private readonly AcInterne _Ac;
    private readonly TimeProvider _Temps;
    private readonly ILogger _Logger;

    /// <summary>
    ///     True if the enrollments file lists a linked connector: its CA and the core key already exist, an empty vault does not create
    ///     others (no. 42). Unreadable file: true (caution).
    /// </summary>
    public static bool ConnecteursLies(string? fichier)
    {
        if (fichier is null || !File.Exists(fichier))
            return false;
        try
        {
            return (JsonSerializer.Deserialize<List<EnrolementConnecteur>>(File.ReadAllText(fichier), _Json) ?? [])
                .Any(e => e.Etat == EtatEnrolement.Lie);
        }
        catch (JsonException)
        {
            return true;
        }
    }

    /// <summary>Stop message when the vault has lost the CA or the core key while connectors are linked.</summary>
    public const string RestaurerCoffre = "Coffre sans clé de l'AC interne ou du cœur alors que des connecteurs sont liés : restaurer le volume connecteur-data (sinon tous les connecteurs sont à réenrôler)";

    public ServiceEnrolement(AcInterne ac, string? fichier, TimeProvider temps, ILogger<ServiceEnrolement> logger)
    {
        _Ac = ac;
        _Fichier = fichier;
        _Temps = temps;
        _Logger = logger;
        if (fichier is not null && File.Exists(fichier))
        {
            foreach (var e in JsonSerializer.Deserialize<List<EnrolementConnecteur>>(File.ReadAllText(fichier), _Json) ?? [])
                _Tous[e.Id] = e;
        }
    }

    /// <summary>AC interne.</summary>
    public AcInterne Ac => _Ac;

    /// <summary>Known connectors (most recent first).</summary>
    public IReadOnlyList<EnrolementConnecteur> Tous
    {
        get
        {
            lock (_Verrou)
                return [.. _Tous.Values.Select(Expirer).OrderByDescending(e => e.Cree)];
        }
    }

    /// <summary>Enrollment <paramref name="id" />, null if unknown.</summary>
    public EnrolementConnecteur? Trouver(string id)
    {
        lock (_Verrou)
            return _Tous.TryGetValue(id, out var e) ? Expirer(e) : null;
    }

    /// <summary>Linked connector serving this datacenter, null if it goes through the stack's connector.</summary>
    public string? ConnecteurDe(string datacenterId)
    {
        lock (_Verrou)
            return _Tous.Values.FirstOrDefault(e => e.Etat == EtatEnrolement.Lie && e.Datacenters.Contains(datacenterId, StringComparer.Ordinal))?.Id;
    }

    /// <summary>
    ///     "Add a production": new enrollment and its token (returned only once, kept hashed). Null if no datacenter, or if one is
    ///     already served by a linked connector (<see cref="ServiPar" /> says which).
    /// </summary>
    public (EnrolementConnecteur Enrolement, string Jeton)? Creer(string nom, IReadOnlyList<string> datacenters, string creePar) =>
        Creer(nom, datacenters, creePar, out _);

    /// <summary>
    ///     Like <see cref="Creer(string, IReadOnlyList{string}, string)" />; a link still pending on one of these datacenters (tab
    ///     closed without "Cancel") is replaced: canceled here, its token no longer works, returned in <paramref name="remplaces" /> for the audit.
    ///     An expired link no longer counts.
    /// </summary>
    public (EnrolementConnecteur Enrolement, string Jeton)? Creer(string nom, IReadOnlyList<string> datacenters, string creePar,
        out IReadOnlyList<EnrolementConnecteur> remplaces)
    {
        remplaces = [];
        var jeton = Base64Url(RandomNumberGenerator.GetBytes(32));
        var maintenant = _Temps.GetUtcNow();
        lock (_Verrou)
        {
            var actuels = _Tous.Values.Select(Expirer).ToList();
            if (datacenters.Count == 0 || actuels.Any(e => e.Etat == EtatEnrolement.Lie && e.Datacenters.Any(datacenters.Contains)))
                return null;
            var enAttente = actuels.Where(e => e.Etat is EtatEnrolement.AttenteDemande or EtatEnrolement.AttenteLiaison && e.Datacenters.Any(datacenters.Contains))
                .Select(e => e with { Etat = EtatEnrolement.Annule, JetonHache = null, RetraitHache = null, Demande = null }).ToList();
            var e = new EnrolementConnecteur(NouvelId(nom), Nom(nom), [.. datacenters.Distinct(StringComparer.Ordinal)], EtatEnrolement.AttenteDemande, maintenant,
                maintenant + DureeJeton, creePar, JetonHache: Hacher(jeton));
            Ranger([.. enAttente, e]);
            foreach (var annule in enAttente)
                _Logger.LogInformation("Enrôlement {Id} remplacé par une nouvelle liaison", annule.Id);
            remplaces = enAttente;
            return (e, jeton);
        }
    }

    /// <summary>First linked connector already serving one of these datacenters (real reason for a refusal of
    /// <see cref="Creer(string, IReadOnlyList{string}, string)" />).</summary>
    public EnrolementConnecteur? ServiPar(IReadOnlyList<string> datacenters)
    {
        lock (_Verrou)
            return _Tous.Values.FirstOrDefault(e => e.Etat == EtatEnrolement.Lie && e.Datacenters.Any(datacenters.Contains));
    }

    /// <summary>
    ///     Request from the VM: token valid, unused, not expired; request properly signed in P-256. The token is then consumed (single
    ///     use); the link code is computed from the received key. Null if refused (without saying why).
    /// </summary>
    public ReponseDemande? Demander(string? jeton, string? demande)
    {
        if (string.IsNullOrEmpty(jeton) || jeton.Length > 128 || AcInterne.ClePublique(demande) is not { } cle)
            return null;
        var hache = Hacher(jeton);
        lock (_Verrou)
        {
            var e = _Tous.Values.Select(Expirer).FirstOrDefault(x => x is { Etat: EtatEnrolement.AttenteDemande, JetonHache: { } h } && Egaux(h, hache));
            if (e is null)
                return null;
            var retrait = Base64Url(RandomNumberGenerator.GetBytes(32));
            Ranger(e with
            {
                Etat = EtatEnrolement.AttenteLiaison, JetonHache = null, Demande = demande, Code = Liaison.Code(cle, _Ac.Certificat.RawData),
                RetraitHache = Hacher(retrait)
            });
            _Logger.LogInformation("Enrôlement {Id} : demande reçue, liaison attendue", e.Id);
            return new ReponseDemande(retrait, _Ac.Certificat.ExportCertificatePem());
        }
    }

    /// <summary>
    ///     Linking by the admin (after the code was compared and their passkey, or their arming): the CA signs the request. Null if the enrollment
    ///     is not waiting for a link (unknown, expired, already linked, canceled). The connector gets its number here, which ends with the mark of its key:
    ///     not the one of the enrollment any more.
    /// </summary>
    public EnrolementConnecteur? Lier(string id, string par)
    {
        lock (_Verrou)
        {
            // Six digits, kept from before the long code: never enough to link.
            if (!_Tous.TryGetValue(id, out var brut) || Expirer(brut) is not { Etat: EtatEnrolement.AttenteLiaison, Code.Length: Liaison.LongueurTexte } e
                || AcInterne.ClePublique(e.Demande) is not { } cle)
                return null;
            var numero = Liaison.Numero(id, cle);
            using var certificat = _Ac.Emettre(e.Demande, numero, _Temps.GetUtcNow());
            if (certificat is null)
                return null;
            var lie = e with
            {
                Id = numero, Etat = EtatEnrolement.Lie, Demande = null, Certificat = certificat.ExportCertificatePem(), Serie = certificat.SerialNumber,
                FinCertificat = certificat.NotAfter.ToUniversalTime(), LiePar = par
            };
            var suivant = new Dictionary<string, EnrolementConnecteur>(_Tous, StringComparer.Ordinal) { [numero] = lie };
            suivant.Remove(id);
            Ranger(suivant);
            _Logger.LogInformation("Connecteur {Id} lié par {Admin}, certificat {Serie} jusqu'au {Fin:O}", numero, par, lie.Serie, lie.FinCertificat);
            return lie;
        }
    }

    /// <summary>
    ///     Pickup by the VM with its ticket: pending, then the certificate; the ticket is only consumed at the second pickup after "pret",
    ///     or <see cref="GardeRetrait" /> after the first (a VM that could not write the certificate asks for it again); refused otherwise.
    /// </summary>
    public ReponseRetrait Retirer(string? retrait)
    {
        if (string.IsNullOrEmpty(retrait) || retrait.Length > 128)
            return new ReponseRetrait(ReponseRetrait.Refuse, null, null);
        var hache = Hacher(retrait);
        lock (_Verrou)
        {
            var e = _Tous.Values.Select(Expirer).FirstOrDefault(x => x.RetraitHache is { } h && Egaux(h, hache));
            switch (e)
            {
                case { Etat: EtatEnrolement.AttenteLiaison }:
                    return new ReponseRetrait(ReponseRetrait.Attente, null, null);
                case { Etat: EtatEnrolement.Lie, RetraitDonne: { } donne } when _Temps.GetUtcNow() - donne > GardeRetrait:
                    Ranger(e with { RetraitHache = null, RetraitDonne = null });
                    return new ReponseRetrait(ReponseRetrait.Refuse, null, null);
                case { Etat: EtatEnrolement.Lie }:
                    Ranger(e.RetraitDonne is null ? e with { RetraitDonne = _Temps.GetUtcNow() } : e with { RetraitHache = null, RetraitDonne = null });
                    return new ReponseRetrait(ReponseRetrait.Pret, e.Certificat, _Ac.Certificat.ExportCertificatePem());
                default:
                    return new ReponseRetrait(ReponseRetrait.Refuse, null, null);
            }
        }
    }

    /// <summary>
    ///     Renewal requested through the tunnel, with the CURRENT certificate of this connector, in its last 10 days: new
    ///     certificate; the old one remains admitted until the first connection with the new one (no. 4: a certificate never written by the VM does
    ///     not force it to re-enroll), then moves to the revoked ones. Requested again with the old one, the never used certificate is revoked.
    ///     Null if refused, beyond <see cref="RenouvellementsParHeure" />, or if the file cannot be written.
    /// </summary>
    public string? Renouveler(string id, string serieEnCours, string? demande)
    {
        lock (_Verrou)
        {
            var maintenant = _Temps.GetUtcNow();
            if (!_Tous.TryGetValue(id, out var e) || e.Etat != EtatEnrolement.Lie)
                return null;
            var depuisPrecedent = e.SeriePrecedente is not null && string.Equals(e.SeriePrecedente, serieEnCours, StringComparison.OrdinalIgnoreCase);
            if (!depuisPrecedent && !string.Equals(e.Serie, serieEnCours, StringComparison.OrdinalIgnoreCase))
                return null;
            if ((depuisPrecedent ? e.FinPrecedente : e.FinCertificat) is not { } fin || fin <= maintenant || fin - maintenant > AvantFin)
                return null;
            // Asked again after a certificate that the VM could not write, never in a loop.
            var (debut, donnes) = _Renouvellements.TryGetValue(id, out var recents) && maintenant - recents.Debut < TimeSpan.FromHours(1) ? recents : (maintenant, 0);
            if (donnes >= RenouvellementsParHeure)
            {
                _Logger.LogWarning("Connecteur {Id} : renouvellement refusé, déjà {Nombre} en une heure", id, donnes);
                return null;
            }

            using var certificat = _Ac.Emettre(demande, id, maintenant);
            if (certificat is null)
                return null;
            _Renouvellements[id] = (debut, donnes + 1);
            var pem = certificat.ExportCertificatePem();
            IReadOnlyList<string> revoquees = depuisPrecedent || e.SeriePrecedente is null
                ? [.. e.SeriesRevoquees ?? [], .. depuisPrecedent ? [e.Serie!] : Array.Empty<string>()]
                : [.. e.SeriesRevoquees ?? [], e.SeriePrecedente];
            if (!EssayerRanger(e with
                {
                    Certificat = pem, Serie = certificat.SerialNumber, FinCertificat = certificat.NotAfter.ToUniversalTime(),
                    SeriePrecedente = depuisPrecedent ? e.SeriePrecedente : e.Serie, FinPrecedente = depuisPrecedent ? e.FinPrecedente : e.FinCertificat,
                    SeriesRevoquees = revoquees
                }))
                return null;
            _Logger.LogInformation("Connecteur {Id} : certificat renouvelé ({Ancien} → {Nouveau})", id, e.Serie, certificat.SerialNumber);
            return pem;
        }
    }

    /// <summary>
    ///     Cancels an enrollment in progress or removes a linked connector (certificate revoked). Null if unknown or already finished, or if it is linked and
    ///     <paramref name="lieAdmis" /> is false: the caller only checked that it could cancel an enrollment.
    /// </summary>
    public EnrolementConnecteur? Revoquer(string id, bool lieAdmis = true)
    {
        lock (_Verrou)
        {
            if (!_Tous.TryGetValue(id, out var brut) || Expirer(brut) is not { Etat: not (EtatEnrolement.Annule or EtatEnrolement.Revoque) } e
                || (e.Etat == EtatEnrolement.Lie && !lieAdmis))
                return null;
            var fini = e.Etat == EtatEnrolement.Lie
                ? e with
                {
                    Etat = EtatEnrolement.Revoque, RetraitHache = null, SeriePrecedente = null, FinPrecedente = null,
                    SeriesRevoquees = [.. e.SeriesRevoquees ?? [], e.Serie!, .. e.SeriePrecedente is { } p ? [p] : Array.Empty<string>()]
                }
                : e with { Etat = EtatEnrolement.Annule, JetonHache = null, RetraitHache = null, Demande = null };
            Ranger(fini);
            _Logger.LogInformation("Connecteur {Id} : {Etat}", id, fini.Etat);
            return fini;
        }
    }

    /// <summary>
    ///     True if this connector certificate is admitted by the tunnel: linked connector, and it is its current certificate, or the previous one
    ///     as long as the new one has not been used (no. 4). The first connection with the new one revokes the previous one; a revoked one or that of a
    ///     removed connector is refused.
    /// </summary>
    public bool Admis(IdentiteCertificat identite, X509Certificate2 certificat)
    {
        if (identite.Role != RoleCertificat.Connecteur)
            return false;
        lock (_Verrou)
        {
            if (!_Tous.TryGetValue(identite.Id, out var e) || e.Etat != EtatEnrolement.Lie)
                return false;
            if (string.Equals(e.Serie, certificat.SerialNumber, StringComparison.OrdinalIgnoreCase))
            {
                // Not written: the production stays reachable, the previous certificate is revoked at the next connection or ends by itself.
                if (e.SeriePrecedente is { } precedente
                    && EssayerRanger(e with { SeriePrecedente = null, FinPrecedente = null, SeriesRevoquees = [.. e.SeriesRevoquees ?? [], precedente] }))
                {
                    _Logger.LogInformation("Connecteur {Id} : nouveau certificat en service, {Ancien} révoqué", e.Id, precedente);
                }

                return true;
            }

            return e.SeriePrecedente is { } p && string.Equals(p, certificat.SerialNumber, StringComparison.OrdinalIgnoreCase)
                && e.FinPrecedente > _Temps.GetUtcNow();
        }
    }

    // Token expired: the unlinked enrollment becomes canceled (in memory, and in the file at the next change).
    private EnrolementConnecteur Expirer(EnrolementConnecteur e) =>
        e.Etat is EtatEnrolement.AttenteDemande or EtatEnrolement.AttenteLiaison && _Temps.GetUtcNow() > e.Expire
            ? e with { Etat = EtatEnrolement.Annule, JetonHache = null, RetraitHache = null, Demande = null }
            : e;

    private void Ranger(params IReadOnlyList<EnrolementConnecteur> changes)
    {
        var suivant = new Dictionary<string, EnrolementConnecteur>(_Tous, StringComparer.Ordinal);
        foreach (var e in changes)
            suivant[e.Id] = e;
        Ranger(suivant);
    }

    /// <summary>File first, then memory: what the file does not say never happened. Not written: nothing changes, the error says so.</summary>
    private void Ranger(Dictionary<string, EnrolementConnecteur> suivant)
    {
        if (_Fichier is not null)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_Fichier)!);
                var temporaire = _Fichier + ".tmp";
                File.Delete(temporaire);
                CoffreFichier.EcrireFichier(temporaire, JsonSerializer.SerializeToUtf8Bytes(suivant.Values.ToList(), _Json));
                File.Move(temporaire, _Fichier, true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _Logger.LogError(ex, "Enrôlements non écrits dans {Fichier} : rien n'est changé", _Fichier);
                throw new ApiException(ApiErrorCodes.InternalError, Messages.Error_Enrolement_NotSaved, StatusCodes.Status500InternalServerError);
            }
        }

        _Tous = suivant;
    }

    /// <summary>Same, for a change asked through the tunnel, where nobody reads the error (already logged): false if not written.</summary>
    private bool EssayerRanger(EnrolementConnecteur e)
    {
        try
        {
            Ranger(e);
            return true;
        }
        catch (ApiException)
        {
            return false;
        }
    }

    private string NouvelId(string nom)
    {
        var base_ = new string([.. Nom(nom).ToLowerInvariant().Select(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' ? c : '-')]).Trim('-');
        base_ = string.Join('-', base_.Split('-', StringSplitOptions.RemoveEmptyEntries));
        // 39: whole in the final number, before the mark of the key (63 characters in all).
        base_ = base_.Length == 0 ? "prod" : base_[..Math.Min(base_.Length, 39)].TrimEnd('-');
        string id;
        do
            id = $"{base_}-{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(3))}";
        while (_Tous.ContainsKey(id));
        return id;
    }

    private static string Nom(string nom) => string.IsNullOrWhiteSpace(nom) ? "Prod" : nom.Trim()[..Math.Min(nom.Trim().Length, 64)];

    private static string Hacher(string valeur) => TextRules.Sha256Hex(valeur);

    private static bool Egaux(string a, string b) => CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(a), Encoding.ASCII.GetBytes(b));

    private static string Base64Url(byte[] octets) => Convert.ToBase64String(octets).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

/// <summary>Line to copy onto the production's VM ("Add a production" wizard).</summary>
public static class CommandeEnrolement
{
    /// <summary>Default image: that of the core's version.</summary>
    public static string ImageParDefaut(Version? version) =>
        "wilco-connecteur:" + (version is null ? "latest" : $"{version.Major}.{version.Minor}.{version.Build}");

    /// <summary>
    ///     <c>docker run … enroler</c>: the VM's folder keeps certificate, key and CA; the address is that of the interface (relay
    ///     of the two enrollment calls); the CA fingerprint is pinned.
    /// </summary>
    public static string Construire(string image, string coeur, string jeton, string empreinteAc, bool surParole = false) =>
        $"docker run --rm -v /etc/wilco-connecteur:/etc/wilco-connecteur {image} enroler --coeur {coeur} --jeton {jeton} --empreinte-ac {empreinteAc}{SurParole(surParole)}";

    /// <summary>
    ///     The connector takes the word of the core for the arming, instead of waiting for passkeys that nobody uses here. A connector that
    ///     does not know the option ignores it.
    /// </summary>
    private static string SurParole(bool surParole) => surParole ? $" --proof {Approbations.Coeur}" : "";

    /// <summary>
    ///     LXC tab: with the address of the installation script (setting), the line to run as root on a Proxmox node (creates the container
    ///     from the template, then enrolls it); without address, or with an address that is not https without any shell special character,
    ///     the command to run on the node for a container already created from the template (&lt;CTID&gt; to replace). The script refuses an
    ///     option that it does not know: never <see cref="SurParole" /> there.
    /// </summary>
    public static string ConstruireLxc(string? script, string coeur, string jeton, string empreinteAc, bool surParole = false)
    {
        var arguments = $"--coeur {coeur} --jeton {jeton} --empreinte-ac {empreinteAc}";
        return AdresseScript(script) is { } adresse
            ? $"bash -c \"$(curl -fsSL {SettingRules.QuoteForShell(adresse)})\" -- {arguments}"
            : $"pct exec <CTID> -- wilco-connecteur enroler {arguments}{SurParole(surParole)}";
    }

    /// <summary>
    ///     Address of wilco for the command line, from the one of the page: scheme, host and port alone (what precedes "@" would be read by the shell).
    ///     Null if it is not https or if its host is neither a name nor an IP address.
    /// </summary>
    public static string? AdresseCoeur(string? page) =>
        Uri.TryCreate(page, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
        && uri.HostNameType is UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6
            ? uri.GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped)
            : null;

    /// <summary>Script address retained only if https, absolute, without space or any character the shell would interpret.</summary>
    internal static string? AdresseScript(string? script) =>
        SettingRules.IsShellSafeHttpsUrl(script) ? script!.Trim() : null;
}
