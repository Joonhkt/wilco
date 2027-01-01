using System.Globalization;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Wilco.Connecteur.Bmc;
using Wilco.Connecteur.Coffre;
using Wilco.Connecteur.Proxmox;
using Wilco.Connecteur.Ssh;
using Wilco.Connecteur.Zone;

namespace Wilco.Connecteur.Host;

/// <summary>
///     Host settings (<c>Connecteur</c> section: <c>/etc/wilco-connecteur/connecteur.json</c> file or
///     <c>Connecteur__…</c> variables). The paths designate files of the VM: the private key and the secrets never go through the
///     configuration in clear (enrollment and the vault write them).
/// </summary>
internal sealed class OptionsHote
{
    public const string Section = "Connecteur";

    /// <summary>Connector identifier (that of its certificate).</summary>
    public string? Id { get; init; }

    /// <summary>Address of the core's tunnel, e.g. <c>wss://wilco.example:7424/tunnel</c> (fallback to 443 if 7424 is blocked).</summary>
    public string? Coeur { get; init; }

    /// <summary>Connector certificate (PEM).</summary>
    public string? Certificat { get; init; }

    /// <summary>Private key of the certificate (PEM), which does not leave the VM.</summary>
    public string? Cle { get; init; }

    /// <summary>Internal CA (PEM): only root accepted for the core certificate.</summary>
    public string? Ac { get; init; }

    /// <summary>Identifier of the core's signing key.</summary>
    public string? KidCoeur { get; init; }

    /// <summary>Public signing key of the core (SPKI in base64).</summary>
    public string? CleCoeur { get; init; }

    public int ReconnexionMinSecondes { get; init; } = 1;

    public int ReconnexionMaxSecondes { get; init; } = 60;

    /// <summary>
    ///     Vault folder of the VM (provisioning and personal tokens, <c>coffre.bin</c> and its 0400 key), writable for the
    ///     service while the configuration is read-only; never copied to the core.
    /// </summary>
    public string Coffre { get; init; } = "/var/lib/wilco-connecteur";

    /// <summary>
    ///     HTTPS address of wilco where the passkeys are signed (e.g. <c>https://labo.wilco.example.org</c>): origin and RP of the assertions
    ///     checked again here. Absent: no passkey proof is accepted (non-exempted writes refused, as before).
    /// </summary>
    public string? OriginePasskeys { get; init; }

    /// <summary>Datacenters of the zone.</summary>
    public List<DatacenterHote> Datacenters { get; init; } = [];

    /// <summary>Update by signed images: window, health delay, pinned key, image source.</summary>
    public OptionsMiseAJour MiseAJour { get; init; } = new();

    /// <summary>Missing mandatory fields (empty if the configuration is complete).</summary>
    public IReadOnlyList<string> Manquants() =>
        [
            .. new (string Nom, string? Valeur)[]
                {
                    (nameof(Id), Id), (nameof(Coeur), Coeur), (nameof(Certificat), Certificat), (nameof(Cle), Cle), (nameof(Ac), Ac),
                    (nameof(KidCoeur), KidCoeur), (nameof(CleCoeur), CleCoeur)
                }
                .Where(c => string.IsNullOrWhiteSpace(c.Valeur))
                .Select(c => c.Nom)
        ];
}

/// <summary>Datacenter served by the connector; the token secret is read from a file of the VM.</summary>
internal sealed class DatacenterHote
{
    public string Id { get; init; } = "";

    public string Nom { get; init; } = "";

    public string Url { get; init; } = "";

    public List<string> Secours { get; init; } = [];

    public string JetonId { get; init; } = "";

    /// <summary>File containing the token secret (never the secret in the configuration).</summary>
    public string FichierSecret { get; init; } = "";

    public string? Empreinte { get; init; }

    /// <summary>PEM file of the pinned CA (that of the cluster), null without: applies to the main address and the fallbacks.</summary>
    public string? FichierAc { get; init; }

    public EndpointKind Nature { get; init; } = EndpointKind.Pve;

    public DatacenterProtection Protection { get; init; } = DatacenterProtection.Production;

    /// <summary>File of the maintenance SSH key (PEM) of the nodes of this datacenter, null without node command.</summary>
    public string? FichierCleSsh { get; init; }

    /// <summary>
    ///     Proxmox pools whose VMs the client portal may start, stop or restart here. Written by the administrator of the production, never by the
    ///     core: a core taken over cannot reach another VM by creating a client. Empty: no portal action.
    /// </summary>
    public List<string> PoolsClients { get; init; } = [];

    /// <summary>Nodes reachable by this connector (SSH, management card): the core only designates them by their name.</summary>
    public List<NoeudHote> Noeuds { get; init; } = [];

    public ProxmoxConnection Connexion(string secret, string? ac = null) => new()
    {
        DatacenterId = Id, DatacenterName = Nom, ApiUrl = Url.TrimEnd('/'), FallbackUrls = Secours, TokenId = JetonId, TokenSecret = secret,
        TlsFingerprint = Empreinte, TlsCaCertificate = CaCertificatePem.Normalize(ac), Protection = Protection, Kind = Nature, CacheKey = Id
    };
}

/// <summary>Node of a datacenter: SSH address, fingerprint of its host key (null: retained at the first connection), management card.</summary>
internal sealed class NoeudHote
{
    public string Nom { get; init; } = "";
    public string Adresse { get; init; } = "";
    public string? EmpreinteSsh { get; init; }
    public CarteHote? Carte { get; init; }
}

/// <summary>Management card of a node: IPMI (host and port) or Redfish (https://hôte, or its service root …/redfish/v1); the password is read
/// from a file of the VM.</summary>
internal sealed class CarteHote
{
    public string Nature { get; init; } = "ipmi";
    public string Adresse { get; init; } = "";
    public int Port { get; init; } = 623;
    public string Utilisateur { get; init; } = "";
    public string FichierMotDePasse { get; init; } = "";
    public string? Empreinte { get; init; }
}

/// <summary>
///     Targets of the zone read from the VM's configuration; SSH key and passwords read again from their files at each action (never
///     received from the core, never in the configuration in clear). Unknown or missing file: null ("not available remotely" refusal).
/// </summary>
internal sealed class CiblesHote(IReadOnlyList<DatacenterHote> datacenters, Func<string, string?>? lire = null, ClesHotesFichier? cles = null) : ICiblesZone
{
    private readonly Func<string, string?> _Lire = lire ?? (chemin => File.Exists(chemin) ? File.ReadAllText(chemin).Trim() : null);

    public CibleSshZone? Ssh(string datacenter, string noeud) =>
        Datacenter(datacenter) is { FichierCleSsh: { Length: > 0 } fichier } dc && Noeud(dc, noeud) is { Adresse.Length: > 0 } n
                                                                           && _Lire(fichier) is { Length: > 0 } cle
            ? new CibleSshZone(new SshNodeTarget(n.Adresse, n.EmpreinteSsh ?? cles?.Lire(datacenter, noeud))
            {
                PremiereCle = cles is null ? null : empreinte => cles.Retenir(datacenter, noeud, empreinte)
            }, cle)
            : null;

    public IpmiCible? Ipmi(string datacenter, string hote) =>
        Cartes(datacenter, "ipmi").FirstOrDefault(c => string.Equals(Catalogue.Ipmi(c.Carte.Adresse, c.Carte.Port)[0].Valeur, hote, StringComparison.OrdinalIgnoreCase))
            is var (noeud, carte) && noeud is not null && _Lire(carte.FichierMotDePasse) is { Length: > 0 } motDePasse
            ? new IpmiCible(noeud.Nom, carte.Adresse, carte.Port, carte.Utilisateur, MotDePasseCarte.LuSurLaVm(motDePasse))
            : null;

    public RedfishCible? Redfish(string datacenter, string racine) =>
        Cartes(datacenter, "redfish").FirstOrDefault(c => Uri.TryCreate(c.Carte.Adresse, UriKind.Absolute, out var uri)
                                                          && string.Equals(uri.GetLeftPart(UriPartial.Authority), racine, StringComparison.OrdinalIgnoreCase))
            is var (noeud, carte) && noeud is not null && _Lire(carte.FichierMotDePasse) is { Length: > 0 } motDePasse
            ? new RedfishCible(noeud.Nom, RacineService(carte.Adresse), carte.Utilisateur, MotDePasseCarte.LuSurLaVm(motDePasse), carte.Empreinte)
            : null;

    /// <summary>Redfish service root (<c>…/redfish/v1</c>) of a card address, added if the configuration only gives the host.</summary>
    internal static Uri RacineService(string adresse)
    {
        var texte = adresse.TrimEnd('/');
        return new Uri(texte.EndsWith(NodeHardwareRules.ServiceRoot, StringComparison.OrdinalIgnoreCase) ? texte : texte + NodeHardwareRules.ServiceRoot);
    }

    private DatacenterHote? Datacenter(string id) => datacenters.FirstOrDefault(d => string.Equals(d.Id, id, StringComparison.Ordinal));

    private static NoeudHote? Noeud(DatacenterHote datacenter, string nom) =>
        datacenter.Noeuds.FirstOrDefault(n => string.Equals(n.Nom, nom, StringComparison.Ordinal));

    private IEnumerable<(NoeudHote Noeud, CarteHote Carte)> Cartes(string datacenter, string nature) =>
        (Datacenter(datacenter)?.Noeuds ?? [])
        .Where(n => n.Carte is { } c && string.Equals(c.Nature, nature, StringComparison.OrdinalIgnoreCase) && c.FichierMotDePasse.Length > 0)
        .Select(n => (n, n.Carte!));
}

/// <summary>
///     Connector settings: <c>Reglages</c> section (catalog key), otherwise the catalog default. Exception: the actions of the client portal, which
///     run without a passkey, are none until the administrator of the production writes them.
/// </summary>
internal sealed class ReglagesHote(IReadOnlyDictionary<string, string?> valeurs) : IConnecteurSettings
{
    public long GetInteger(SettingDefinition definition) =>
        long.TryParse(Valeur(definition), NumberStyles.Integer, CultureInfo.InvariantCulture, out var entier) ? entier : 0;

    public bool GetBoolean(SettingDefinition definition) => bool.TryParse(Valeur(definition), out var oui) && oui;

    public string GetText(SettingDefinition definition) => Valeur(definition) ?? "";

    private string Valeur(SettingDefinition definition) =>
        valeurs.TryGetValue(definition.Key, out var valeur) && !string.IsNullOrWhiteSpace(valeur) ? valeur
        : definition.Key == PortailSettings.AllowedGestures.Key ? ""
        : definition.Default;
}

/// <summary>
///     Connector update settings (<c>Connecteur:MiseAJour</c> section of connecteur.json, set at installation): read by the
///     service (state for the core) and by <c>maj decider</c> / <c>maj sante</c>, called by the VM's tool.
/// </summary>
internal sealed class OptionsMiseAJour
{
    /// <summary>Exchange folder with the tool (request, sign of life, result).</summary>
    public string Dossier { get; init; } = "/var/lib/wilco-connecteur/maj";

    /// <summary>Maintenance window ("dim 02:00-04:00", "* 01:00-05:00 ; sam 23:00-02:00"); empty: no update.</summary>
    public string? Fenetre { get; init; }

    /// <summary>Minutes given to the new image to report in before the rollback (2 to 60, default 10).</summary>
    public int? DelaiSanteMinutes { get; init; }

    /// <summary>Pinned publication public key (PEM, ECDSA P-256), set at installation; never the private key.</summary>
    public string ClePublique { get; init; } = "/etc/wilco-connecteur/cle-images.pem";

    /// <summary>Manifest source: https://… (web folder) or file:///… (Lab, local registry or archives); empty: none.</summary>
    public string? Source { get; init; }
}
