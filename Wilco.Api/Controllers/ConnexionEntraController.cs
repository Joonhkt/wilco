using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Portail.Annuaire;
using Wilco.Api.Services;
using Wilco.Api.Services.Connexion;

namespace Wilco.Api.Controllers;

/// <summary>
///     The team's "Connect to Entra ID" (Integrations): state of the steps, operator sign-in by device code, then the
///     application created by wilco. Writes to Microsoft (not Proxmox: no veto), but armed on a datacenter and audited, success
///     as well as failure; neither the secret nor a token leaves the API.
/// </summary>
[ApiController]
[Route("api/connexion/entra")]
[EnableRateLimiting("strict")]
[Authorize(Roles = UserRoles.ManageSettings)]
[Function(Capabilities.SettingsManage)]
public sealed class ConnexionEntraController(
    IEntraAppProvisioner entra,
    IEntraAppDisconnect disconnect,
    IDatacenterRepository datacenters,
    IArmingService arming,
    IAuditService audit,
    ICurrentUserAccessor users) : ControllerBase
{
    private const string Entite = "connexion-entra";
    private const string Nom = "Connexion à Entra ID";

    /// <summary>State of the steps (read again by the window every 2 s: that is where the operator's sign-in is observed).</summary>
    [HttpGet]
    [NotByToken]
    [EnableRateLimiting("standard")]
    [ProducesResponseType(typeof(ApiResponse<EntraAppStateDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<EntraAppStateDto>>> GetAsync(CancellationToken ct) =>
        Ok(ApiResponse<EntraAppStateDto>.Ok(await entra.StateAsync(ct)));

    /// <summary>Operator sign-in by device code: returns the code to enter at Microsoft.</summary>
    [HttpPost("signin")]
    [NotByToken]
    [ProducesResponseType(typeof(ApiResponse<EntraAppStateDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<EntraAppStateDto>>> SignInAsync(CancellationToken ct)
    {
        await ExigerArmementAsync(ct);
        try
        {
            var etat = await entra.StartSignInAsync(ct);
            await audit.LogAsync(users.Current, AuditActions.IntegrationTest, AuditEntityTypes.Integration, Entite,
                new AuditContext { EntityName = Nom, Detail = AuditDetail.Of(nameof(Messages.AuditText_EntraAppSignIn)) });
            return Ok(ApiResponse<EntraAppStateDto>.Ok(etat));
        }
        catch (ApiException ex)
        {
            await audit.LogAsync(users.Current, AuditActions.IntegrationTest, AuditEntityTypes.Integration, Entite,
                new AuditContext { EntityName = Nom, Success = false, Details = ex.Message });
            throw;
        }
    }

    /// <summary>
    ///     Does (or resumes) the remaining steps; each one first checks what exists. <paramref name="choice" />: answer to "This
    ///     Entra application is already used by …" ("share": add our address; "replace": remove those of the other installation,
    ///     <paramref name="confirm" /> = its address typed again).
    /// </summary>
    [HttpPost("run")]
    [NotByToken]
    [ProducesResponseType(typeof(ApiResponse<EntraAppStateDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<EntraAppStateDto>>> RunAsync([FromQuery] bool again, [FromQuery] string? choice, [FromQuery] string? confirm,
        CancellationToken ct)
    {
        await ExigerArmementAsync(ct);
        ChoixPartageEntra? choix = choice switch
        {
            null or "" => null,
            "share" => new ChoixPartageEntra(ReponsePartageEntra.Partager),
            "replace" => new ChoixPartageEntra(ReponsePartageEntra.Remplacer, confirm),
            _ => throw ApiException.Validation(Messages.Error_EntraApp_ReplaceConfirm),
        };
        EntraAppStateDto etat;
        try
        {
            etat = await entra.RunAsync(users.Current, again, choix, ct);
        }
        catch (ApiException ex)
        {
            await audit.LogAsync(users.Current, AuditActions.Create, AuditEntityTypes.Integration, Entite,
                new AuditContext { EntityName = Nom, Success = false, Details = ex.Message });
            throw;
        }

        var erreur = etat.Steps.FirstOrDefault(s => s.Status == nameof(StatutEtape.Erreur));
        await audit.LogAsync(users.Current, AuditActions.Create, AuditEntityTypes.Integration, Entite, new AuditContext
        {
            EntityName = Nom, Success = erreur is null,
            Details = string.Join(", ", etat.Steps.Select(s => $"{s.Step} {s.Status}")) + (erreur?.Reason is { } raison ? Words.Semicolon + raison : ""),
        });
        if (choix is { Reponse: ReponsePartageEntra.Partager })
            await audit.LogAsync(users.Current, AuditActions.SignInMethod, AuditEntityTypes.Integration, Entite, new AuditContext
            {
                EntityName = Nom, Detail = AuditDetail.Of(nameof(Messages.AuditText_EntraAppShared), ObjectList.Block(etat.OtherInstallations)),
            });
        // "Replace": the other installation's addresses removed, audited separately (it can no longer sign in).
        if (etat.RemovedInstallations.Count > 0)
            await audit.LogAsync(users.Current, AuditActions.SignInMethod, AuditEntityTypes.Integration, Entite, new AuditContext
            {
                EntityName = Nom, Detail = AuditDetail.Of(nameof(Messages.AuditText_EntraAppReplaced), ObjectList.Block(etat.RemovedInstallations)),
            });
        return Ok(ApiResponse<EntraAppStateDto>.Ok(etat));
    }

    /// <summary>
    ///     Installation label (optional; empty: the shared application): saved, the application has to be redone at the
    ///     next "Retry". Armed and audited like the other actions of the connection.
    /// </summary>
    [HttpPut("tag")]
    [NotByToken]
    [ProducesResponseType(typeof(ApiResponse<EntraAppStateDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<EntraAppStateDto>>> SetTagAsync([FromBody] EntraAppTagRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        await ExigerArmementAsync(ct);
        try
        {
            var etat = await entra.SetTagAsync(request.Tag, ct);
            await audit.LogAsync(users.Current, AuditActions.SignInMethod, AuditEntityTypes.Integration, Entite, new AuditContext
            {
                EntityName = Nom, Detail = AuditDetail.Of(nameof(Messages.AuditText_EntraAppTag), etat.InstallationTag ?? "—"),
            });
            return Ok(ApiResponse<EntraAppStateDto>.Ok(etat));
        }
        catch (ApiException ex)
        {
            await audit.LogAsync(users.Current, AuditActions.SignInMethod, AuditEntityTypes.Integration, Entite,
                new AuditContext { EntityName = Nom, Success = false, Details = ex.Message });
            throw;
        }
    }

    /// <summary>
    ///     "Disconnect": wilco forgets the connection (provider and secret removed, the application stays in Azure); <paramref name="people" />:
    ///     the accounts that came through it are removed too. Armed, audited on success and on refusal.
    /// </summary>
    [HttpPost("disconnect")]
    [NotByToken]
    [ProducesResponseType(typeof(ApiResponse<EntraAppDisconnectDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<EntraAppDisconnectDto>>> DisconnectAsync([FromQuery] bool people, CancellationToken ct)
    {
        await ExigerArmementAsync(ct);
        try
        {
            var resultat = await disconnect.DisconnectAsync(users.Current, people, ct);
            await audit.LogAsync(users.Current, AuditActions.SignInMethod, AuditEntityTypes.Integration, Entite, new AuditContext
            {
                EntityName = Nom,
                Detail = people
                    ? AuditDetail.Of(nameof(Messages.AuditText_EntraAppDisconnectedPeople), resultat.Removed, resultat.Pending)
                    : AuditDetail.Of(nameof(Messages.AuditText_EntraAppDisconnected)),
            });
            return Ok(ApiResponse<EntraAppDisconnectDto>.Ok(resultat));
        }
        catch (ApiException ex)
        {
            await audit.LogAsync(users.Current, AuditActions.SignInMethod, AuditEntityTypes.Integration, Entite,
                new AuditContext { EntityName = Nom, Success = false, Details = ex.Message });
            throw;
        }
    }

    /// <summary>Write outside Proxmox, but armed like the others: the operator must be armed on production.</summary>
    private async Task ExigerArmementAsync(CancellationToken ct)
    {
        if (!await arming.IsArmedOnProductionAsync(datacenters, users.Current.ArmingId, ct))
        {
            await audit.LogAsync(users.Current, AuditActions.Create, AuditEntityTypes.Integration, Entite,
                new AuditContext { EntityName = Nom, Success = false, Detail = AuditDetail.Of(nameof(Messages.AuditText_EntraAppUnarmed)) });
            throw ApiException.Locked(Messages.Error_EntraApp_Unarmed, Nom);
        }
    }
}
