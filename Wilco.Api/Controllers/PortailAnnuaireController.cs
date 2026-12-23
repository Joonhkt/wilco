using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Portail;
using Wilco.Api.Portail.Annuaire;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     Directory of the portal clients (Entra External ID), created by wilco: state of the steps, operator sign-in by device
///     code, start or resume of the steps, secret renewal. Writes to Azure (not Proxmox: no veto), but armed
///     on a datacenter and audited; the secret is never sent back (<see cref="ClientDirectoryStateDto.HasClientSecret" />).
/// </summary>
[ApiController]
[Route("api/portail/annuaire")]
[EnableRateLimiting("strict")]
[Authorize(Roles = UserRoles.ManageSettings)]
[Function(Capabilities.SettingsManage)]
public sealed class PortailAnnuaireController(
    IClientDirectoryProvisioner annuaire,
    IDatacenterRepository datacenters,
    IArmingService arming,
    IAuditService audit,
    ICurrentUserAccessor users,
    EtatLienPortail? lien = null,
    IClientPortalAccounts? comptes = null) : ControllerBase
{
    private const string Entite = "portail-annuaire";
    private const string Nom = "Annuaire des clients";

    [HttpGet]
    [NotByToken]
    [EnableRateLimiting("standard")]
    [ProducesResponseType(typeof(ApiResponse<ClientDirectoryStateDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClientDirectoryStateDto>>> GetAsync(CancellationToken ct) =>
        Ok(ApiResponse<ClientDirectoryStateDto>.Ok(AvecPortail(await annuaire.StateAsync(ct))));

    /// <summary>Active subscriptions of the account signed in to Azure: the screen has you choose the one that holds the directory if there
    /// are several.</summary>
    [HttpGet("subscriptions")]
    [NotByToken]
    [EnableRateLimiting("standard")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<ClientDirectorySubscriptionDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<ClientDirectorySubscriptionDto>>>> SubscriptionsAsync(CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<ClientDirectorySubscriptionDto>>.Ok(await annuaire.SubscriptionsAsync(ct)));

    /// <summary>State of the link to the portal (the card says "Real sign-in active" or "pending").</summary>
    private ClientDirectoryStateDto AvecPortail(ClientDirectoryStateDto etat)
    {
        if (lien?.Lire() is not { } l)
            return etat;
        return etat with { PortalConfigured = l.Configure, PortalConnected = l.Connecte, PortalLastExchange = l.DernierEchange, PortalSince = l.Depuis };
    }

    /// <summary>Operator sign-in by device code (Azure, then the new tenant): returns the code to enter at Microsoft.</summary>
    [HttpPost("signin")]
    [NotByToken]
    [ProducesResponseType(typeof(ApiResponse<ClientDirectoryStateDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClientDirectoryStateDto>>> SignInAsync(CancellationToken ct)
    {
        await ExigerArmementAsync(ct);
        var etat = await annuaire.StartSignInAsync(ct);
        await audit.LogAsync(users.Current, AuditActions.IntegrationTest, AuditEntityTypes.Integration, Entite,
            new AuditContext { EntityName = Nom, Details = etat.SignIn?.Tenant == true ? "connexion au locataire (code d'appareil)" : "connexion à Azure (code d'appareil)" });
        return Ok(ApiResponse<ClientDirectoryStateDto>.Ok(AvecPortail(etat)));
    }

    /// <summary>Does (or resumes) the remaining steps; each one first checks what exists.</summary>
    [HttpPost("run")]
    [NotByToken]
    [ProducesResponseType(typeof(ApiResponse<ClientDirectoryStateDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClientDirectoryStateDto>>> RunAsync(CancellationToken ct)
    {
        await ExigerArmementAsync(ct);
        var etat = await annuaire.RunAsync(ct);
        // Directory ready and operator signed in: "client-<nom>" groups of the clients created, renamed or removed (each one audited).
        if (etat.Ready && comptes is not null)
            await comptes.SyncAsync(users.Current, ct);
        var erreur = etat.Steps.FirstOrDefault(s => s.Status == nameof(StatutEtape.Erreur));
        await audit.LogAsync(users.Current, AuditActions.Create, AuditEntityTypes.Integration, Entite, new AuditContext
        {
            EntityName = Nom, Success = erreur is null,
            Details = string.Join(", ", etat.Steps.Select(s => $"{s.Step} {s.Status}")) + (erreur?.Reason is { } raison ? Words.Semicolon + raison : ""),
        });
        return Ok(ApiResponse<ClientDirectoryStateDto>.Ok(AvecPortail(etat)));
    }

    /// <summary>New application secret in the vault, the old one removed; the portal receives the new one at the next push.</summary>
    [HttpPost("secret/rotate")]
    [NotByToken]
    [ProducesResponseType(typeof(ApiResponse<ClientDirectoryStateDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClientDirectoryStateDto>>> RotateSecretAsync(CancellationToken ct)
    {
        await ExigerArmementAsync(ct);
        ClientDirectoryStateDto etat;
        try
        {
            etat = await annuaire.RotateSecretAsync(ct);
        }
        catch (ApiException ex)
        {
            await audit.LogAsync(users.Current, AuditActions.Update, AuditEntityTypes.Integration, Entite,
                new AuditContext { EntityName = Nom, Success = false, Details = ex.Message });
            throw;
        }

        if (etat.Ready && comptes is not null)
            await comptes.SyncAsync(users.Current, ct);
        var erreur = etat.Steps.FirstOrDefault(s => s.Step == nameof(EtapeAnnuaire.Secret) && s.Status == nameof(StatutEtape.Erreur));
        await audit.LogAsync(users.Current, AuditActions.Update, AuditEntityTypes.Integration, Entite,
            new AuditContext { EntityName = Nom, Success = erreur is null, Details = erreur?.Reason ?? "secret renouvelé (jamais le secret)" });
        return Ok(ApiResponse<ClientDirectoryStateDto>.Ok(AvecPortail(etat)));
    }

    /// <summary>Write outside Proxmox, but armed like the others: the operator must be armed on production.</summary>
    private async Task ExigerArmementAsync(CancellationToken ct)
    {
        if (!await arming.IsArmedOnProductionAsync(datacenters, users.Current.ArmingId, ct))
            throw ApiException.Locked(Messages.Error_PortailAnnuaire_Unarmed, Nom);
    }
}
