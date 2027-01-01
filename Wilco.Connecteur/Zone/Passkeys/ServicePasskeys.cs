using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using Wilco.Connecteur.Proxmox;
using Wilco.Contrats;

namespace Wilco.Connecteur.Zone.Passkeys;

/// <summary>Result of a passkey procedure: the value, or the refusal code (<see cref="CodesPasskey" />).</summary>
public sealed record ResultatPasskey<T>(T? Valeur, string? Refus) where T : class
{
    public static ResultatPasskey<T> Ok(T valeur) => new(valeur, null);

    public static ResultatPasskey<T> Non(string refus) => new(null, refus);
}

/// <summary>Challenge sent to the browser: its identifier and the WebAuthn options (JSON).</summary>
public sealed record DefiEmis(string Id, string Options);

/// <summary>Scope registered after signature: its identifier and its content.</summary>
public sealed record PorteeSignee(string Id, PorteePasskey Portee);

/// <summary>
///     Proof of a scope signed for a scheduled job, a recurrence or an API token (<see cref="PorteePasskey.Job" /> = its reference):
///     the scope, the nonce <c>d</c> (base64url), the challenge options and the passkey assertion. Kept with the job (core database), it
///     is checked again by the connector at each execution (<see cref="ServicePasskeys.RearmerAsync" />); it contains no secret.
/// </summary>
public sealed record PreuvePortee(PorteePasskey Portee, string D, string Options, string Reponse)
{
    /// <inheritdoc />
    public override string ToString() => $"PreuvePortee {{ Job = {Portee.Job}, Oid = {Portee.Oid}, Fin = {Portee.Fin:O} }}";

    /// <summary>Contract form, carried in an order or a key announcement.</summary>
    public PreuvePasskey Contrat() => new(Portee.Connecteur, Portee.Datacenter, Portee.Oid, Portee.Gestes, Portee.Cibles, Portee.NombreMax,
        Portee.Fin, Portee.Job, D, Options, Reponse);

    /// <summary>Proof read from an order or an announcement (to be checked again: nothing in it is taken on trust).</summary>
    public static PreuvePortee De(PreuvePasskey preuve) =>
        new(new PorteePasskey(preuve.Connecteur, preuve.Datacenter, preuve.Oid, preuve.Gestes, preuve.Cibles, preuve.NombreMax, preuve.Fin, preuve.Job),
            preuve.D, preuve.Options, preuve.Reponse);
}

/// <summary>
///     Passkeys of the connector: challenges, signature of scopes, registration of a passkey and its countersignature. The
///     connector draws each challenge, keeps ITS copy of the scope and recomputes the signed challenge from it (the core only relays).
/// </summary>
public sealed class ServicePasskeys(
    string connecteur,
    IStockPasskeys stock,
    IVerificateurPasskey verificateur,
    DefisPasskey defis,
    RegistrePortees portees,
    TimeProvider temps,
    ILogger logger,
    ICompteurPortees? compteur = null)
{
    /// <summary>Executions of job scopes, counted here (never based on the core).</summary>
    private readonly ICompteurPortees _Compteur = compteur ?? new CompteurPorteesMemoire();

    /// <summary>Operations of API tokens, counted under the signed number of their scope.</summary>
    private CompteurJeton? _Jetons;

    private sealed record Rotation(PorteePasskey Sujet);

    private sealed record Reglage(string Cle, string Valeur);

    private sealed record Retrait(string PasskeyId, string Proprietaire);

    private sealed record Mandat(string Objet, string Texte);

    private sealed record Protection(string Datacenter, string Valeur);

    private sealed record Enregistrement(byte[] UserHandle, string Nom, bool Admin, string Upn);

    private sealed record Contresignature(string PasskeyId, string Proprietaire, byte[] ClePublique);

    private sealed record LiaisonConnecteur(string Enrolement, string Code);

    /// <summary>Maximum number of passkeys waiting for countersignature per person (safety bound of the store).</summary>
    public const int EnAttenteMax = 3;

    /// <summary>Connector that signs the scopes.</summary>
    public string Connecteur => connecteur;

    /// <summary>True if passkeys are simulated (demo, tests).</summary>
    public bool Simule => verificateur.Simule;

    /// <summary>Passkeys of a person.</summary>
    public async Task<IReadOnlyList<PasskeyConnue>> DeAsync(string oid, CancellationToken ct) =>
        [.. (await stock.ListerAsync(ct)).Where(p => p.Oid == oid).OrderBy(p => p.Ajoutee)];

    /// <summary>True if at least one administrator passkey is active and usable (without it, nobody can sign the arming of a production).</summary>
    public async Task<bool> AdminActiveAsync(CancellationToken ct) => (await stock.ListerAsync(ct)).Any(p => p.Admin && Utilisable(p));

    /// <summary>Passkeys waiting for a countersignature (everyone's).</summary>
    public async Task<IReadOnlyList<PasskeyConnue>> EnAttenteAsync(CancellationToken ct) =>
        [.. (await stock.ListerAsync(ct)).Where(p => p.Etat == EtatPasskey.EnAttente).OrderBy(p => p.Ajoutee)];

    /// <summary>
    ///     Challenge to sign a scope: shape verified, recipient = this connector, end at most <paramref name="dureeMax" /> from now; the
    ///     passkey signs SHA-256(d ‖ bytes(P)). <paramref name="distant" />: out-of-stack connector serving the datacenter; the scope may
    ///     then name it (its proof goes with the orders, it checks it again with its own keys).
    /// </summary>
    public async Task<ResultatPasskey<DefiEmis>> DefiArmementAsync(PorteePasskey portee, TimeSpan dureeMax, CancellationToken ct, string? distant = null)
    {
        var maintenant = temps.GetUtcNow();
        if (!portee.EstBienFormee() || (portee.Connecteur != connecteur && portee.Connecteur != distant) || portee.Fin <= maintenant
            || (portee.Fin > maintenant + dureeMax && !(portee.EstSansFin && portee.Connecteur == connecteur)))
            return ResultatPasskey<DefiEmis>.Non(CodesPasskey.PorteeRefusee);
        var actives = (await DeAsync(portee.Oid, ct)).Where(Utilisable).ToList();
        if (actives.Count == 0)
            return ResultatPasskey<DefiEmis>.Non(CodesPasskey.AucunePasskey);

        return Emettre(portee, portee.Oid, d => PorteePasskey.Defi(d, portee), defi => verificateur.OptionsAssertion(defi, actives));
    }

    /// <summary>
    ///     Signature of a scope: challenge served once, belonging to this person, less than 2 min old; active passkey of the person;
    ///     assertion verified against the challenge recomputed from the connector's copy; the scope is then registered, if the door that receives
    ///     the answer is the one that asked for it (<paramref name="admise" />).
    /// </summary>
    public async Task<ResultatPasskey<PorteeSignee>> SignerAsync(string? defiId, string? reponse, string oid, CancellationToken ct,
        Func<PorteePasskey, bool>? admise = null)
    {
        if (defis.Prendre<PorteePasskey>(defiId, oid) is not { Sujet: PorteePasskey portee } defi)
            return ResultatPasskey<PorteeSignee>.Non(CodesPasskey.DefiInvalide);
        if (admise?.Invoke(portee) == false)
            return ResultatPasskey<PorteeSignee>.Non(CodesPasskey.PorteeRefusee);
        if (await VerifierAsync(defi, reponse, p => p.Oid == oid, ct) is not { } signataire)
            return ResultatPasskey<PorteeSignee>.Non(CodesPasskey.SignatureRefusee);

        var id = portees.Enregistrer(portee, new PreuvePortee(portee, ReponsePasskey.B64(defi.D), defi.Options, reponse!));
        // Removed since the verification: its scopes were cancelled before this one was there.
        if (!await EncoreActiveAsync(signataire.Id, oid, ct))
        {
            portees.Oublier(id);
            return ResultatPasskey<PorteeSignee>.Non(CodesPasskey.SignatureRefusee);
        }

        logger.LogInformation("Portée {Id} signée par {Oid} sur {Datacenter} : {Gestes}, {Nombre} au plus, jusqu'à {Fin:O}", id, oid,
            portee.Datacenter, string.Join(',', portee.Gestes), portee.NombreMax, portee.Fin);
        return ResultatPasskey<PorteeSignee>.Ok(new PorteeSignee(id, portee));
    }

    /// <summary>
    ///     Signature of a job scope (scheduling, recurrence, API token): same checks as <see cref="SignerAsync" />, the scope
    ///     must carry its reference (<see cref="PorteePasskey.Job" />); nothing is armed now, the returned proof is kept with the job.
    /// </summary>
    public async Task<ResultatPasskey<PreuvePortee>> SignerPreuveAsync(string? defiId, string? reponse, string oid, CancellationToken ct)
    {
        if (defis.Prendre<PorteePasskey>(defiId, oid) is not { Sujet: PorteePasskey { Job: not null } portee } defi)
            return ResultatPasskey<PreuvePortee>.Non(CodesPasskey.DefiInvalide);
        if (await VerifierAsync(defi, reponse, p => p.Oid == oid, ct) is null)
            return ResultatPasskey<PreuvePortee>.Non(CodesPasskey.SignatureRefusee);
        logger.LogInformation("Portée de job {Job} signée par {Oid} sur {Datacenter} : {Gestes}, {Nombre} exécutions au plus, jusqu'à {Fin:O}",
            portee.Job, oid, portee.Datacenter, string.Join(',', portee.Gestes), portee.NombreMax, portee.Fin);
        return ResultatPasskey<PreuvePortee>.Ok(new PreuvePortee(portee, ReponsePasskey.B64(defi.D), defi.Options, reponse!));
    }

    /// <summary>
    ///     Execution of a scheduled job (or of a recurrence, of a token): the kept proof is checked again (scope of this connector and of
    ///     this reference, before its end, executions under its number, challenge recomputed from <c>d</c> and the scope, passkey of the person
    ///     still active, valid signature; the passkey counter is not replayed), then the execution is taken on the connector counter
    ///     (<see cref="ICompteurPortees" />, under the signed number), then a derived scope covers this single run
    ///     (<paramref name="jobId" />, one operation) until <paramref name="finJob" />. Null if armed, otherwise the refusal code.
    /// </summary>
    /// <remarks>
    ///     <c>distant</c>: out-of-stack connector of the datacenter; the scope naming it is admitted, and its proof is kept with the
    ///     run to go out in its orders (the remote connector checks it again and counts the run).
    /// </remarks>
    public async Task<string?> RearmerAsync(PreuvePortee preuve, string reference, string jobId, DateTimeOffset finJob, CancellationToken ct,
        string? distant = null)
    {
        var portee = preuve.Portee;
        if (await RefusPreuveAsync(preuve, reference, ct, distant) is { } refus)
            return refus;
        // Counted after the signature: a false proof does not use up the series. A scope without an end has no series.
        if (portee.EstSansFin && portee.Connecteur != connecteur)
            return CodesPasskey.PorteeRefusee;
        if (!portee.EstSansFin && !await _Compteur.PrendreAsync(CleCompteur.De(portee), portee.NombreMax, portee.Fin, ct))
            return CodesPasskey.PorteeDepassee;

        portees.EnregistrerPourJob(portee, jobId, finJob, distant is not null && portee.Connecteur == distant ? preuve : null);
        // Same as at the signature: a passkey removed since the check leaves no run armed.
        if (await EncoreActiveAsync(ReponsePasskey.Id(preuve.Reponse), portee.Oid, ct))
            return null;
        portees.AnnulerJob(jobId);
        return CodesPasskey.SignatureRefusee;
    }

    /// <summary>Is the passkey still an active one of this person, read again after the scope it signed is registered?</summary>
    private async Task<bool> EncoreActiveAsync(string? passkeyId, string oid, CancellationToken ct) =>
        (await stock.ListerAsync(ct)).Any(p => p.Id == passkeyId && p.Oid == oid && Utilisable(p));

    /// <summary>
    ///     Write of an API token in production under passkey: the proof signed when the token was created (<paramref name="reference" />) is
    ///     checked again like a job's one (this connector, before its end, challenge recomputed, passkey of the person still active, valid
    ///     signature), then it must cover the order: same person and datacenter, action within its families, signed targets; each operation
    ///     (number) is counted under the signed number (signed cap, <see cref="CompteurJeton" />), refused beyond it. Nothing is armed: each
    ///     write of the token redoes this check. Null if covered, otherwise the refusal code.
    /// </summary>
    public async Task<string?> VerifierJetonAsync(PreuvePortee preuve, string reference, Ordre ordre, ProxmoxWrite? ecriture, CancellationToken ct)
    {
        if (await RefusPreuveAsync(preuve, reference, ct) is { } refus)
            return refus;
        // The token reference is not a job: the scope covers the token's writes, in a job or not.
        if (!(preuve.Portee with { Job = null }).Couvre(ordre, ecriture, temps.GetUtcNow()))
            return CodesVeto.NonArme;
        _Jetons ??= new CompteurJeton(_Compteur, temps);
        // Local connector: in the core process, the operation number does not need a bound on orders (the remote one does bound it).
        return await _Jetons.PrendreAsync(preuve.Portee, ordre.Emetteur.NumeroOperation, ordre.Id, int.MaxValue, ct)
            ? null
            : CodesPasskey.PorteeDepassee;
    }

    /// <summary>
    ///     Challenge of core key rotation: an active admin passkey of this admin (role re-read, <paramref name="admin" />) signs
    ///     SHA-256(d ‖ bytes(<see cref="PorteePasskey.Rotation" />)), bound to the new prepared key (<paramref name="kid" />,
    ///     <paramref name="clePublique" />).
    /// </summary>
    public async Task<ResultatPasskey<DefiEmis>> DefiRotationAsync(string adminOid, bool admin, string kid, string clePublique, CancellationToken ct)
    {
        if (!admin)
            return ResultatPasskey<DefiEmis>.Non(CodesPasskey.AucunePasskey);
        var signataires = (await DeAsync(adminOid, ct)).Where(p => p.Admin && Utilisable(p)).ToList();
        if (signataires.Count == 0)
            return ResultatPasskey<DefiEmis>.Non(CodesPasskey.AucunePasskey);
        var sujet = new Rotation(PorteePasskey.Rotation(kid, clePublique));
        return Emettre(sujet, adminOid, d => PorteePasskey.Defi(d, sujet.Sujet), defi => verificateur.OptionsAssertion(defi, signataires));
    }

    /// <summary>
    ///     Signed rotation: challenge served once, belonging to this admin, active admin passkey, admin role re-read; returns the proof (bound
    ///     to the new key), carried by the announcement and checked again by each remote connector; null otherwise.
    /// </summary>
    public async Task<PreuvePortee?> SignerRotationAsync(string? defiId, string? reponse, string adminOid, bool admin, CancellationToken ct)
    {
        if (!admin || defis.Prendre<Rotation>(defiId, adminOid) is not { Sujet: Rotation sujet } defi
            || await VerifierAsync(defi, reponse, p => p.Oid == adminOid && p.Admin, ct) is null)
            return null;
        logger.LogInformation("Rotation de la clé du cœur vers {Kid} signée par {Admin}", sujet.Sujet.Datacenter, adminOid);
        return new PreuvePortee(sujet.Sujet, ReponsePasskey.B64(defi.D), defi.Options, reponse!);
    }

    /// <summary>
    ///     Challenge of a protected setting (turning off production arming by passkey): an active admin passkey of this admin (role re-read,
    ///     <paramref name="admin" />) signs SHA-256(d ‖ bytes(<see cref="PorteePasskey.Reglage" />)), bound to this setting and this value.
    /// </summary>
    public async Task<ResultatPasskey<DefiEmis>> DefiReglageAsync(string adminOid, bool admin, string cle, string valeur, CancellationToken ct)
    {
        var signataires = admin ? (await DeAsync(adminOid, ct)).Where(p => p.Admin && Utilisable(p)).ToList() : [];
        return signataires.Count == 0
            ? ResultatPasskey<DefiEmis>.Non(CodesPasskey.AucunePasskey)
            : Emettre(new Reglage(cle, valeur), adminOid, d => PorteePasskey.Defi(d, PorteePasskey.Reglage(cle, valeur)),
                defi => verificateur.OptionsAssertion(defi, signataires));
    }

    /// <summary>
    ///     True if this admin signed this value of this setting: challenge served once, belonging to them, active admin passkey, admin role
    ///     re-read.
    /// </summary>
    public async Task<bool> SignerReglageAsync(string? defiId, string? reponse, string adminOid, bool admin, string cle, string valeur, CancellationToken ct)
    {
        if (!admin || defis.Prendre<Reglage>(defiId, adminOid) is not { Sujet: Reglage sujet } defi || sujet != new Reglage(cle, valeur)
            || await VerifierAsync(defi, reponse, p => p.Oid == adminOid && p.Admin, ct) is null)
            return false;
        logger.LogInformation("Réglage {Cle} = {Valeur} signé par {Admin}", cle, valeur, adminOid);
        return true;
    }

    /// <summary>
    ///     Challenge to remove the passkey of another admin: an active admin passkey of this admin (role re-read, <paramref name="admin" />) signs
    ///     this removal only (<see cref="PorteePasskey.Retrait" />).
    /// </summary>
    public async Task<ResultatPasskey<DefiEmis>> DefiRetraitAsync(string adminOid, bool admin, string oid, string id, CancellationToken ct)
    {
        var signataires = admin ? (await DeAsync(adminOid, ct)).Where(p => p.Admin && Utilisable(p)).ToList() : [];
        return signataires.Count == 0
            ? ResultatPasskey<DefiEmis>.Non(CodesPasskey.AucunePasskey)
            : Emettre(new Retrait(id, oid), adminOid, d => PorteePasskey.Defi(d, PorteePasskey.Retrait(id, oid)),
                defi => verificateur.OptionsAssertion(defi, signataires));
    }

    /// <summary>True if this admin signed this removal: challenge served once, belonging to them, active admin passkey, admin role re-read.</summary>
    public async Task<bool> SignerRetraitAsync(string? defiId, string? reponse, string adminOid, bool admin, string oid, string id, CancellationToken ct) =>
        admin && defis.Prendre<Retrait>(defiId, adminOid) is { Sujet: Retrait sujet } defi && sujet == new Retrait(id, oid)
        && await VerifierAsync(defi, reponse, p => p.Oid == adminOid && p.Admin, ct) is not null;

    /// <summary>
    ///     Challenge to allow the request of an API key: an active passkey of this person signs this request (<paramref name="objet" />) and this sentence
    ///     (<paramref name="texte" />) only (<see cref="PorteePasskey.Mandat" />).
    /// </summary>
    public async Task<ResultatPasskey<DefiEmis>> DefiMandatAsync(string oid, string objet, string texte, CancellationToken ct)
    {
        var signataires = (await DeAsync(oid, ct)).Where(Utilisable).ToList();
        return signataires.Count == 0
            ? ResultatPasskey<DefiEmis>.Non(CodesPasskey.AucunePasskey)
            : Emettre(new Mandat(objet, texte), oid, d => PorteePasskey.Defi(d, PorteePasskey.Mandat(objet, texte)),
                defi => verificateur.OptionsAssertion(defi, signataires));
    }

    /// <summary>True if this person signed this approval: challenge served once, belonging to them, active passkey.</summary>
    public async Task<bool> SignerMandatAsync(string? defiId, string? reponse, string oid, string objet, string texte, CancellationToken ct) =>
        defis.Prendre<Mandat>(defiId, oid) is { Sujet: Mandat sujet } defi && sujet == new Mandat(objet, texte)
        && await VerifierAsync(defi, reponse, p => p.Oid == oid, ct) is not null;

    /// <summary>
    ///     Challenge to change the protection of a datacenter (<paramref name="valeur" />): an active passkey of <paramref name="oid" /> signs this
    ///     change only (<see cref="PorteePasskey.Protection" />).
    /// </summary>
    public async Task<ResultatPasskey<DefiEmis>> DefiProtectionAsync(string oid, string datacenter, string valeur, CancellationToken ct)
    {
        var signataires = (await DeAsync(oid, ct)).Where(Utilisable).ToList();
        return signataires.Count == 0
            ? ResultatPasskey<DefiEmis>.Non(CodesPasskey.AucunePasskey)
            : Emettre(new Protection(datacenter, valeur), oid, d => PorteePasskey.Defi(d, PorteePasskey.Protection(datacenter, valeur)),
                defi => verificateur.OptionsAssertion(defi, signataires));
    }

    /// <summary>True if this person signed this change of protection: challenge served once, belonging to them, active passkey.</summary>
    public async Task<bool> SignerProtectionAsync(string? defiId, string? reponse, string oid, string datacenter, string valeur, CancellationToken ct) =>
        defis.Prendre<Protection>(defiId, oid) is { Sujet: Protection sujet } defi && sujet == new Protection(datacenter, valeur)
        && await VerifierAsync(defi, reponse, p => p.Oid == oid, ct) is not null;

    /// <summary>True if this passkey can sign for an admin (switch off the arming by passkey, countersign).</summary>
    public async Task<bool> EstAdminActiveAsync(string oid, string id, CancellationToken ct) => (await DeAsync(oid, ct)).Any(p => p.Id == id && p.Admin && Utilisable(p));

    /// <summary>
    ///     Check of a kept proof (scheduled job, recurrence, token): scope of this connector and of this reference, well formed, before its
    ///     end, challenge recomputed from <c>d</c> and the scope, passkey of the person still active, valid signature (the passkey counter
    ///     is not replayed). Null if valid, otherwise the refusal code.
    /// </summary>
    private async Task<string?> RefusPreuveAsync(PreuvePortee preuve, string reference, CancellationToken ct, string? distant = null)
    {
        var portee = preuve.Portee;
        if (portee.Job != reference || (portee.Connecteur != connecteur && (distant is null || portee.Connecteur != distant)) || !portee.EstBienFormee()
            || temps.GetUtcNow() >= portee.Fin)
            return CodesPasskey.PorteeRefusee;
        return await PreuvesPasskey.VerifierAsync(preuve, stock, verificateur, p => p.Oid == portee.Oid, ct) is null
            ? CodesPasskey.SignatureRefusee
            : null;
    }

    /// <summary>Challenge to create a passkey; <paramref name="admin" />: the person is an admin (their passkey will be able to countersign).</summary>
    public async Task<ResultatPasskey<DefiEmis>> DefiEnregistrementAsync(string oid, string upn, string nom, bool admin, CancellationToken ct)
    {
        var handle = SHA256.HashData(Encoding.UTF8.GetBytes(oid));
        var existantes = await DeAsync(oid, ct);
        // Bound of the store: any signed-in person can create some, only an admin activates them.
        if (existantes.Count(p => p.Etat == EtatPasskey.EnAttente) >= EnAttenteMax)
            return ResultatPasskey<DefiEmis>.Non(CodesPasskey.TropEnAttente);
        return Emettre(new Enregistrement(handle, Nom(nom), admin, upn), oid, d => d,
            defi => verificateur.OptionsCreation(handle, upn, defi, existantes));
    }

    /// <summary>
    ///     Registers the created passkey: waiting for the countersignature of a known admin, except the very first admin
    ///     passkey of the connector, its anchor (no active admin passkey yet). New id, bound of pending passkeys and anchor are
    ///     decided on the very reading of the write: several tabs or two admins at once do not exceed it. <paramref name="admin" />: role read
    ///     again now, a role lost since the challenge does not make an admin passkey.
    /// </summary>
    public async Task<ResultatPasskey<PasskeyConnue>> EnregistrerAsync(string? defiId, string? reponse, string oid, CancellationToken ct, bool admin = true)
    {
        if (defis.Prendre<Enregistrement>(defiId, oid) is not { Sujet: Enregistrement sujet } defi)
            return ResultatPasskey<PasskeyConnue>.Non(CodesPasskey.DefiInvalide);
        if (reponse is null || await verificateur.VerifierCreationAsync(defi.Options, reponse, ct) is not { } cle)
            return ResultatPasskey<PasskeyConnue>.Non(CodesPasskey.SignatureRefusee);

        admin &= sujet.Admin;
        var refus = CodesPasskey.SignatureRefusee;
        var ancre = false;
        var passkey = await stock.ChangerAsync(tout =>
        {
            if (tout.Any(p => p.Id == cle.Id))
                return null;
            ancre = admin && !tout.Any(p => p is { Admin: true, Etat: EtatPasskey.Active } && Utilisable(p));
            if (!ancre && tout.Count(p => p.Oid == oid && p.Etat == EtatPasskey.EnAttente) >= EnAttenteMax)
            {
                refus = CodesPasskey.TropEnAttente;
                return null;
            }

            return new PasskeyConnue(cle.Id, oid, sujet.Nom, cle.ClePublique, sujet.UserHandle, cle.Compteur, admin,
                ancre ? EtatPasskey.Active : EtatPasskey.EnAttente, temps.GetUtcNow(), null, verificateur.Simule, sujet.Upn);
        }, ct);
        if (passkey is null)
            return ResultatPasskey<PasskeyConnue>.Non(refus);
        logger.LogInformation("Passkey {Id} enregistrée pour {Oid} : {Etat}{Ancre}", passkey.Id, oid, passkey.Etat, ancre ? " (ancre)" : "");
        return ResultatPasskey<PasskeyConnue>.Ok(passkey);
    }

    /// <summary>Challenge of countersignature of a pending passkey by an admin; they sign SHA-256(d ‖ id ‖ person).</summary>
    public async Task<ResultatPasskey<DefiEmis>> DefiContresignatureAsync(string adminOid, string passkeyId, CancellationToken ct)
    {
        var tout = await stock.ListerAsync(ct);
        // Never one's own passkey: the countersignature is another admin's review.
        if (tout.FirstOrDefault(p => p.Id == passkeyId) is not { Etat: EtatPasskey.EnAttente } cible || cible.Oid == adminOid)
            return ResultatPasskey<DefiEmis>.Non(CodesPasskey.ContresignatureRefusee);
        var signataires = tout.Where(p => p.Oid == adminOid && p.Admin && Utilisable(p)).ToList();
        if (signataires.Count == 0)
            return ResultatPasskey<DefiEmis>.Non(CodesPasskey.ContresignatureRefusee);

        var sujet = new Contresignature(cible.Id, cible.Oid, cible.ClePublique);
        return Emettre(sujet, adminOid, d => DefiContresignature(d, sujet), defi => verificateur.OptionsAssertion(defi, signataires));
    }

    /// <summary>Countersignature: assertion of an active admin passkey of this admin; the targeted passkey becomes active.</summary>
    public async Task<ResultatPasskey<PasskeyConnue>> ContresignerAsync(string? defiId, string? reponse, string adminOid, CancellationToken ct)
    {
        if (defis.Prendre<Contresignature>(defiId, adminOid) is not { Sujet: Contresignature sujet } defi)
            return ResultatPasskey<PasskeyConnue>.Non(CodesPasskey.DefiInvalide);
        if (await VerifierAsync(defi, reponse, p => p.Oid == adminOid && p.Admin && p.Id != sujet.PasskeyId, ct) is null)
            return ResultatPasskey<PasskeyConnue>.Non(CodesPasskey.SignatureRefusee);
        // Still pending, of the same person and with the same key, at the very moment of the write: a passkey removed in the meantime does not come
        // back, and another key registered under its identifier is not the one that was reviewed.
        var active = await stock.ChangerAsync(tout =>
            tout.FirstOrDefault(p => p.Id == sujet.PasskeyId) is { Etat: EtatPasskey.EnAttente } cible && cible.Oid == sujet.Proprietaire && cible.Oid != adminOid
                && cible.ClePublique.AsSpan().SequenceEqual(sujet.ClePublique)
                ? cible with { Etat = EtatPasskey.Active }
                : null, ct);
        if (active is null)
            return ResultatPasskey<PasskeyConnue>.Non(CodesPasskey.ContresignatureRefusee);

        logger.LogInformation("Passkey {Id} de {Oid} contresignée par {Admin}", active.Id, active.Oid, adminOid);
        return ResultatPasskey<PasskeyConnue>.Ok(active);
    }

    /// <summary>
    ///     Challenge to bind a connector ("Add a production"): an active admin passkey signs SHA-256(d ‖ mark ‖ enrollment ‖
    ///     binding code), the code seen on screen.
    /// </summary>
    public async Task<ResultatPasskey<DefiEmis>> DefiLiaisonAsync(string adminOid, bool admin, string enrolement, string code, CancellationToken ct)
    {
        if (!admin)
            return ResultatPasskey<DefiEmis>.Non(CodesPasskey.AucunePasskey);
        var signataires = (await DeAsync(adminOid, ct)).Where(p => p.Admin && Utilisable(p)).ToList();
        if (signataires.Count == 0)
            return ResultatPasskey<DefiEmis>.Non(CodesPasskey.AucunePasskey);
        var sujet = new LiaisonConnecteur(enrolement, code);
        return Emettre(sujet, adminOid, d => DefiLiaison(d, sujet), defi => verificateur.OptionsAssertion(defi, signataires));
    }

    /// <summary>
    ///     Signed binding: challenge served once, belonging to this admin, active admin passkey, and admin role re-read at signing
    ///     (<paramref name="admin" />, no. 28: the passkey flag is frozen at its registration); returns the signed (enrollment, code), null otherwise.
    /// </summary>
    public async Task<(string Enrolement, string Code)?> LierAsync(string? defiId, string? reponse, string adminOid, bool admin, CancellationToken ct)
    {
        if (!admin)
            return null;
        if (defis.Prendre<LiaisonConnecteur>(defiId, adminOid) is not { Sujet: LiaisonConnecteur sujet } defi
            || await VerifierAsync(defi, reponse, p => p.Oid == adminOid && p.Admin, ct) is null)
            return null;
        logger.LogInformation("Liaison du connecteur {Enrolement} signée par {Admin}", sujet.Enrolement, adminOid);
        return (sujet.Enrolement, sujet.Code);
    }

    /// <summary>Renames a passkey of the person.</summary>
    public async Task<ResultatPasskey<PasskeyConnue>> NommerAsync(string oid, string id, string nom, CancellationToken ct)
    {
        if ((await DeAsync(oid, ct)).All(p => p.Id != id))
            return ResultatPasskey<PasskeyConnue>.Non(CodesPasskey.SignatureRefusee);
        // Re-read at write time: if removed in the meantime, it is not recreated.
        var renommee = await stock.ChangerAsync(tout => tout.FirstOrDefault(p => p.Id == id && p.Oid == oid) is { } passkey ? passkey with { Nom = Nom(nom) } : null, ct);
        return renommee is null ? ResultatPasskey<PasskeyConnue>.Non(CodesPasskey.SignatureRefusee) : ResultatPasskey<PasskeyConnue>.Ok(renommee);
    }

    /// <summary>
    ///     Removes a passkey of the person; the last active one cannot be removed. Decided under the store lock: two removals at the same time
    ///     never leave the person without an active passkey.
    /// </summary>
    public async Task<string?> RetirerAsync(string oid, string id, CancellationToken ct)
    {
        if (await stock.RetirerSiAsync(id, tout => RefusRetrait([.. tout.Where(p => p.Oid == oid)], id), ct) is { } refus)
            return refus;
        // Their ongoing scopes drop with it: a scope does not say which passkey signed it.
        portees.AnnulerDe(oid);
        logger.LogInformation("Passkey {Id} de {Oid} retirée", id, oid);
        return null;
    }

    /// <summary>Refusal to remove <paramref name="id" /> among the person's passkeys: absent, or their last active one; null: allowed.</summary>
    private static string? RefusRetrait(IReadOnlyList<PasskeyConnue> siennes, string id) =>
        siennes.FirstOrDefault(p => p.Id == id) is not { } passkey ? CodesPasskey.SignatureRefusee
        : passkey.Etat == EtatPasskey.Active && siennes.Count(p => p.Etat == EtatPasskey.Active) == 1 ? CodesPasskey.DernierePasskey
        : null;

    /// <summary>
    ///     Removal by an admin of another person's passkey (key lost or stolen, person gone), even their last active one;
    ///     their ongoing scopes drop with it. The admin role is verified by the caller.
    /// </summary>
    public async Task<string?> RetirerParAdminAsync(string adminOid, string oid, string id, CancellationToken ct)
    {
        if (string.Equals(adminOid, oid, StringComparison.Ordinal) || (await DeAsync(oid, ct)).All(p => p.Id != id))
            return CodesPasskey.SignatureRefusee;
        await stock.RetirerAsync(id, ct);
        portees.AnnulerDe(oid);
        logger.LogInformation("Passkey {Id} de {Oid} retirée par {Admin}", id, oid, adminOid);
        return null;
    }

    /// <summary>Countersignature challenge: SHA-256(d ‖ mark ‖ id ‖ person), fields prefixed with their length.</summary>
    private static byte[] DefiContresignature(byte[] d, Contresignature sujet)
    {
        var portee = new PorteePasskey("wilco-contresigne-v1", sujet.PasskeyId, sujet.Proprietaire, ["0000"], [], 1, DateTimeOffset.UnixEpoch, null);
        return PorteePasskey.Defi(d, portee);
    }

    private static byte[] DefiLiaison(byte[] d, LiaisonConnecteur sujet) =>
        PorteePasskey.Defi(d, new PorteePasskey("wilco-liaison-v1", sujet.Enrolement, sujet.Code, ["0000"], [], 1, DateTimeOffset.UnixEpoch, null));

    private ResultatPasskey<DefiEmis> Emettre(object sujet, string oid, Func<byte[], byte[]> defi, Func<byte[], string> options)
    {
        if (defis.Emettre(sujet, oid, "") is not { } emis)
            return ResultatPasskey<DefiEmis>.Non(CodesPasskey.Indisponible);
        try
        {
            var json = options(defi(emis.D));
            defis.Options(emis.Id, json);
            return ResultatPasskey<DefiEmis>.Ok(new DefiEmis(emis.Id, json));
        }
        catch (InvalidOperationException e)
        {
            logger.LogWarning("Passkeys indisponibles : {Message}", e.Message);
            return ResultatPasskey<DefiEmis>.Non(CodesPasskey.Indisponible);
        }
    }

    /// <summary>
    ///     Verifies an assertion for a taken challenge: passkey that answered, usable and admitted; counter updated on the passkey re-read at
    ///     write time (removed during verification: it does not come back, the signature is refused).
    /// </summary>
    private async Task<PasskeyConnue?> VerifierAsync(DefisPasskey.Defi defi, string? reponse, Func<PasskeyConnue, bool> admise, CancellationToken ct)
    {
        var id = ReponsePasskey.Id(reponse);
        if (id is null || (await stock.ListerAsync(ct)).FirstOrDefault(p => p.Id == id) is not { } passkey || !Utilisable(passkey) || !admise(passkey)
            || await verificateur.VerifierAssertionAsync(defi.Options, reponse!, passkey, ct) is not { } compteur)
            return null;
        var maintenant = temps.GetUtcNow();
        return await stock.ChangerAsync(tout =>
            tout.FirstOrDefault(p => p.Id == passkey.Id) is { } actuelle && Utilisable(actuelle) && admise(actuelle)
                ? actuelle with { Compteur = Math.Max(actuelle.Compteur, compteur), Utilisee = maintenant }
                : null, ct);
    }

    private bool Utilisable(PasskeyConnue passkey) => passkey.Etat == EtatPasskey.Active && passkey.Simulee == verificateur.Simule;

    // Name displayed and kept: characters refused in a name (controls, writing direction changes: shared rule HiddenCharacters)
    // replaced by a space, ends trimmed, 64 characters at most.
    internal static string Nom(string nom)
    {
        var propre = new string([.. (nom ?? "").Select(c => Entities.Validation.HiddenCharacters.Is(c) ? ' ' : c)]).Trim();
        return propre.Length == 0 ? "Passkey" : propre[..Math.Min(propre.Length, 64)];
    }
}
