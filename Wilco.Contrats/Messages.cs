using System.Text.Json;
using System.Text.Json.Serialization;

namespace Wilco.Contrats;

/// <summary>
///     Order from the core to a connector. Travels serialized in the payload of an <see cref="EnveloppeSignee" />: the
///     connector only reads the payload whose signature is verified (<see cref="VerificateurOrdres" />).
/// </summary>
/// <param name="V">Contract version the order is written in (N or N-1, <see cref="VersionsContrat" />).</param>
/// <param name="Id">Single-use number, 128 bits as 32 lowercase hexadecimal digits (<see cref="NumeroOrdre.Nouveau" />).</param>
/// <param name="Emis">Time of issue (UTC) by the core.</param>
/// <param name="Expire">Time after which the connector refuses the order (at most 120 s after issue, setting).</param>
/// <param name="Connecteur">Identifier of the recipient connector; another connector refuses the order.</param>
/// <param name="Datacenter">Targeted datacenter, null for an order that targets none.</param>
/// <param name="Emetteur">Who requested the order.</param>
/// <param name="Portee">Identifier of the passkey scope, null if exempt or for a reading.</param>
/// <param name="Corps">What the order asks for.</param>
/// <param name="Preuve">
///     Passkey proof of the scope covering the order (remote connector, production arming by passkey): checked again by the connector with
///     its own trusted keys. Null elsewhere; absent from the JSON when it is null (contract 1, optional).
/// </param>
/// <param name="Armement">
///     Word of the core that a person armed the datacenter, never with <paramref name="Preuve" />: only for a connector that asked for it
///     (<see cref="Bonjour.Approbation" />), another one would refuse the order.
/// </param>
public sealed record Ordre(
    int V,
    string Id,
    DateTimeOffset Emis,
    DateTimeOffset Expire,
    string Connecteur,
    string? Datacenter,
    Emetteur Emetteur,
    string? Portee,
    CorpsOrdre Corps,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PreuvePasskey? Preuve = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Modules.Proof.Armed? Armement = null);

/// <summary>
///     Passkey proof transmitted to the connector (signed scope, or rotation of the core key): the fields of the scope, the nonce <c>d</c>
///     (base64url), the WebAuthn options of the challenge and the browser assertion. No secret nor private key: the connector recomputes the challenge
///     SHA-256(d ‖ bytes(scope)) and verifies the assertion with the public key it knows.
/// </summary>
public sealed record PreuvePasskey(
    string Connecteur,
    string Datacenter,
    string Oid,
    IReadOnlyList<string> Gestes,
    IReadOnlyList<string> Cibles,
    int NombreMax,
    DateTimeOffset Fin,
    string? Job,
    string D,
    string Options,
    string Reponse)
{
    /// <inheritdoc />
    public override string ToString() => $"PreuvePasskey {{ Connecteur = {Connecteur}, Datacenter = {Datacenter}, Oid = {Oid}, Job = {Job}, Fin = {Fin:O} }}";
}

/// <summary>Author of an order.</summary>
/// <param name="Oid">Entra identifier of the person, null for a system order.</param>
/// <param name="Upn">Sign-in name of the person.</param>
/// <param name="Nature">Person, automation or system.</param>
/// <param name="Job">Scheduled job at the origin of the order, if any.</param>
/// <param name="NumeroOperation">Code of the operation (<c>docs/numeros.md</c>).</param>
/// <param name="Client">
///     Code of the client in whose name the portal requests an action: the connector picks THIS client's Proxmox account. Only an order of the
///     portal's service account carries it; absent from the JSON when it is null (an old connector then refuses the order, unknown field).
/// </param>
public sealed record Emetteur(string? Oid, string? Upn, NatureEmetteur Nature, string? Job, string? NumeroOperation,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Client = null);

/// <summary>Kind of the author of an order.</summary>
public enum NatureEmetteur
{
    Personne,
    Auto,
    Systeme,
}

/// <summary>Body of an order: a single type among those of the contract, told apart by the <c>type</c> field.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type", UnknownDerivedTypeHandling = JsonUnknownDerivedTypeHandling.FailSerialization)]
[JsonDerivedType(typeof(Lecture), "lecture")]
[JsonDerivedType(typeof(Ecriture), "ecriture")]
[JsonDerivedType(typeof(Geste), "geste")]
[JsonDerivedType(typeof(CommandeNoeud), "commandeNoeud")]
[JsonDerivedType(typeof(OuvrirFlux), "ouvrirFlux")]
[JsonDerivedType(typeof(Provisionner), "provisionner")]
[JsonDerivedType(typeof(Config), "config")]
[JsonDerivedType(typeof(LectureCarte), "lectureCarte")]
[JsonDerivedType(typeof(ProvisionnerZone), "provisionnerZone")]
[JsonDerivedType(typeof(MiseAJourImage), "miseAJourImage")]
[JsonDerivedType(typeof(RevoquerPortees), "revoquerPortees")]
public abstract record CorpsOrdre;

/// <summary>Reading (GET only) of a Proxmox API path.</summary>
/// <param name="Chemin">Path relative to <c>/api2/json</c>.</param>
/// <param name="Requete">Query parameters, in order.</param>
/// <param name="DelaiSecondes">Read timeout wanted by the caller, null for the connector's default timeout (absent for an N-1).</param>
public sealed record Lecture(string Chemin, IReadOnlyList<ChampFormulaire> Requete,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? DelaiSecondes = null) : CorpsOrdre;

/// <summary>Generic write to Proxmox VE or PBS (step 1 of the migration).</summary>
/// <param name="Cible">PVE or PBS.</param>
/// <param name="Methode">POST, PUT or DELETE.</param>
/// <param name="Chemin">Path relative to <c>/api2/json</c>.</param>
/// <param name="Formulaire">Form fields, in sending order.</param>
/// <param name="DelaiSecondes">Request timeout, null for the default timeout.</param>
/// <param name="Contenu">Streamed body (file upload) arriving on a tunnel channel; null without a streamed body.</param>
public sealed record Ecriture(CibleEcriture Cible, string Methode, string Chemin, IReadOnlyList<ChampFormulaire> Formulaire, int? DelaiSecondes,
    ContenuEnvoye? Contenu = null) : CorpsOrdre;

/// <summary>Body of an upload that follows the order on a channel: the content header (boundary included) and the length, signed with the order.</summary>
/// <param name="Canal">Tunnel channel (never 0).</param>
/// <param name="TypeContenu"><c>Content-Type</c> header of the body.</param>
/// <param name="Longueur">Size of the body, null if unknown.</param>
public sealed record ContenuEnvoye(uint Canal, string TypeContenu, long? Longueur);

/// <summary>Target of a generic write.</summary>
public enum CibleEcriture
{
    Pve,
    Pbs,
}

/// <summary>Action of the closed catalog (step 2 of the migration).</summary>
/// <param name="Nom">Name of the action in the catalog.</param>
/// <param name="Arguments">Arguments of the action, in order.</param>
/// <param name="Contenu">
///     Body of a board action (Redfish JSON) when the action travels through the tunnel: the connector compares it with the signed fingerprint of the
///     arguments; null in memory (the local connector receives the body separately). Optional, absent from the JSON when it is null (contract 1).
/// </param>
public sealed record Geste(string Nom, IReadOnlyList<ChampFormulaire> Arguments,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Contenu = null) : CorpsOrdre
{
    /// <summary>The body of a board action is never displayed (it may carry an account setting).</summary>
    public override string ToString() => $"Geste {{ Nom = {Nom}, Arguments = [{string.Join(", ", Arguments)}], Contenu = {(Contenu is null ? "(aucun)" : "***")} }}";
}

/// <summary>Restricted SSH command to a node.</summary>
/// <param name="Commande">Wire name of the command (<c>NodeSshRules.Wire</c>).</param>
/// <param name="Noeud">Targeted node.</param>
/// <param name="Arguments">Arguments of the command, in order.</param>
/// <param name="CleHote">
///     Host key that the core keeps for this node: another one gets nothing. Only for a connector that takes the word of the core
///     (<see cref="Approbations.Coeur" />); absent from the JSON otherwise.
/// </param>
/// <param name="DelaiSecondes">Maximum duration expected by the core (an update takes long), null for the order's validity only (absent for an N-1).</param>
/// <param name="Entree">
///     Standard input of the command (root password for "join", configuration file) arriving on a tunnel channel, never in
///     the order: only the channel, the type and the length are signed. Null without input; absent from the JSON (contract 1, optional).
/// </param>
public sealed record CommandeNoeud(string Commande, string Noeud, IReadOnlyList<string> Arguments,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? CleHote = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? DelaiSecondes = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ContenuEnvoye? Entree = null) : CorpsOrdre;

/// <summary>Opening of a stream (console, terminal, shell, upload, download) on a tunnel channel.</summary>
/// <param name="Nature">Console, terminal, shell, upload or download.</param>
/// <param name="Cible">Path relative to <c>/api2/json</c> with its query (ticket included): <c>…/vncwebsocket?port=…&amp;vncticket=…</c> or a file to download.</param>
/// <param name="Canal">Tunnel channel carrying the stream; 0 in memory (all-in-one), without a tunnel.</param>
/// <param name="DelaiSecondes">Timeout up to the headers of a download, null for the default timeout.</param>
public sealed record OuvrirFlux(NatureFlux Nature, string Cible, uint Canal = 0, int? DelaiSecondes = null) : CorpsOrdre
{
    /// <summary>The target carries the single-use ticket of a session: its query is never displayed.</summary>
    public override string ToString() => $"OuvrirFlux {{ Nature = {Nature}, Cible = {Cible.Split('?')[0]}?***, Canal = {Canal} }}";
}

/// <summary>Kind of a stream.</summary>
public enum NatureFlux
{
    Vnc,
    Terminal,
    Shell,
    Envoi,
    Telechargement,
}

/// <summary>Creation or update of a person's Proxmox identity.</summary>
/// <param name="Oid">Entra identifier of the person.</param>
/// <param name="Upn">Sign-in name.</param>
/// <param name="Profil">Rights profile to apply.</param>
public sealed record Provisionner(string Oid, string Upn, string Profil) : CorpsOrdre;

/// <summary>
///     Reading of a node's management board (out-of-stack connector, contract 1): the board is designated, its account and password
///     stay with the connector. Never a write: a board command is a <see cref="Geste" /> under the arming veto.
/// </summary>
/// <param name="Nature">IPMI power state or log, or Redfish reading.</param>
/// <param name="Hote">Targeted board: <c>hôte:port</c> for IPMI, <c>schéma://autorité</c> for Redfish.</param>
/// <param name="Chemin">Redfish path read (under the board root), null for IPMI.</param>
/// <param name="Nombre">Maximum number of IPMI log entries wanted, null otherwise.</param>
public sealed record LectureCarte(NatureLectureCarte Nature, string Hote,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Chemin = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Nombre = null) : CorpsOrdre;

/// <summary>Kind of a board reading.</summary>
public enum NatureLectureCarte
{
    IpmiAlimentation,
    IpmiJournal,
    Redfish,
}

/// <summary>
///     Provisioning pass of the Proxmox identities of a datacenter served by an out-of-stack connector (contract 1): the core computes who
///     wants which profile, the connector reads the accounts with its provisioning token, creates or removes users and tokens, and keeps
///     the secrets in its vault. Returns the report, the audit and the departures, never a secret.
/// </summary>
/// <param name="Souhaits">People and assumed accounts wanted on this datacenter.</param>
/// <param name="RotationJours">Lifetime of people's tokens.</param>
/// <param name="DelaiSecondes">Maximum duration of the pass expected by the core, null for the order's validity only.</param>
/// <param name="Mode">
///     Rollback: null = an ordinary pass; <see cref="ModeProvisionnement.Arret" /> = only remove the provisioning
///     token from the vault (accounts kept, no longer renewed); <see cref="ModeProvisionnement.Purge" /> = remove all accounts and tokens of the
///     wilco realm (<paramref name="Souhaits" /> empty), then the provisioning token if nothing failed.
/// </param>
public sealed record ProvisionnerZone(IReadOnlyList<SouhaitIdentite> Souhaits, int RotationJours,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? DelaiSecondes = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Mode = null) : CorpsOrdre;

/// <summary>
///     Revocation of passkey scopes (remote connector): the core has disarmed (button, arming expired, passkey removed, person
///     disabled or deleted, right withdrawn); the connector refuses any proof of these scopes from then on. System order, without a datacenter,
///     signed by the current core key; sent again at each reconnection as long as the scope has not ended (idempotent).
/// </summary>
/// <param name="Portees">Revoked scopes: fingerprint of the canonical bytes of the scope and its end (kept until then).</param>
public sealed record RevoquerPortees(IReadOnlyList<PorteeRevoquee> Portees) : CorpsOrdre;

/// <summary>Revoked scope: its identifier (hexadecimal SHA-256 of its canonical bytes) and its end.</summary>
public sealed record PorteeRevoquee(string Id, DateTimeOffset Fin);

/// <summary>Modes of a <see cref="ProvisionnerZone" /> other than the ordinary pass.</summary>
public static class ModeProvisionnement
{
    public const string Arret = "arret";
    public const string Purge = "purge";
}

/// <summary>A person (or an assumed account) wanted on a datacenter: never a secret.</summary>
/// <param name="Nature">Origin of the person (Entra, Local, Directory, Assumed).</param>
/// <param name="IdExterne">Original identifier (Entra oid, local identifier…).</param>
/// <param name="Connexion">Sign-in name.</param>
/// <param name="Profil">Rights profile, null for none.</param>
/// <param name="Actif">False for a disabled or departed person.</param>
/// <param name="Principal">Identifier of the person in wilco, null if it is the original identifier.</param>
/// <param name="Pool">Proxmox pool of a client account (kind <c>Client</c>), null for a person; absent from the JSON when it is null.</param>
/// <param name="Acl">
///     Person with a fine-grained scope (null profile): the roles to set on their objects only; absent from the JSON when it is null (an old
///     connector, a strict reader, then refuses the whole order rather than ignoring it).
/// </param>
/// <param name="Groupe">
///     Proxmox group configured for the profile (1.0.0-beta.1, group already created under another name than <c>wilco-&lt;profil&gt;</c>), null for the
///     profile's one; absent from the JSON when it is null.
/// </param>
public sealed record SouhaitIdentite(string Nature, string IdExterne, string Connexion, string? Profil, bool Actif,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Principal = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Pool = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<SouhaitAcl>? Acl = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Groupe = null);

/// <summary>An ACL wanted for a person with a fine-grained scope: Proxmox path and <c>wilco-*</c> role of their profile.</summary>
public sealed record SouhaitAcl(string Chemin, string Role);

/// <summary>
///     Connector update requested for its next maintenance window (armed and audited at the core). The connector only
///     files the request: the VM tool only installs an image signed by the pinned key, never an older one, within the window.
/// </summary>
/// <param name="Version">Wanted version (the core's one).</param>
public sealed record MiseAJourImage(string Version) : CorpsOrdre;

/// <summary>State of a connector's update, shown by the core (never a key).</summary>
/// <param name="Fenetre">Maintenance window set on the connector, null without a setting.</param>
/// <param name="Demandee">Requested version pending, null without a request.</param>
/// <param name="Issue">Last run of the tool: ok, refus, retour-arriere or attente; null if there has been none.</param>
/// <param name="Code">Short reason of the last run.</param>
/// <param name="Version">Version targeted by the last run.</param>
/// <param name="Le">Time of the last run.</param>
public sealed record EtatMiseAJour(string? Fenetre, string? Demandee, string? Issue, string? Code, string? Version, DateTimeOffset? Le);

/// <summary>Addresses, TLS trust and protection of a datacenter (only under an admin passkey).</summary>
/// <param name="Adresses">Addresses of the entry points, the main one first.</param>
/// <param name="EmpreintesTls">Pinned certificate fingerprints.</param>
/// <param name="Protection">Protection level of the datacenter.</param>
public sealed record Config(IReadOnlyList<string> Adresses, IReadOnlyList<string> EmpreintesTls, string Protection) : CorpsOrdre;

/// <summary>
///     Named field of a form or of a query. Its value may be sensitive (cloud-init password): <see cref="ToString" /> never
///     displays it.
/// </summary>
public sealed record ChampFormulaire(string Nom, string Valeur)
{
    /// <inheritdoc />
    public override string ToString() => $"{Nom}=***";
}

/// <summary>Response of a connector to an order.</summary>
/// <param name="Ordre">Number of the order it answers.</param>
/// <param name="Statut">Executed, refused or in error.</param>
/// <param name="Code">Refusal code (<see cref="CodeRefus" /> or veto code), null if executed.</param>
/// <param name="StatutHttp">HTTP status from Proxmox in case of error.</param>
/// <param name="Raison">HTTP reason from Proxmox in case of error.</param>
/// <param name="Donnees">The raw <c>data</c> from Proxmox: the core parsers do not change.</param>
/// <param name="Upid">Proxmox task started, if any.</param>
/// <param name="DureeMs">Execution time in the connector.</param>
public sealed record Resultat(
    string Ordre,
    StatutResultat Statut,
    string? Code,
    int? StatutHttp,
    string? Raison,
    JsonElement? Donnees,
    string? Upid,
    long DureeMs)
{
    /// <summary>Error: status the core API returns (502, 400…), to rebuild the same error as in memory (contract 1, optional).</summary>
    public int? StatutApi { get; init; }

    /// <summary>Error: technical detail from Proxmox (never a secret), optional.</summary>
    public string? Details { get; init; }

    /// <summary>
    ///     Token the write went out with ("Datacenter", or the source and the identifier <c>utilisateur!nom</c>, never the secret),
    ///     for the core audit; optional (contract 1).
    /// </summary>
    public string? Jeton { get; init; }
}

/// <summary>Outcome of an order.</summary>
public enum StatutResultat
{
    Ok,
    Refuse,
    Erreur,
}

/// <summary>Opening message of a connector.</summary>
/// <param name="Id">Connector identifier.</param>
/// <param name="Versions">Contract versions it accepts.</param>
/// <param name="VersionImage">Version of its image.</param>
/// <param name="EmpreinteCertificat">Fingerprint of its mTLS certificate.</param>
/// <param name="DerniereTeteAudit">Last head of the audit chain received by the core, null on first contact.</param>
/// <param name="TailleMaxTrame">Maximum size of the frames it sends (bytes, header included); null for an earlier connector.</param>
/// <param name="MiseAJour">State of its update, null for an earlier connector or one without an update tool.</param>
/// <param name="Approbation">What it asks before a change in production (<see cref="Approbations" />), null: a passkey.</param>
public sealed record Bonjour(string Id, IReadOnlyList<int> Versions, string VersionImage, string EmpreinteCertificat, string? DerniereTeteAudit,
    int? TailleMaxTrame = null, EtatMiseAJour? MiseAJour = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Approbation = null);

/// <summary>What a connector asks before a change in production (<see cref="Bonjour.Approbation" />).</summary>
public static class Approbations
{
    /// <summary>The signature of a passkey, which it checks itself; also what a connector asks that says nothing.</summary>
    public const string Passkey = "passkey";

    /// <summary>The word of the core that a person armed the datacenter (<see cref="Ordre.Armement" />).</summary>
    public const string Coeur = "core";
}
