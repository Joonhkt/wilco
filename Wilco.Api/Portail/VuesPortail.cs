using System.Security.Cryptography;
using System.Text;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Wilco.Connecteur.Zone;
using Wilco.Contrats;

namespace Wilco.Api.Portail;

/// <summary>
///     Server of a client behind an opaque identifier: known to the core only. The name, the client's pool and its backups (opaque identifier →
///     volume) come with the target to judge and execute a restore; they do not count in equality (a target = a client, a
///     datacenter, a VM).
/// </summary>
public sealed record CibleClient(string Client, string DatacenterId, int VmId, string? Nom = null, string? Pool = null,
    IReadOnlyDictionary<string, string>? Sauvegardes = null)
{
    /// <summary>Creation date of the VM read by the core (log, tasks, "meta: ctime"); unknown: no restore judged admissible.</summary>
    public GuestCreation? Creation { get; init; }

    public bool Equals(CibleClient? other) => other is not null && Client == other.Client && DatacenterId == other.DatacenterId && VmId == other.VmId;

    public override int GetHashCode() => HashCode.Combine(Client, DatacenterId, VmId);
}

/// <summary>Opaque identifiers: HMAC-SHA256 of the datacenter and the VM number, 128 bits in base64url; stable, not reversible.</summary>
public sealed class IdentifiantsOpaques(byte[] cle)
{
    /// <summary>Key derived from the core's master key (HKDF), never transmitted.</summary>
    public static IdentifiantsOpaques DepuisCleMaitresse(byte[] cleMaitresse) =>
        new(HKDF.DeriveKey(HashAlgorithmName.SHA256, cleMaitresse, 32, info: "wilco-portail-identifiants"u8.ToArray()));

    /// <summary>Opaque identifier of a backup: tied to the datacenter, the VM and the volume, not reversible, never the Proxmox volume.</summary>
    public string PourSauvegarde(string datacenterId, int vmId, string volume) =>
        Encoder(HMACSHA256.HashData(cle, Encoding.UTF8.GetBytes($"sauvegarde\n{datacenterId}\n{vmId}\n{volume}")));

    public string Pour(string datacenterId, int vmId)
    {
        return Encoder(HMACSHA256.HashData(cle, Encoding.UTF8.GetBytes($"{datacenterId}\n{vmId}")));
    }

    private static string Encoder(byte[] mac)
    {
        return Convert.ToBase64String(mac, 0, 16).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }
}

/// <summary>Client as read by the core, with the VMs of its datacenter.</summary>
/// <remarks>
///     Classification (environment, role), capacity kept in cache and the client's partner: optional, missing = not pushed.
/// </remarks>
/// <remarks>
///     <see cref="Creations" />: creation date of each VM; <see cref="Partagees" />: PBS snapshots
///     (<see cref="SauvegardesServeur.Cle" />) also seen in another datacenter (datastore without a namespace); never offered.
///     <see cref="NonProuvees" />: volumes of a storage that other datacenters write to, not proven to be of the server; never offered either.
/// </remarks>
public sealed record ClientPortail(ClientDto Client, IReadOnlyList<GuestSummary> Invites, IReadOnlyList<BackupCopyDto>? Copies = null,
    IReadOnlyDictionary<int, Services.ServerClass>? Classes = null, Func<int, ServerCapacity?>? Capacite = null, string? Partenaire = null,
    string? NomPartenaire = null)
{
    public IReadOnlyDictionary<int, GuestCreation>? Creations { get; init; }

    public IReadOnlySet<string>? Partagees { get; init; }

    public IReadOnlySet<string>? NonProuvees { get; init; }

    /// <summary>Datacenter unreachable: the server list is the last one read, at this time (null: read just now).</summary>
    public DateTimeOffset? LueLe { get; init; }
}

/// <summary>
///     Backups that a client server can see and restore (pure core): those of THIS datacenter and THIS number (the number
///     of the volume included), made since the creation of the current VM (<see cref="GuestCreationRules.Ownership" />, same rule as the
///     deletion of a VM); unknown creation date or PBS snapshot seen in another datacenter: none (data safety first).
/// </summary>
public static class SauvegardesServeur
{
    /// <summary>Key of a PBS snapshot without the storage name ("vm/105/2026-11-03T02:00:00Z"); null outside PBS.</summary>
    public static string? Cle(string? volId) =>
        GuestRemainsRules.PbsSnapshot(volId) is { } s
            ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{s.BackupType}/{s.BackupId}/{s.Time.UtcDateTime:yyyy-MM-ddTHH:mm:ssZ}")
            : null;

    /// <summary>PBS snapshots read in at least two datacenters: ambiguous origin.</summary>
    public static IReadOnlySet<string> Partagees(IEnumerable<BackupCopyDto> copies) =>
        copies.Select(c => (c.DatacenterId, Cle: Cle(c.VolId))).Where(c => c.Cle is not null).Distinct()
            .GroupBy(c => c.Cle!, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.Ordinal);

    public static IEnumerable<BackupCopyDto> De(IEnumerable<BackupCopyDto> copies, GuestSummary vm, GuestCreation? creation, TimeSpan marge,
        IReadOnlySet<string>? partagees, IReadOnlySet<string>? nonProuvees = null) =>
        Siennes(copies, vm).Where(c => Montree(c, GuestCreationRules.Ownership(c.At, creation, marge), partagees, nonProuvees));

    /// <summary>
    ///     Backups of THIS server that the rule does not show for lack of proof: unknown owner (unreadable
    ///     creation date), PBS snapshot seen in another datacenter or origin not proven on a shared storage. Those of an earlier VM with the same
    ///     number do not count (they are not its own): the portal says "not shown" for the former, "none" only when there are none.
    /// </summary>
    public static int Masquees(IEnumerable<BackupCopyDto> copies, GuestSummary vm, GuestCreation? creation, TimeSpan marge, IReadOnlySet<string>? partagees,
        IReadOnlySet<string>? nonProuvees = null) =>
        Siennes(copies, vm).Count(c => GuestCreationRules.Ownership(c.At, creation, marge) is var propre and not BackupOwnership.Earlier
                                       && !Montree(c, propre, partagees, nonProuvees));

    private static IEnumerable<BackupCopyDto> Siennes(IEnumerable<BackupCopyDto> copies, GuestSummary vm) =>
        copies.Where(c => c.DatacenterId == vm.DatacenterId && c.VmId == vm.VmId && c.VolId is not null && CatalogueVm.VmDeSauvegarde(c.VolId) == vm.VmId);

    private static bool Montree(BackupCopyDto c, BackupOwnership propre, IReadOnlySet<string>? partagees, IReadOnlySet<string>? nonProuvees) =>
        propre == BackupOwnership.Own && nonProuvees?.Contains(c.VolId!) != true && (partagees is null || Cle(c.VolId) is not { } cle || !partagees.Contains(cle));
}

/// <summary>
///     View filtered per client: an active client only sees the VMs of its pool in its datacenter, without templates, with
///     only the planned fields; the card keeps on the core side the link opaque identifier → VM.
/// </summary>
public static class VuesPortail
{
    public static (PousseeVues Poussee, IReadOnlyDictionary<string, CibleClient> Carte) Construire(
        IReadOnlyList<ClientPortail> clients, IdentifiantsOpaques ids, DateTimeOffset maintenant, IReadOnlySet<GestePortail>? permis = null,
        int sauvegardesMax = 5, SeuilsCapacite? seuils = null, TimeSpan? marge = null, string? etiquetteApplication = null)
    {
        // Allowed actions shown to the portal (buttons); the core rechecks them on each request, and so does the connector.
        IReadOnlyList<GestePortail>? gestes = permis is null ? null : [.. permis.Order()];
        var vues = new List<VueClient>();
        var carte = new Dictionary<string, CibleClient>(StringComparer.Ordinal);
        foreach (var portail in clients.Where(c => c.Client is { Active: true, DestroyedAt: null } && RegleSync.EstCodeClient(c.Client.Code)))
        {
            var (client, invites, copies, classes, capacite, partenaire, nomPartenaire) = portail;
            var serveurs = new List<ServeurClient>();
            foreach (var vm in invites.Where(g => !g.IsTemplate && g.DatacenterId == client.DatacenterId
                         && string.Equals(g.Pool, client.Pool, StringComparison.Ordinal)).OrderBy(g => g.Name, StringComparer.Ordinal))
            {
                var id = ids.Pour(vm.DatacenterId, vm.VmId);
                // Backups of THIS VM only (datacenter, number of the volume, made since its creation: SauvegardesServeur), the most recent ones.
                var creation = portail.Creations?.GetValueOrDefault(vm.VmId);
                var margeSauvegardes = marge ?? TimeSpan.FromSeconds(60);
                var sauvegardes = SauvegardesServeur.De(copies ?? [], vm, creation, margeSauvegardes, portail.Partagees, portail.NonProuvees)
                    .OrderByDescending(c => c.At).Take(Math.Max(0, sauvegardesMax))
                    .Select(c => (Copie: c, Id: ids.PourSauvegarde(vm.DatacenterId, vm.VmId, c.VolId!))).ToList();
                // "None" or "not shown": backups hidden by the ownership rule are not reported as "none".
                var masquees = copies is null ? 0 : SauvegardesServeur.Masquees(copies, vm, creation, margeSauvegardes, portail.Partagees, portail.NonProuvees);
                carte[id] = new CibleClient(client.Code, vm.DatacenterId, vm.VmId, vm.Name, client.Pool,
                    sauvegardes.ToDictionary(c => c.Id, c => c.Copie.VolId!, StringComparer.Ordinal))
                {
                    Creation = creation
                };
                serveurs.Add(new ServeurClient(id, vm.Name, Etat(vm.Status), vm.IsRunning ? Math.Round(vm.CpuUsage * 100, 1) : null,
                    vm.IsRunning && vm.MemTotal > 0 ? Math.Round(100.0 * vm.MemUsed / vm.MemTotal, 1) : null, vm.IsRunning ? vm.UptimeSeconds : null,
                    copies is null ? null : [.. sauvegardes.Select(c => new SauvegardeClient(c.Id, c.Copie.At, c.Copie.Size))],
                    Environnement(classes?.GetValueOrDefault(vm.VmId)?.Environment),
                    Role(ClientPartnerRules.Role(classes?.GetValueOrDefault(vm.VmId)?.Role, ClientRules.RoleOf(vm.Tags, etiquetteApplication))),
                    capacite?.Invoke(vm.VmId) is { } cap ? Capacite(cap) : null, masquees > 0 ? masquees : null));
            }

            vues.Add(new VueClient(client.Code, client.Name, serveurs, gestes, partenaire, partenaire is null ? null : nomPartenaire, seuils, portail.LueLe));
        }

        return (new PousseeVues(RegleSync.Version, maintenant, vues), carte);
    }

    private static CapaciteServeur Capacite(ServerCapacity cap) => new(cap.DiskUsed, cap.DiskTotal, cap.CpuMax24h, cap.RamMax24h, cap.CpuMax30d,
        cap.RamMax30d, cap.Day is null ? null : Points(cap.Day, RegleSync.Points24hMax), cap.Month is null ? null : Points(cap.Month, RegleSync.Points30jMax));

    // The most recent ones, bounded (the link message has a maximum size).
    private static List<PointCapacite> Points(IReadOnlyList<UsagePoint> points, int max) =>
        [.. points.Skip(Math.Max(0, points.Count - max)).Select(p => new PointCapacite(p.Time, p.Cpu, p.Ram))];

    private static EnvironnementServeur? Environnement(ServerEnvironment? environnement) => environnement switch
    {
        ServerEnvironment.Production => EnvironnementServeur.Production,
        ServerEnvironment.Test => EnvironnementServeur.Test,
        ServerEnvironment.Staging => EnvironnementServeur.Staging,
        _ => null,
    };

    private static RoleServeur? Role(ServerRole? role) => role switch
    {
        ServerRole.Application => RoleServeur.Application,
        ServerRole.Database => RoleServeur.BaseDeDonnees,
        ServerRole.Firewall => RoleServeur.PareFeu,
        _ => null,
    };

    private static EtatServeur Etat(string statut) => statut switch
    {
        GuestStatuses.Running => EtatServeur.Allume,
        GuestStatuses.Stopped => EtatServeur.Eteint,
        GuestStatuses.Paused or GuestStatuses.Suspended => EtatServeur.Suspendu,
        _ => EtatServeur.Inconnu,
    };
}

/// <summary>Judged request: the target is only returned if the request is accepted.</summary>
public sealed record Jugement(IssueDemande Issue, CibleClient? Cible, Geste? Geste);

/// <summary>
///     Recheck of a portal request by the core: format, known client, server of THIS client, allowed action,
///     freshness. An accepted request always becomes a catalog <see cref="Geste" />, never an <see cref="Ecriture" />.
/// </summary>
public static class JugeDemandes
{
    public static Jugement Juger(DemandePortail demande, IReadOnlyDictionary<string, CibleClient> carte, IReadOnlySet<GestePortail> permis,
        DateTimeOffset maintenant, TimeSpan validite)
    {
        Jugement Refus(string code) => new(new IssueDemande(demande.Id, StatutDemande.Refusee, code), null, null);
        if (!RegleSync.EstBienFormee(demande))
            return Refus(CodesDemande.Format);
        if (carte.Values.All(c => c.Client != demande.Client))
            return Refus(CodesDemande.ClientInconnu);
        if (!carte.TryGetValue(demande.Serveur, out var cible) || cible.Client != demande.Client)
            return Refus(CodesDemande.ServeurInconnu);
        if (!permis.Contains(demande.Geste))
            return Refus(CodesDemande.GesteInterdit);
        // Restore: the backup is one of THIS server (core's list), and in place the retyped name is the server's real name.
        if (demande.Geste == GestePortail.Restaurer)
        {
            // Unknown creation date: no backup is certain to be this server's one (reused number).
            if (demande.Restauration is not { } r || cible.Sauvegardes is null || !cible.Sauvegardes.ContainsKey(r.Sauvegarde)
                || cible.Creation is null || cible.Creation.Unknown)
                return Refus(CodesDemande.SauvegardeInconnue);
            if (r.Mode == ModeRestauration.SurPlace && (cible.Nom is null || !string.Equals(r.Confirmation, cible.Nom, StringComparison.Ordinal)))
                return Refus(CodesDemande.Confirmation);
            // The server is there, it was just found: its copy has the same addresses, on the same network.
            if (r is { Mode: ModeRestauration.ACote, Demarrer: true })
                return Refus(CodesDemande.CopieDemarree);
        }

        if (demande.Emise > maintenant + TimeSpan.FromMinutes(1) || maintenant - demande.Emise > validite)
            return Refus(CodesDemande.Expiree);
        return new Jugement(new IssueDemande(demande.Id, StatutDemande.Acceptee, null), cible, VersGeste(demande.Geste, cible, demande.Restauration));
    }

    /// <summary>Allowed actions according to the setting ("demarrer,arreter"); an unknown name is ignored.</summary>
    public static IReadOnlySet<GestePortail> Permis(string reglage) =>
        reglage.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(n => Enum.TryParse<GestePortail>(n, true, out var g) && Enum.IsDefined(g) ? g : (GestePortail?)null)
            .OfType<GestePortail>().ToHashSet();

    /// <summary>
    ///     Catalog action (step 2): closed name, VM number resolved by the core (the node is added at execution by <see cref="AvecNoeud" />,
    ///     from the inventory: it changes after a migration); restarting a service also carries the service, fixed here (that of
    ///     the application), never taken from the request.
    /// </summary>
    public static Geste VersGeste(GestePortail geste, CibleClient cible, Restauration? restauration = null)
    {
        if (geste == GestePortail.Restaurer)
            return VersRestauration(cible, restauration ?? throw new ArgumentNullException(nameof(restauration)));
        List<ChampFormulaire> arguments = [new(GestesVm.VmId, cible.VmId.ToString(System.Globalization.CultureInfo.InvariantCulture))];
        if (geste == GestePortail.RedemarrerService)
            arguments.Add(new ChampFormulaire(GestesVm.Service, ServicesVm.Application));
        return new Geste(geste switch
        {
            GestePortail.Demarrer => GestesVm.Demarrer,
            GestePortail.Arreter => GestesVm.Arreter,
            GestePortail.Redemarrer => GestesVm.Redemarrer,
            GestePortail.RedemarrerService => GestesVm.RedemarrerService,
            _ => throw new ArgumentOutOfRangeException(nameof(geste)),
        }, arguments);
    }

    /// <summary>
    ///     Catalog restore: the volume comes from the core's card (never from the request). In place: same number, <c>force</c>. As a copy: the
    ///     number is set at execution (<c>cluster/nextid</c>), name "&lt;serveur&gt;-restauration" and the client's pool.
    /// </summary>
    private static Geste VersRestauration(CibleClient cible, Restauration r)
    {
        var surPlace = r.Mode == ModeRestauration.SurPlace;
        var vm = cible.VmId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var nom = cible.Nom ?? "";
        return new Geste(GestesVm.Restaurer,
        [
            new(GestesVm.VmId, vm), new(GestesVm.Origine, vm), new(GestesVm.Archive, cible.Sauvegardes![r.Sauvegarde]),
            new(GestesVm.Force, surPlace ? "1" : "0"),
            new(GestesVm.Nom, surPlace ? "" : (nom.Length > 49 ? nom[..49] : nom).TrimEnd('-', '.') + SuffixeCopie),
            new(GestesVm.Pool, surPlace ? "" : cible.Pool ?? ""),
            new(GestesVm.DemarrerApres, "0"),
        ]);
    }

    /// <summary>End of the name of a copy restored alongside.</summary>
    public const string SuffixeCopie = "-restauration";

    /// <summary>The same action with the node where the VM runs (the arguments are then exactly those of the catalog).</summary>
    public static Geste AvecNoeud(Geste geste, string noeud) =>
        geste with { Arguments = [new ChampFormulaire(GestesVm.Noeud, noeud), .. geste.Arguments.Where(a => a.Nom != GestesVm.Noeud)] };
}
