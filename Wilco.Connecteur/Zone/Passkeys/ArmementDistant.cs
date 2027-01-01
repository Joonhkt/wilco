using Entities.Settings;
using Microsoft.Extensions.Logging;
using Wilco.Connecteur.Proxmox;
using Wilco.Contrats;

namespace Wilco.Connecteur.Zone.Passkeys;

/// <summary>
///     Passkey proofs kept or transmitted (signed scope, token, rotation of the core key): challenge recomputed from <c>d</c> and the scope;
///     assertion options rebuilt here (recomputed challenge, passkey that answered, user verification required), never taken from
///     the proof; assertion verified with the public key of a known passkey (counter not replayed: the proof is re-read).
/// </summary>
public static class PreuvesPasskey
{
    /// <summary>Size of the nonce: fixed, otherwise its end could pass for the beginning of the scope.</summary>
    private const int OctetsAlea = 32;

    /// <summary>Challenge recomputed (base64url) from the nonce and the scope of the proof; null if <c>d</c> is unreadable or of another size.</summary>
    public static string? Defi(PreuvePortee preuve)
    {
        try
        {
            var alea = System.Buffers.Text.Base64Url.DecodeFromChars(preuve.D);
            return alea.Length == OctetsAlea ? ReponsePasskey.B64(PorteePasskey.Defi(alea, preuve.Portee)) : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>
    ///     Passkey that signed the proof, if it is known, active, of the same nature (simulated or not) as the verifier, admitted
    ///     (<paramref name="admise" />), and if the assertion is valid for the recomputed challenge; otherwise null.
    /// </summary>
    public static async Task<PasskeyConnue?> VerifierAsync(PreuvePortee preuve, IStockPasskeys stock, IVerificateurPasskey verificateur,
        Func<PasskeyConnue, bool> admise, CancellationToken ct)
    {
        if (Defi(preuve) is not { } defi || ReponsePasskey.Id(preuve.Reponse) is not { } id
            || (await stock.ListerAsync(ct)).FirstOrDefault(p => p.Id == id) is not { } passkey
            || passkey.Etat != EtatPasskey.Active || passkey.Simulee != verificateur.Simule || !admise(passkey))
            return null;
        var options = verificateur.OptionsAssertion(System.Buffers.Text.Base64Url.DecodeFromChars(defi), [passkey]);
        return await verificateur.VerifierAssertionAsync(options, preuve.Reponse, passkey with { Compteur = 0 }, ct) is null ? null : passkey;
    }
}

/// <summary>
///     Writes of an API token (or of a job run) counted under the signed number of its scope: an operation (number provided by the core)
///     counts once under that number, but the connector counts itself the orders it accepts for it (distinct, single-use order
///     numbers) and refuses any beyond <c>ordresParOperation</c>: a number reused by a compromised core does not lift the cap.
///     The count of the signed number is the connector's (<see cref="ICompteurPortees" />); an operation is forgotten at the end of its
///     scope (bounded memory).
/// </summary>
public sealed class CompteurJeton(ICompteurPortees compteur, TimeProvider temps)
{
    private readonly Lock _Verrou = new();
    private readonly Dictionary<string, Operation> _Operations = new(StringComparer.Ordinal);

    /// <summary>Tracked operation: the take on the counter (only one, shared by its orders that arrived together) and its admitted orders.</summary>
    private sealed record Operation(DateTimeOffset Fin, Task<bool> Prise)
    {
        public HashSet<string> Ordres { get; } = new(StringComparer.Ordinal);
    }

    /// <summary>Operations kept in memory (scope ends not yet passed).</summary>
    public int Suivies
    {
        get
        {
            lock (_Verrou)
                return _Operations.Count;
        }
    }

    /// <summary>
    ///     True if the order <paramref name="ordre" /> of operation <paramref name="numero" /> passes: already counted, or under the order cap
    ///     of an operation already counted, or a new operation under the signed number (and counts it).
    /// </summary>
    public async Task<bool> PrendreAsync(PorteePasskey portee, string? numero, string ordre, int ordresParOperation, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(numero) || string.IsNullOrEmpty(ordre))
            return false;
        var cle = CleCompteur.De(portee);
        var cleOperation = cle + "|" + numero;
        Operation operation;
        TaskCompletionSource<bool>? reservation = null;
        // The operation is reserved under the lock BEFORE the take: the orders of a same operation that arrived together (bulk action)
        // wait for this single take instead of each doing one.
        lock (_Verrou)
        {
            Purger();
            if (_Operations.TryGetValue(cleOperation, out var connue))
                operation = connue;
            else
            {
                reservation = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                operation = new Operation(portee.Fin, reservation.Task);
                _Operations[cleOperation] = operation;
            }
        }

        if (reservation is not null)
        {
            var prise = false;
            try
            {
                prise = await compteur.PrendreAsync(cle, portee.NombreMax, portee.Fin, ct);
            }
            finally
            {
                // Refused or interrupted: the operation is not counted, a following order will retry it.
                if (!prise)
                    lock (_Verrou)
                        _Operations.Remove(cleOperation);
                reservation.SetResult(prise);
            }
        }

        if (!await operation.Prise.WaitAsync(ct))
            return false;
        lock (_Verrou)
            return Ajouter(operation.Ordres, ordre, ordresParOperation);
    }

    private static bool Ajouter(HashSet<string> ordres, string ordre, int plafond) => ordres.Contains(ordre) || (ordres.Count < plafond && ordres.Add(ordre));

    private void Purger()
    {
        var maintenant = temps.GetUtcNow();
        foreach (var echue in _Operations.Where(o => o.Value.Fin <= maintenant).Select(o => o.Key).ToList())
            _Operations.Remove(echue);
    }
}

/// <summary>
///     Arming of the remote (out-of-stack) connector under "Production arming by passkey": the scope proof travels in the order signed
///     by the core (<see cref="Ordre.Preuve" />) and the connector judges it with ITS trusted keys (<c>passkeys.json</c> of the VM): active
///     passkey of the issuing person, recomputed challenge, scope for this connector and this datacenter, before its end, actions and targets. The signed
///     number is counted here; a scope seen during a previous startup never starts again from zero (refused, to be signed again). Setting
///     off or order without proof: any non-exempt write is refused, as before.
/// </summary>
public sealed class ArmementDistant(
    string connecteur,
    IReadOnlyCollection<string> datacenters,
    IStockPasskeys confiance,
    IVerificateurPasskey verificateur,
    IConnecteurSettings settings,
    ICompteurPortees compteur,
    TimeProvider temps,
    ILogger logger,
    RevocationsPortees? revocations = null) : IArmementZone, IDisposable
{
    /// <summary>Prefix of API token scopes (<see cref="PorteePasskey.Job" />).</summary>
    public const string PrefixeJeton = "jeton:";

    private readonly RegistrePortees _Portees = new(temps);
    private readonly CompteurJeton _Jetons = new(compteur, temps);
    private readonly CompteurJeton _Lancements = new(compteur, temps);
    private readonly SemaphoreSlim _Verrou = new(1, 1);
    private readonly RevocationsPortees _Revocations = revocations ?? new RevocationsPortees(null, temps);
    private readonly Lock _VerrouBattement = new();
    private ITimer? _Battement;

    /// <summary>Last write of the contact by the heartbeat (tests).</summary>
    internal Task DernierBattement { get; private set; } = Task.CompletedTask;

    /// <inheritdoc />
    public void Dispose()
    {
        ArreterBattement();
        _Verrou.Dispose();
        if (revocations is null)
            _Revocations.Dispose();
    }

    /// <summary>Revocation received from the core (verified signed order): kept, any proof of these scopes refused from then on.</summary>
    public async Task<bool> RevoquerAsync(IReadOnlyList<PorteeRevoquee> portees, CancellationToken ct)
    {
        await _Revocations.RevoquerAsync(portees, ct);
        logger.LogWarning("Audit : {Nombre} portée(s) passkey révoquée(s) par le cœur", portees.Count);
        return true;
    }

    /// <summary>
    ///     Tunnel open: after a disconnection longer than the offline window (setting), every scope seen before is revoked, as a
    ///     revocation from the core may have been lost; it has to be signed again.
    /// </summary>
    public async Task LienOuvertAsync(CancellationToken ct)
    {
        var minutes = settings.GetInteger(ZoneSettings.PasskeyOfflineMinutes) is >= 5 and <= 10080 and var m ? m : 60;
        if (await _Revocations.LienOuvertAsync(TimeSpan.FromMinutes(minutes), ct) is > 0 and var nombre)
            logger.LogWarning("Audit : coupure du tunnel de plus de {Minutes} min, {Nombre} portée(s) passkey à signer de nouveau", minutes, nombre);
        // Contact noted while the link is up, five times per offline window: an abrupt stop (OOM, power cut) after a long open link is not
        // mistaken for a long disconnection.
        var periode = TimeSpan.FromMinutes(minutes) / 5;
        lock (_VerrouBattement)
        {
            _Battement?.Dispose();
            _Battement = temps.CreateTimer(_ => Battre(), null, periode, periode);
        }
    }

    /// <summary>Tunnel closed: heartbeat stopped, last contact with the core noted (offline window).</summary>
    public Task LienFermeAsync(CancellationToken ct)
    {
        ArreterBattement();
        return _Revocations.ContactAsync(ct);
    }

    private void Battre()
    {
        DernierBattement = BattreAsync();

        async Task BattreAsync()
        {
            try
            {
                await _Revocations.ContactAsync(CancellationToken.None);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException)
            {
                logger.LogWarning(ex, "Contact avec le cœur non noté (portées passkey)");
            }
        }
    }

    private void ArreterBattement()
    {
        lock (_VerrouBattement)
        {
            _Battement?.Dispose();
            _Battement = null;
        }
    }

    /// <inheritdoc />
    public async Task<RefusArmement?> VerifierAsync(Ordre ordre, ProxmoxWrite? ecriture, CancellationToken ct) =>
        await JugerAsync(ordre, ecriture, null, null, ct);

    /// <inheritdoc />
    public async Task<RefusArmement?> CommandeLibreAsync(Ordre ordre, string empreinte, string? invite, CancellationToken ct) =>
        await JugerAsync(ordre, null, empreinte, invite, ct);

    /// <summary>
    ///     Guard of a core key announcement (rotation): setting off, the old key is enough (as before); on, the announcement must carry the
    ///     proof of a trusted ADMIN passkey bound to the new key (identifier and public key), otherwise it is refused.
    /// </summary>
    public async Task<bool> RotationSigneeAsync(AnnonceCle annonce, CancellationToken ct)
    {
        if (!settings.GetBoolean(ZoneSettings.ProductionPasskey))
            return true;
        if (annonce.Preuve is not { } contrat)
            return Non("annonce sans passkey d'admin");
        var preuve = PreuvePortee.De(contrat);
        if (!preuve.Portee.Octets().AsSpan().SequenceEqual(PorteePasskey.Rotation(annonce.Kid, annonce.ClePublique).Octets()))
            return Non("passkey signée pour une autre clé");
        return await PreuvesPasskey.VerifierAsync(preuve, confiance, verificateur, p => p.Admin, ct) is not null || Non("passkey d'admin refusée");

        bool Non(string raison)
        {
            logger.LogWarning("Audit : annonce de la clé du cœur {Kid} refusée : {Raison}", annonce.Kid, raison);
            return false;
        }
    }

    private async Task<RefusArmement?> JugerAsync(Ordre ordre, ProxmoxWrite? ecriture, string? empreinte, string? invite, CancellationToken ct)
    {
        if (ordre.Datacenter is not { } datacenter || !datacenters.Contains(datacenter))
            return new RefusArmement(CodesVeto.DatacenterInconnu, ordre.Datacenter ?? "");
        var sansPreuve = empreinte is null ? CodesVeto.NonArme : CodesVeto.CommandeNonSignee;
        // The word of the core never stands for a signature here.
        if (!settings.GetBoolean(ZoneSettings.ProductionPasskey) || ordre.Preuve is null || ordre.Armement is not null)
            return new RefusArmement(sansPreuve, datacenter);
        var refus = await RefusAsync(ordre, PreuvePortee.De(ordre.Preuve), ecriture, empreinte, invite, ct);
        if (refus is not null)
            logger.LogInformation("Preuve passkey de l'ordre {Id} refusée : {Code}", ordre.Id, refus);
        return refus is null ? null : new RefusArmement(refus, datacenter);
    }

    private async Task<string?> RefusAsync(Ordre ordre, PreuvePortee preuve, ProxmoxWrite? ecriture, string? empreinte, string? invite,
        CancellationToken ct)
    {
        var portee = preuve.Portee;
        if (portee.Connecteur != connecteur || portee.Datacenter != ordre.Datacenter || portee.Oid != ordre.Emetteur.Oid || !portee.EstBienFormee()
            || temps.GetUtcNow() >= portee.Fin)
            return CodesPasskey.PorteeRefusee;
        if (PreuvesPasskey.Defi(preuve) is not { } defi)
            return CodesPasskey.SignatureRefusee;
        // Revoked by the core, or seen before a long disconnection: refused, whatever its kind.
        var id = CleCompteur.De(portee);
        if (await _Revocations.RevoqueeAsync(id, ct))
            return CodesPasskey.PorteeRevoquee;

        if (portee.Job is null)
        {
            var cle = "preuve:" + defi;
            if (!_Portees.Connue(cle) && await PremiereFoisAsync(cle, preuve, ct) is { } refus)
                return refus;
            return empreinte is null ? _Portees.ConsommerSous(cle, ordre, ecriture) : _Portees.ConsommerCommandeSous(cle, ordre, empreinte, invite);
        }

        // API token scope: checked again at each write, each operation counted under the signed number. Scope of a scheduled
        // job: only for an order of a launched job, checked again likewise, each run (job number) counted under the signed number, never
        // after the signed end (execution window). Never a free-form command.
        var jeton = portee.Job.StartsWith(PrefixeJeton, StringComparison.Ordinal);
        if (empreinte is not null || (!jeton && string.IsNullOrEmpty(ordre.Emetteur.Job)))
            return CodesVeto.NonArme;
        if (await PreuvesPasskey.VerifierAsync(preuve, confiance, verificateur, p => p.Oid == portee.Oid, ct) is null)
            return CodesPasskey.SignatureRefusee;
        if (!(portee with { Job = null }).Couvre(ordre, ecriture, temps.GetUtcNow()))
            return CodesVeto.NonArme;
        if (await CompteePerdueAsync(id, id, ct))
            return CodesPasskey.PorteeDepassee;
        var plafond = OrdresParOperation(settings);
        var pris = jeton
            ? await _Jetons.PrendreAsync(portee, ordre.Emetteur.NumeroOperation, ordre.Id, plafond, ct)
            : await _Lancements.PrendreAsync(portee, ordre.Emetteur.Job, ordre.Id, plafond, ct);
        if (!pris)
            return CodesPasskey.PorteeDepassee;
        // Seen only once counted: an order arriving at the same time never finds it seen without a count.
        await _Revocations.VueAsync(id, portee.Fin, ct);
        return null;
    }

    /// <summary>Cap of orders per operation (setting), 200 when out of bounds.</summary>
    internal static int OrdresParOperation(IConnecteurSettings settings) =>
        settings.GetInteger(ZoneSettings.PasskeyOrdersPerOperation) is >= 1 and <= 10000 and var n ? (int)n : 200;

    /// <summary>
    ///     Scope <paramref name="id" /> already accepted, but whose count (<paramref name="cle" />) is gone: the file of the counts was lost, its
    ///     number would start again from zero; to be signed again.
    /// </summary>
    private async Task<bool> CompteePerdueAsync(string id, string cle, CancellationToken ct) =>
        await _Revocations.DejaVueAsync(id, ct) && !await compteur.ConnueAsync(cle, ct);

    /// <summary>
    ///     First sight of a signed scope in this startup: signature verified, then marked as seen on the connector counter (file); already
    ///     seen (previous startup): refused, its number never starts again from zero.
    /// </summary>
    private async Task<string?> PremiereFoisAsync(string cle, PreuvePortee preuve, CancellationToken ct)
    {
        await _Verrou.WaitAsync(ct);
        try
        {
            if (_Portees.Connue(cle))
                return null;
            if (await PreuvesPasskey.VerifierAsync(preuve, confiance, verificateur, p => p.Oid == preuve.Portee.Oid, ct) is null)
                return CodesPasskey.SignatureRefusee;
            var id = CleCompteur.De(preuve.Portee);
            if (await CompteePerdueAsync(id, "vue:" + cle, ct) || !await compteur.PrendreAsync("vue:" + cle, 1, preuve.Portee.Fin, ct))
                return CodesPasskey.PorteeDepassee;
            await _Revocations.VueAsync(id, preuve.Portee.Fin, ct);
            _Portees.EnregistrerSous(cle, preuve.Portee);
            logger.LogInformation("Portée signée par {Oid} sur {Datacenter} acceptée : {Gestes}, {Nombre} au plus, jusqu'à {Fin:O}", preuve.Portee.Oid,
                preuve.Portee.Datacenter, string.Join(',', preuve.Portee.Gestes), preuve.Portee.NombreMax, preuve.Portee.Fin);
            return null;
        }
        finally
        {
            _Verrou.Release();
        }
    }
}
