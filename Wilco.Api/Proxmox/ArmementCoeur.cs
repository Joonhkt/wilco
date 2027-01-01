using System.Collections.Concurrent;
using System.Globalization;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Services;
using Wilco.Connecteur.Proxmox;
using Entities.Settings;
using Wilco.Connecteur.Zone;
using Wilco.Connecteur.Zone.Passkeys;
using Wilco.Contrats;

namespace Wilco.Api.Proxmox;

/// <summary>
///     Arming scopes of the all-in-one, up to passkeys: the core's arming (4-digit code, jobs, approvals of API
///     tokens) seen by the connector's veto. A scope ties a person to a datacenter for the duration of an order; an order without a scope, from
///     another person or for another datacenter is refused.
/// </summary>
internal sealed class ArmementCoeur(
    IArmingService arming,
    ITokenArmingGrants tokenGrants,
    IDatacenterRepository datacenters,
    IPbsServerRepository pbsServers,
    IAuditService? audit,
    RegistrePortees? portees = null,
    ISettingsService? settings = null,
    IPasskeyTokenScopes? tokenScopes = null) : IArmementZone
{
    private readonly ConcurrentDictionary<string, Portee> _Portees = new(StringComparer.Ordinal);

    /// <summary>
    ///     Order of an action launched without a job, under an arming by passkey: it takes the number of the signed action it is a call of, reserved
    ///     before it leaves (<see cref="DirectNumbers" />). Unchanged otherwise, or without such a signature: the veto then refuses it.
    ///     <paramref name="demande" />: action that an arming question is for; without it, the question is refused.
    ///     <paramref name="surParole" />: for a connector that takes the word of the core, which asks for a number too; the first action that fits.
    /// </summary>
    public async Task<Ordre> NumeroterAsync(AppUser user, DatacenterRecord datacenter, Ordre ordre, OperationCode? demande, CancellationToken ct, bool surParole = false)
    {
        var passkey = PasskeyExigee(datacenter);
        if (ordre.Emetteur.NumeroOperation is not null || OperationScope.Direct is not { } direct || audit is null || portees is null
            || !(passkey || surParole))
            return ordre;
        var ecriture = EcritureDe(ordre);
        var gestes = !passkey
            ? JugeGestes.GestesDe(ordre, ecriture)
            : user.TokenId is { } token
            ? tokenScopes is null ? [] : await tokenScopes.GesturesAsync(token, ordre, ecriture, ct)
            : portees.GestesDe(ordre, ecriture);
        // Nothing leaves with the question, so nothing tells what it is for: only the action asked counts, never another one that was signed.
        if (passkey && ordre.Corps is Geste { Nom: GestesVeto.Armement })
            gestes = [.. gestes.Where(g => g == demande?.ToString())];
        if (gestes.Count == 0)
            return ordre;
        var numero = await direct.GetAsync(datacenter.Number, gestes, g => audit.ReserveNumberAsync(new OperationCode(int.Parse(g[..2], CultureInfo.InvariantCulture),
            int.Parse(g[2..], CultureInfo.InvariantCulture)), datacenter, ct));
        return ordre with { Emetteur = ordre.Emetteur with { NumeroOperation = numero } };
    }

    /// <summary>Write that the connector will judge for this order; null outside the Proxmox API and for a stream.</summary>
    internal static ProxmoxWrite? EcritureDe(Ordre ordre) =>
        ordre.Corps switch
        {
            Ecriture e => new ProxmoxWrite(new HttpMethod(e.Methode), e.Chemin, e.Formulaire.Select(c => new KeyValuePair<string, string?>(c.Nom, c.Valeur)))
            {
                // Only the connector knows which guests the operation created.
                Origine = OrigineInvite.NonJugee
            },
            // Translated by the connector: here, only its VM counts.
            Geste geste when CatalogueVm.EstGesteVm(geste) && CatalogueVm.Cible(geste) is var (noeud, vmId) => new ProxmoxWrite(HttpMethod.Post, $"nodes/{noeud}/qemu/{vmId}", null),
            _ => null
        };

    /// <summary>Opens the scope of an order (single-use number); release it at the end of the order.</summary>
    public PorteeOuverte Ouvrir(AppUser user, DatacenterRecord datacenter)
    {
        var id = NumeroOrdre.Nouveau();
        _Portees[id] = new Portee(user, datacenter);
        return new PorteeOuverte(id, () => _Portees.TryRemove(id, out _));
    }

    /// <summary>
    ///     Arming veto of a modification: the protection is re-read (the datacenter or the PBS server may have gone from test to production
    ///     since the creation of the client, during a long job); deleted in the meantime, it is treated as a production datacenter, which
    ///     nobody has armed anymore. A call by API token also passes under a current approval of that token which covers the write (arming
    ///     request validated by a link); never an SSH command (<paramref name="ecriture" /> missing).
    /// </summary>
    public async Task<RefusArmement?> VerifierAsync(Ordre ordre, ProxmoxWrite? ecriture, CancellationToken ct) => Noter(ordre, await JugerAsync(ordre, ecriture, ct));

    private async Task<RefusArmement?> JugerAsync(Ordre ordre, ProxmoxWrite? ecriture, CancellationToken ct)
    {
        if (ordre.Portee is null || !_Portees.TryGetValue(ordre.Portee, out var portee)
            || !string.Equals(portee.User.Id, ordre.Emetteur.Oid, StringComparison.Ordinal)
            || !string.Equals(portee.Datacenter.Id, ordre.Datacenter, StringComparison.Ordinal))
            return new RefusArmement(CodesVeto.PorteeInvalide, ordre.Datacenter ?? "");

        var (user, datacenter) = (portee.User, portee.Datacenter);
        var current = await ActuelAsync(datacenter, ct);
        if (PasskeyExigee(current) && user.TokenId is { } tokenId && tokenScopes is not null)
            return await JetonAsync(user, tokenId, ordre, ecriture, current, ct);
        if (PasskeyExigee(current))
            return Passkey(ordre, ecriture, current);
        if (!arming.IsArmed(user.ArmingId, current) && (ecriture is null || !await tokenGrants.AllowsAsync(user, current, ecriture, ct)))
            return new RefusArmement(CodesVeto.NonArme, current.Name);
        // Passed thanks to a job's authorization alone (the person's arming expired): traced with the job number.
        if (audit is not null && arming.ArmedByJobOnly(user.ArmingId, current) is { } jobId)
        {
            var number = OperationScope.Current ?? jobId;
            await audit.LogAsync(user, AuditActions.RunTool, AuditEntityTypes.Job, jobId, new AuditContext
            {
                EntityName = current.Name, Datacenter = current, OperationNumber = OperationScope.Current,
                Detail = AuditDetail.Of(nameof(Messages.AuditText_Job_ArmedWrite), ecriture is null ? "SSH" : $"{ecriture.Method} {ecriture.Path}", number)
            });
        }

        return null;
    }

    /// <summary>The datacenter as it is now; deleted since, a production that nobody armed.</summary>
    public async Task<DatacenterRecord> ActuelAsync(DatacenterRecord datacenter, CancellationToken ct)
    {
        var repository = datacenter.Kind == EndpointKind.Pbs ? (IEndpointRepository)pbsServers : datacenters;
        return await repository.GetAsync(datacenter.Id, ct) ?? datacenter with { Protection = DatacenterProtection.Production };
    }

    private RefusArmement? Noter(Ordre ordre, RefusArmement? refus)
    {
        if (refus is null && ordre.Portee is { } id && _Portees.TryGetValue(id, out var portee))
            portee.Permise = true;
        return refus;
    }

    /// <summary>True if this order passed thanks to an arming, a signature or an approval, or if the person is armed anyway; never for a mere exemption.</summary>
    public bool EstCouvert(AppUser user, DatacenterRecord datacenter, Ordre ordre) =>
        ordre.Portee is { } id && _Portees.TryGetValue(id, out var portee) && portee.Permise
        || ordre.Corps is not OuvrirFlux && arming.IsArmed(user.ArmingId, datacenter);

    /// <inheritdoc />
    public DateTimeOffset? FinDe(Ordre ordre) => portees?.FinDe(ordre);

    /// <summary>
    ///     Production under "Production arming by passkey": only a signed scope covers the order and the account,
    ///     including in a launched, scheduled or resumed job, or under the approval of a token or an MCP tool (17, 71, 74);
    ///     the 4-digit code, a job's guard and a token's approval are no longer enough there.
    /// </summary>
    private RefusArmement? Passkey(Ordre ordre, ProxmoxWrite? ecriture, DatacenterRecord current) =>
        portees!.Consommer(ordre, ecriture) is { } refus ? new RefusArmement(refus, current.Name) : null;

    /// <summary>
    ///     Write of an API token on a production under passkey: only the scope signed when the token was created covers it, rechecked by
    ///     the connector (action within its families, targets, before its end, passkey still active); neither the code, nor a job, nor a token's
    ///     approval, nor a scope signed on screen by the person is enough there. A refusal is audited, nothing is written.
    /// </summary>
    private async Task<RefusArmement?> JetonAsync(AppUser user, long tokenId, Ordre ordre, ProxmoxWrite? ecriture, DatacenterRecord current,
        CancellationToken ct)
    {
        if (await tokenScopes!.VerifyAsync(tokenId, current.Id, ordre, ecriture, ct) is not { } refus)
            return null;
        if (audit is not null)
            await audit.LogAsync(user, AuditActions.Arm, AuditEntityTypes.Security, current.Id, new AuditContext
            {
                EntityName = current.Name, Datacenter = current, OperationNumber = ordre.Emetteur.NumeroOperation, Success = false,
                Detail = AuditDetail.Of(nameof(Messages.AuditText_Passkey_TokenRefused), tokenId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ecriture is not null ? $"{ecriture.Method} {ecriture.Path}" : ordre.Corps is OuvrirFlux flux ? flux.Cible.Split('?')[0] : "SSH", refus)
            });
        return new RefusArmement(refus, current.Name);
    }

    /// <summary>
    ///     Free-form command in a VM: only a scope signed by passkey that carries its hash covers it (every free-form
    ///     command is signed by passkey), on any datacenter; the 4-digit code, a job or a token's approval are not enough there.
    /// </summary>
    public async Task<RefusArmement?> CommandeLibreAsync(Ordre ordre, string empreinte, string? invite, CancellationToken ct)
    {
        if (ordre.Portee is null || !_Portees.TryGetValue(ordre.Portee, out var portee)
            || !string.Equals(portee.User.Id, ordre.Emetteur.Oid, StringComparison.Ordinal)
            || !string.Equals(portee.Datacenter.Id, ordre.Datacenter, StringComparison.Ordinal))
            return new RefusArmement(CodesVeto.PorteeInvalide, ordre.Datacenter ?? "");
        var current = await datacenters.GetAsync(portee.Datacenter.Id, ct) ?? portee.Datacenter;
        var refus = portees is null ? CodesVeto.CommandeNonSignee : portees.ConsommerCommande(ordre, empreinte, invite);
        return Noter(ordre, refus is null ? null : new RefusArmement(refus, current.Name));
    }

    /// <summary>Refuses an order while the audit cannot be written (<see cref="IAuditService.EnsureWritableAsync" />); nothing without an audit (tests).</summary>
    public Task ExigerAuditAsync(CancellationToken ct) => audit?.EnsureWritableAsync(ct) ?? Task.CompletedTask;

    /// <summary>True if the write comes from an API key revoked since: nothing leaves anymore, whatever the arming, the job or the exemption.</summary>
    public Task<bool> CleRevoqueeAsync(AppUser user, CancellationToken ct) => tokenGrants.RevokedAsync(user, ct);

    /// <summary>True if the person's arming in the core allows a write now (what a remote connector does not see).</summary>
    public bool EstArme(AppUser user, DatacenterRecord datacenter) => arming.IsArmed(user.ArmingId, datacenter);

    /// <summary>Drops the scopes this person signed on this datacenter.</summary>
    public void Oublier(AppUser user, DatacenterRecord datacenter) => portees?.Annuler(user.Id, datacenter.Id);

    /// <summary>True if this datacenter is armed by passkey: production, setting active, scope registry present.</summary>
    public bool PasskeyExigee(DatacenterRecord datacenter) =>
        portees is not null && settings is not null && datacenter.Protection == DatacenterProtection.Production
        && settings.GetBoolean(ZoneSettings.ProductionPasskey);

    private sealed record Portee(AppUser User, DatacenterRecord Datacenter)
    {
        /// <summary>An arming, a signature or an approval let its order pass.</summary>
        public bool Permise { get; set; }
    }
}

/// <summary>Scope opened for the duration of an order: its identifier, removed on release.</summary>
internal sealed class PorteeOuverte(string id, Action fermer) : IDisposable
{
    public string Id { get; } = id;

    public void Dispose() => fermer();
}
