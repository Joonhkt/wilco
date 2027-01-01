using System.Collections.Concurrent;
using Entities.Services;
using Wilco.Connecteur.Proxmox;
using Wilco.Contrats;

namespace Wilco.Connecteur.Zone.Passkeys;

/// <summary>
///     Signed scopes in progress, in the connector's memory (a restart disarms everything). A scope only serves its person, its datacenter,
///     its actions and targets, within its number of executions, before its end.
///     <para>
///         Execution (no. 10): outside a job, an operation (number) on a guest ("qemu/104"); its following calls on that same guest do not
///         count again, but the same number on another guest counts one more execution (a core does not replay a number across the whole
///         datacenter). A write that names no guest (vzdump, HA) counts once per number. Create, clone, move, restore
///         (functions 71, 72, 20, 32) touch the guest they create: one execution per number. Scope of a job (<see cref="PorteePasskey.Job" />):
///         the job is one operation, its steps on N guests count once (bulk action signed "1"), bounded by its actions and targets.
///     </para>
/// </summary>
public sealed class RegistrePortees(TimeProvider temps)
{
    private readonly ConcurrentDictionary<string, Entree> _Portees = new(StringComparer.Ordinal);

    /// <summary>
    ///     Signed scopes cancelled by the core whose proof may have gone to a remote connector (disarming, passkey removed, person
    ///     disabled or deleted, right withdrawn): the signed scopes themselves (for a job scope: its series), to be revoked over there.
    /// </summary>
    public event Action<IReadOnlyList<PorteePasskey>>? Revoquees;

    /// <summary>
    ///     Person whose scopes all drop (passkey removed, person disabled or deleted, right withdrawn): the core also revokes
    ///     the kept proofs of their schedules.
    /// </summary>
    public event Action<string>? PersonneRetiree;

    /// <summary>Proofs kept outside this registry (schedules in the database) to revoke on the remote connector, through the same path.</summary>
    public void RevoquerAuDistant(IEnumerable<PorteePasskey> portees) => Signaler([.. portees]);

    /// <summary>
    ///     Registers a verified scope; returns its identifier. <paramref name="preuve" />: its proof, kept in order to carry it in the orders
    ///     to a remote connector (<see cref="PreuvePour" />).
    /// </summary>
    public string Enregistrer(PorteePasskey portee, PreuvePortee? preuve = null)
    {
        Purger();
        var id = NumeroOrdre.Nouveau();
        _Portees[id] = new Entree(portee) { Preuve = preuve };
        return id;
    }

    /// <summary>True if a scope is registered under this key (remote connector: fingerprint of the signed challenge).</summary>
    public bool Connue(string cle) => _Portees.ContainsKey(cle);

    /// <summary>Registers under its key a scope whose proof has just been verified (remote connector); a known key does not change.</summary>
    public void EnregistrerSous(string cle, PorteePasskey portee)
    {
        Purger();
        _Portees.TryAdd(cle, new Entree(portee));
    }

    /// <summary>Drops the scope registered under this identifier (<see cref="Enregistrer" />).</summary>
    public void Oublier(string id) => _Portees.TryRemove(id, out _);

    /// <summary>Counts the order in the only scope with key <paramref name="cle" /> (see <see cref="Consommer(Ordre, ProxmoxWrite?)" />).</summary>
    public string? ConsommerSous(string cle, Ordre ordre, ProxmoxWrite? ecriture) =>
        Consommer(ordre, (portee, maintenant) => portee.Couvre(ordre, ecriture, maintenant), ecriture, cle);

    /// <summary>Counts a free-form command in the only scope with key <paramref name="cle" /> (see <see cref="ConsommerCommande" />).</summary>
    public string? ConsommerCommandeSous(string cle, Ordre ordre, string empreinte, string? invite)
    {
        var refus = Consommer(ordre, (portee, maintenant) => portee.CouvreCommande(ordre, empreinte, invite, maintenant), null, cle);
        return refus == CodesVeto.NonArme ? CodesVeto.CommandeNonSignee : refus;
    }

    /// <summary>
    ///     Proof to carry in an order to a remote connector: that of an ongoing scope (outside a job) covering the order, otherwise of a
    ///     scope of the person on this datacenter that allows its action (free-form command: target judged by the connector); null without a proof.
    ///     Counted here only to choose the proof with room left: the remote connector judges.
    /// </summary>
    public PreuvePortee? PreuvePour(Ordre ordre, ProxmoxWrite? ecriture)
    {
        var maintenant = temps.GetUtcNow();
        // Only the connector knows which guests the operation created: here, any of them.
        ecriture = ecriture is null ? null : ecriture with { Origine = OrigineInvite.NonJugee };
        // Order of a job launched under a job scope signed in advance: its proof, checked again and counted by the remote connector.
        if (ordre.Emetteur.Job is { } job
            && _Portees.Values.FirstOrDefault(e => e.Preuve is { Portee.Job: not null } && e.Portee.Job == job && e.Portee.Couvre(ordre, ecriture, maintenant))
                is { Preuve: { } duJob })
            return duJob;
        var candidates = _Portees.Values.Where(e => e.Preuve is not null && e.Portee.Job is null).ToList();
        // Signed again after a used-up scope: the first one with room left, counted here as over there; none left: any of them, refused over there.
        var couvrantes = candidates.Where(e => e.Portee.Couvre(ordre, ecriture, maintenant)).OrderByDescending(e => e.ACompte(ordre.Emetteur.NumeroOperation)).ToList();
        return (couvrantes.FirstOrDefault(e => ordre.Emetteur.NumeroOperation is { } numero && e.Compter(numero, InviteDe(ordre, ecriture)))
                ?? couvrantes.FirstOrDefault()
                ?? candidates.FirstOrDefault(e => e.Portee.PermetEmetteur(ordre, maintenant)))?.Preuve;
    }

    /// <summary>
    ///     Actions signed on screen, or opened for the scheduled run that sends it, that this order, still without a number, can be a call of
    ///     (<see cref="PorteePasskey.GestesDe" />).
    /// </summary>
    public IReadOnlyList<string> GestesDe(Ordre ordre, ProxmoxWrite? ecriture) =>
        [.. _Portees.Values.Where(e => e.Portee.Job is null || e.Portee.Job == ordre.Emetteur.Job).SelectMany(e => e.Portee.GestesDe(ordre, ecriture, temps.GetUtcNow())).Distinct(StringComparer.Ordinal)];

    /// <summary>
    ///     Counts the order in a scope that covers it: null if accepted, otherwise the refusal code (<see cref="CodesVeto.NonArme" /> without
    ///     a scope covering it, <see cref="CodesPasskey.PorteeDepassee" /> if the scopes that would cover it are used up).
    /// </summary>
    public string? Consommer(Ordre ordre, ProxmoxWrite? ecriture) =>
        Consommer(ordre, (portee, maintenant) => portee.Couvre(ordre, ecriture, maintenant), ecriture);

    /// <summary>
    ///     Counts a free-form command in a scope carrying its fingerprint (<see cref="PorteePasskey.CouvreCommande" />): null if accepted,
    ///     otherwise <see cref="CodesVeto.CommandeNonSignee" /> (or <see cref="CodesPasskey.PorteeDepassee" /> if the scope is used up).
    /// </summary>
    public string? ConsommerCommande(Ordre ordre, string empreinte, string? invite)
    {
        var refus = Consommer(ordre, (portee, maintenant) => portee.CouvreCommande(ordre, empreinte, invite, maintenant));
        return refus == CodesVeto.NonArme ? CodesVeto.CommandeNonSignee : refus;
    }

    private string? Consommer(Ordre ordre, Func<PorteePasskey, DateTimeOffset, bool> couvre, ProxmoxWrite? ecriture = null, string? seule = null)
    {
        var maintenant = temps.GetUtcNow();
        var numero = ordre.Emetteur.NumeroOperation!;
        var invite = InviteDe(ordre, ecriture);
        var depassee = false;
        // Job scopes first: its steps must not use up the person's scope. Then the one that already holds this number.
        var entrees = seule is null ? _Portees.Values : _Portees.TryGetValue(seule, out var une) ? [une] : (ICollection<Entree>)[];
        foreach (var entree in entrees.OrderBy(e => e.Portee.Job is null).ThenByDescending(e => e.ACompte(numero)))
        {
            if (!couvre(entree.Portee, maintenant))
                continue;
            if (entree.Compter(numero, invite))
                return null;
            depassee = true;
        }

        return depassee ? CodesPasskey.PorteeDepassee : CodesVeto.NonArme;
    }

    private static string? InviteDe(Ordre ordre, ProxmoxWrite? ecriture) => PorteePasskey.InviteDe(ecriture) ?? OuvertureSignee.De(ordre, ecriture)?.Invite;

    /// <summary>End of the scope that counted this order, null without one: an open screen does not outlive its signature.</summary>
    public DateTimeOffset? FinDe(Ordre ordre) =>
        _Portees.Values.Where(e => e.ACompte(ordre.Emetteur.NumeroOperation) && e.Portee.Couvre(ordre, null, temps.GetUtcNow())).Max(e => (DateTimeOffset?)e.Portee.Fin);

    /// <summary>Cancels a person's scopes on a datacenter (disarming).</summary>
    public void Annuler(string oid, string datacenter)
    {
        // Scopes signed on screen are revoked on the remote connector; the runs of a schedule stay: its arming is its own (revoked along with the person).
        var revoquees = new List<PorteePasskey>();
        foreach (var (id, entree) in _Portees)
            if (entree.Portee.Oid == oid && entree.Portee.Datacenter == datacenter && entree.Lancement is null && _Portees.TryRemove(id, out _)
                && entree.Preuve is { Portee.Job: null } preuve)
                revoquees.Add(preuve.Portee);
        Signaler(revoquees);
    }

    /// <summary>
    ///     Person disabled or deleted, right withdrawn: all their scopes drop, and their proofs (job series included) are
    ///     revoked on the remote connector.
    /// </summary>
    public void RevoquerPersonne(string oid) => AnnulerDe(oid);

    private void Signaler(List<PorteePasskey> revoquees)
    {
        if (revoquees.Count > 0)
            Revoquees?.Invoke([.. revoquees.DistinctBy(CleCompteur.De)]);
    }

    /// <summary>Cancels all of a person's scopes, on every datacenter (passkey removed: key lost or stolen).</summary>
    public void AnnulerDe(string oid)
    {
        var revoquees = new List<PorteePasskey>();
        foreach (var (id, entree) in _Portees)
            if (entree.Portee.Oid == oid && _Portees.TryRemove(id, out _) && entree.Preuve is { } preuve)
                revoquees.Add(preuve.Portee);
        Signaler(revoquees);
        PersonneRetiree?.Invoke(oid);
    }

    /// <summary>
    ///     Scopes of the launches of scheduled jobs cancelled for a person (on one datacenter, or all of them): launched while their revocation
    ///     was being written. Without event: their kept proof is already revoked.
    /// </summary>
    public void AnnulerLancements(string oid, string? datacenter)
    {
        foreach (var (id, entree) in _Portees)
            if (entree.Lancement is not null && entree.Portee.Oid == oid && (datacenter is null || entree.Portee.Datacenter == datacenter))
                _Portees.TryRemove(id, out _);
    }

    /// <summary>
    ///     Binds a launched job to a signed scope: an ongoing scope of the person, on this datacenter, without a job, which allows
    ///     the action of the job number, counts this operation in it (like <see cref="Consommer(Ordre, ProxmoxWrite?)" />), then a derived scope
    ///     extends it until <paramref name="finJob" /> for this single job and this single number (signed targets kept, one operation). Null if bound,
    ///     otherwise the refusal code (<see cref="CodesVeto.NonArme" /> or <see cref="CodesPasskey.PorteeDepassee" />).
    /// </summary>
    public string? LierAuJob(string oid, string datacenter, string numeroOperation, string jobId, DateTimeOffset finJob)
    {
        var maintenant = temps.GetUtcNow();
        if (!OperationNumber.TryParse(numeroOperation, out var numero))
            return CodesVeto.NonArme;
        var geste = numero.Code.ToString();
        var depassee = false;
        foreach (var entree in _Portees.Values)
        {
            var portee = entree.Portee;
            if (portee.Job is not null || portee.NommeOuverture || maintenant >= portee.Fin || portee.Oid != oid || portee.Datacenter != datacenter
                || !portee.Gestes.Contains(geste, StringComparer.Ordinal))
                continue;
            if (!entree.Compter(numeroOperation, null))
            {
                depassee = true;
                continue;
            }

            var derivee = new Entree(portee with { Job = jobId, Fin = finJob > portee.Fin ? finJob : portee.Fin, NombreMax = 1 });
            derivee.Compter(numeroOperation, null);
            _Portees[NumeroOrdre.Nouveau()] = derivee;
            return null;
        }

        return depassee ? CodesPasskey.PorteeDepassee : CodesVeto.NonArme;
    }

    /// <summary>
    ///     Job launched by an already covered job (scheduling → maintenance, package update): a scope of the parent job
    ///     <paramref name="parentJobId" />, same person and datacenter, ongoing, which allows the action of the child's number, is derived for
    ///     the child alone (signed actions and targets kept, one operation, same end); the parent is not counted. Null if bound, otherwise
    ///     <see cref="CodesVeto.NonArme" />.
    /// </summary>
    public string? LierAuJobParent(string parentJobId, string oid, string datacenter, string numeroOperation, string jobId)
    {
        var maintenant = temps.GetUtcNow();
        if (!OperationNumber.TryParse(numeroOperation, out var numero))
            return CodesVeto.NonArme;
        var geste = numero.Code.ToString();
        var parent = _Portees.Values.FirstOrDefault(e => e.Portee is var p && p.Job == parentJobId && p.Oid == oid && p.Datacenter == datacenter
            && maintenant < p.Fin && p.Gestes.Contains(geste, StringComparer.Ordinal));
        if (parent is null)
            return CodesVeto.NonArme;
        // Parent proof kept: the child of a job scheduled towards a remote connector carries it too (one more run over there).
        _Portees[NumeroOrdre.Nouveau()] = new Entree(parent.Portee with { Job = jobId, NombreMax = 1 })
        {
            Preuve = parent.Preuve, Lancement = parent.Lancement ?? parentJobId
        };
        return null;
    }

    /// <summary>
    ///     Run under which a remote connector counts the orders of job <paramref name="jobId" />: that of the scheduled job, and
    ///     for a child job (scheduling → maintenance) that of its parent, never one more run; null outside a job proof.
    /// </summary>
    public string? LancementDe(string jobId) =>
        _Portees.Values.FirstOrDefault(e => e.Portee.Job == jobId && e.Preuve is { Portee.Job: not null })?.Lancement;

    /// <summary>
    ///     Run of a scheduled job whose proof has just been checked again (<see cref="ServicePasskeys.RearmerAsync" />): scope derived
    ///     for this single job, one operation (or <paramref name="nombre" />), signed actions and targets kept, until <paramref name="finJob" />.
    /// </summary>
    public void EnregistrerPourJob(PorteePasskey portee, string jobId, DateTimeOffset finJob, PreuvePortee? preuve = null, int nombre = 1)
    {
        Purger();
        // Proof kept for a remote connector: carried in the orders of the run, judged over there.
        _Portees[NumeroOrdre.Nouveau()] = new Entree(portee with { Job = jobId, NombreMax = nombre, Fin = finJob }) { Preuve = preuve, Lancement = jobId };
    }

    /// <summary>Job finished: its derived scopes drop (<see cref="LierAuJob" />).</summary>
    public void AnnulerJob(string jobId)
    {
        foreach (var (id, entree) in _Portees)
            if (entree.Portee.Job == jobId)
                _Portees.TryRemove(id, out _);
    }

    /// <summary>People who hold at least one scope.</summary>
    public IReadOnlySet<string> Personnes() => _Portees.Values.Select(e => e.Portee.Oid).ToHashSet(StringComparer.Ordinal);

    /// <summary>Ongoing scopes of a person on a datacenter, with the number of operations made.</summary>
    public IReadOnlyList<(PorteePasskey Portee, int Faites)> Actives(string oid, string datacenter)
    {
        var maintenant = temps.GetUtcNow();
        return _Portees.Values.Where(e => e.Portee.Oid == oid && e.Portee.Datacenter == datacenter && e.Portee.Fin > maintenant)
            .Select(e => (e.Portee, e.Faites)).ToList();
    }

    private void Purger()
    {
        var maintenant = temps.GetUtcNow();
        foreach (var (id, entree) in _Portees)
            if (entree.Portee.Fin <= maintenant)
                _Portees.TryRemove(id, out _);
    }

    /// <summary>Ongoing scope and its executions: operation number → guests touched under that number (empty: no write named a guest).</summary>
    private sealed class Entree(PorteePasskey portee)
    {
        private readonly Dictionary<string, HashSet<string>> _Executions = new(StringComparer.Ordinal);

        public PorteePasskey Portee { get; } = portee;

        /// <summary>Proof of the scope (signature on screen), for a remote connector; null otherwise.</summary>
        public PreuvePortee? Preuve { get; init; }

        /// <summary>Run of a scheduled job that carries this proof: its own, or the parent's for a child job.</summary>
        public string? Lancement { get; init; }

        /// <summary>Counted executions (see the class).</summary>
        public int Faites
        {
            get
            {
                lock (_Executions)
                    return _Executions.Values.Sum(invites => Math.Max(1, invites.Count));
            }
        }

        public bool ACompte(string? numero)
        {
            lock (_Executions)
                return numero is not null && _Executions.ContainsKey(numero);
        }

        /// <summary>Counts the execution of the write (number, guest): true if it was already counted or if the signed number allows it.</summary>
        public bool Compter(string numero, string? invite)
        {
            lock (_Executions)
            {
                var parInvite = Portee.Job is null && invite is not null && !CreeSonInvite(numero);
                if (_Executions.TryGetValue(numero, out var invites))
                {
                    // Same number: without a guest, or on an already touched guest, or first guest of a number counted without a guest: nothing more.
                    if (!parInvite || invites.Contains(invite!) || invites.Count == 0)
                    {
                        if (parInvite)
                            invites.Add(invite!);
                        return true;
                    }
                }

                if (_Executions.Values.Sum(i => Math.Max(1, i.Count)) >= Portee.NombreMax)
                    return false;
                if (invites is null)
                    _Executions[numero] = invites = new HashSet<string>(StringComparer.Ordinal);
                if (parInvite)
                    invites.Add(invite!);
                return true;
            }
        }

        private static bool CreeSonInvite(string numero) =>
            OperationNumber.TryParse(numero, out var n) && n.Code.ToString()[2..] is "71" or "72" or "20" or "32";
    }
}

/// <summary>Refusal codes specific to passkeys.</summary>
public static class CodesPasskey
{
    /// <summary>The scopes that would cover the order have already served their number of operations.</summary>
    public const string PorteeDepassee = "portee-depassee";

    /// <summary>Scope revoked by the core (disarming) or seen before a long tunnel disconnection: to be signed again.</summary>
    public const string PorteeRevoquee = "portee-revoquee";

    /// <summary>Run of a schedule whose person is disabled or deleted.</summary>
    public const string PersonneInactive = "personne-inactive";

    /// <summary>The person has no active passkey.</summary>
    public const string AucunePasskey = "aucune-passkey";

    /// <summary>Challenge unknown, already served, belonging to another person or expired (2 min).</summary>
    public const string DefiInvalide = "defi-invalide";

    /// <summary>Assertion or creation refused (signature, origin, counter, passkey of another person or pending).</summary>
    public const string SignatureRefusee = "signature-refusee";

    /// <summary>Scope malformed, meant for another connector, or longer than allowed.</summary>
    public const string PorteeRefusee = "portee-refusee";

    /// <summary>The person already has <see cref="ServicePasskeys.EnAttenteMax" /> passkeys waiting for countersignature.</summary>
    public const string TropEnAttente = "trop-en-attente";

    /// <summary>Removal of a person's last active passkey.</summary>
    public const string DernierePasskey = "derniere-passkey";

    /// <summary>Countersignature without an active admin passkey, or targeted passkey no longer pending.</summary>
    public const string ContresignatureRefusee = "contresignature-refusee";

    /// <summary>wilco address for passkeys missing, or too many challenges waiting.</summary>
    public const string Indisponible = "passkey-indisponible";
}
