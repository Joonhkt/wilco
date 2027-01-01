using Wilco.Connecteur.Proxmox;
using Wilco.Contrats;

namespace Wilco.Connecteur.Zone;

/// <summary>
///     Connector of a zone as seen by the core: the only one to hold the real transport to the infrastructure. It
///     only accepts orders wrapped and signed by the core, verified by its <see cref="Veto" /> (signature, number, expiry,
///     recipient, then exemptions and arming) before any send. All-in-one: <see cref="ConnecteurLocal" /> (in memory, same path).
/// </summary>
public interface IConnecteurZone
{
    /// <summary>Connector identifier: recipient of the orders addressed to it.</summary>
    string Id { get; }

    /// <summary>
    ///     Executes a signed write (body <see cref="Ecriture" />): veto, then send; the veto is re-evaluated before each attempt on
    ///     another entry node. Returns the result (executed or refused); a Proxmox error propagates as <see cref="ProxmoxTransportException" />
    ///     (in memory up to the tunnel).
    /// </summary>
    /// <param name="enveloppe">Order signed by the core.</param>
    /// <param name="flux">Streamed body of a file upload (in memory only until the tunnel channels), otherwise null.</param>
    /// <param name="ct">Cancellation.</param>
    Task<Resultat> ExecuterAsync(EnveloppeSignee enveloppe, Func<HttpContent>? flux, CancellationToken ct);

    /// <summary>
    ///     Veto only, without execution: quick refusal by the core before opening a screen or a job (body <see cref="CommandeNoeud" /> from the
    ///     catalog, or <see cref="Geste" /> <see cref="GestesVeto.Armement" /> for a modification outside the Proxmox API). The execution of a
    ///     node command or a board action goes through the connector veto again (<see cref="ConnecteurLocal" />).
    /// </summary>
    Task<Resultat> AutoriserAsync(EnveloppeSignee enveloppe, CancellationToken ct);

    /// <summary>
    ///     Tunnel channel to reserve for a stream or an upload (to be put in the order BEFORE signing it); 0 in memory, without a tunnel
    ///     (all-in-one: the stream is returned as is, inside the process).
    /// </summary>
    uint ReserverCanal();

    /// <summary>
    ///     Opens a stream (body <see cref="OuvrirFlux" />): console, terminal or shell (WebSocket to the datacenter's entry node),
    ///     download of a backup file. The connector judges the order (signature, number, expiry), only accepts the exact
    ///     shape of the target (<see cref="ReglesFlux" />) and opens the upstream socket itself: the core opens none. A screen, a terminal or a
    ///     backup file that must be signed is judged here too (<see cref="Veto.FluxAsync" />); otherwise no arming: the single-use session
    ///     (ticket) comes from a POST that already passed the veto. An impossible connection throws
    ///     <see cref="System.Net.WebSockets.WebSocketException" />, a Proxmox error <see cref="ProxmoxTransportException" />.
    /// </summary>
    Task<FluxOuvert> OuvrirFluxAsync(EnveloppeSignee enveloppe, CancellationToken ct);
}

/// <summary>Actions reserved to the veto.</summary>
public static class GestesVeto
{
    /// <summary>Arming check only for a modification outside the Proxmox API (quick refusal by the core, before a job or a screen).</summary>
    public const string Armement = "veto.armement";
}

/// <summary>Veto refusal codes (<see cref="Resultat.Code" />), in addition to those of the verifier (<see cref="CodeRefus" />).</summary>
public static class CodesVeto
{
    /// <summary>Datacenter not armed (or arming scope expired): the usual "read only" refusal.</summary>
    public const string NonArme = "non-arme";

    /// <summary>Client portal action that the connector setting does not allow.</summary>
    public const string PortailRefuse = "portail-refuse";

    /// <summary>Scope absent, unknown, or not binding this person to this datacenter.</summary>
    public const string PorteeInvalide = "portee-invalide";

    /// <summary>API path refused (dot segment, forbidden character).</summary>
    public const string CheminRefuse = "chemin-refuse";

    /// <summary>Order body this door does not accept (reading disguised as a write, unknown action).</summary>
    public const string CorpsInattendu = "corps-inattendu";

    /// <summary>Command or action outside the closed catalog, out of bounds, or not matching what the signed order designates.</summary>
    public const string HorsCatalogue = "hors-catalogue";

    /// <summary>
    ///     Person without a ready Proxmox identity (link or token missing from the vault) on a datacenter where provisioning is active: never a
    ///     fallback to the shared token.
    /// </summary>
    public const string IdentiteAbsente = "identite-absente";

    /// <summary>Free-form command in a VM without a passkey scope carrying its exact fingerprint (<see cref="CatalogueVm.EmpreinteCommande" />).</summary>
    public const string CommandeNonSignee = "commande-non-signee";

    /// <summary>Datacenter that this connector does not know.</summary>
    public const string DatacenterInconnu = "datacenter-inconnu";

    /// <summary>Stream target that does not have the exact shape of a session or a download (<see cref="ReglesFlux" />).</summary>
    public const string FluxRefuse = "flux-refuse";
}

/// <summary>
///     Arming of a zone: the scope that covers an order. Until passkeys, it is the core's arming (4-digit code, jobs,
///     API token approvals); the connector lets nothing through without a valid scope.
/// </summary>
public interface IArmementZone
{
    /// <summary>
    ///     Null if a valid scope covers the order (person, datacenter, protection re-read at that moment), otherwise the refusal. Called before
    ///     each attempt of a write: the arming may expire in between.
    /// </summary>
    /// <param name="ordre">Verified order (signature, number, expiry).</param>
    /// <param name="ecriture">Targeted write, null for a modification outside the Proxmox API (SSH, IPMI, Redfish).</param>
    /// <param name="ct">Cancellation.</param>
    Task<RefusArmement?> VerifierAsync(Ordre ordre, ProxmoxWrite? ecriture, CancellationToken ct);

    /// <summary>
    ///     Veto of a free-form command in a VM, called under "Production arming by passkey" only: only a passkey-signed
    ///     scope carrying the target <c>commande/&lt;empreinte&gt;</c> of this exact command covers it, whatever the datacenter;
    ///     <paramref name="invite" /> ("qemu/104"): the targeted VM, also in the signed scope; null if covered. With the setting disabled,
    ///     the veto goes through <see cref="VerifierAsync" /> (arming).
    /// </summary>
    Task<RefusArmement?> CommandeLibreAsync(Ordre ordre, string empreinte, string? invite, CancellationToken ct);

    /// <summary>End of the signed scope that covers an accepted stream, null if none is known: a screen closes then.</summary>
    DateTimeOffset? FinDe(Ordre ordre) => ordre.Preuve?.Fin;

    /// <summary>
    ///     Scope revocation received from the core (signed order already verified): only the remote connector keeps it; elsewhere there is nothing to do
    ///     (the core cancels its scopes itself). True if applied.
    /// </summary>
    Task<bool> RevoquerAsync(IReadOnlyList<PorteeRevoquee> portees, CancellationToken ct) => Task.FromResult(false);
}

/// <summary>Arming refusal: code (<see cref="CodesVeto" />) and datacenter name, for the "read only" message.</summary>
public sealed record RefusArmement(string Code, string Cible);
