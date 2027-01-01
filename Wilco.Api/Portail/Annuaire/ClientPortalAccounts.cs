using System.Globalization;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Portail.Annuaire;

/// <summary>
///     Portal account of a client (one local account per client, member of a client-nomduclient group, not one account per
///     person): one "client-&lt;nom&gt;" security group per client in the client directory, held by wilco
///     (created, renamed, deleted with the page), and a local account of the client (one-time code by e-mail) which is its member.
///     Only the object identifier of the group opens the client in the portal. Removing or replacing the account recreates the group: the pushed
///     link changes, the open sessions of the old account are refused at their next request.
/// </summary>
public interface IClientPortalAccounts
{
    Task<ClientPortalAccountDto> GetAsync(string code, CancellationToken ct);

    /// <summary>Creates (or reuses) the account of this address and puts it in the client's group; another address replaces the old account.</summary>
    Task<ClientPortalAccountDto> SetAsync(string code, ClientPortalAccountRequest request, AppUser user, CancellationToken ct);

    /// <summary>Takes the account out of the group (deleted if it is in no other group) and recreates the group empty.</summary>
    Task<ClientPortalAccountDto> RemoveAsync(string code, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Pass over the groups of all clients (create, rename, remove) when the operator is signed in to the ready directory; does not throw
    ///     on a refusal from Graph (noted in the audit, the rest goes on). Returns the number of actions done.
    /// </summary>
    Task<int> SyncAsync(AppUser user, CancellationToken ct);
}

internal sealed class ClientPortalAccounts(
    IDbContextFactory<WilcoDbContext> contexts,
    IClientDirectoryGraph graph,
    IClientDirectoryProvisioner directory,
    IAuditService audit,
    TimeProvider time,
    ILogger<ClientPortalAccounts> logger,
    IRightsService rights) : IClientPortalAccounts, IDisposable
{
    private readonly SemaphoreSlim _Verrou = new(1, 1);

    public void Dispose() => _Verrou.Dispose();

    public async Task<ClientPortalAccountDto> GetAsync(string code, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var client = await db.Clients.AsNoTracking().FirstOrDefaultAsync(c => c.Code == code, ct) ?? throw ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.Clients_Error_NotFound, code));
        var row = await db.ClientDirectoryAccounts.AsNoTracking().FirstOrDefaultAsync(r => r.ClientCode == client.Code, ct);
        return await DtoAsync(row, ct);
    }

    public async Task<ClientPortalAccountDto> SetAsync(string code, ClientPortalAccountRequest request, AppUser user, CancellationToken ct)
    {
        var email = ClientPortalAccountRules.NormalizeEmail(request.Email) ?? throw ApiException.Validation(Messages.Error_ClientAccount_Email);
        if (!Enum.IsDefined(request.Role))
            throw ApiException.Validation(Messages.Error_ClientAccount_Role);
        await _Verrou.WaitAsync(ct);
        try
        {
            await using var db = await contexts.CreateDbContextAsync(ct);
            var client = await db.Clients.AsNoTracking().FirstOrDefaultAsync(c => c.Code == code, ct) ?? throw ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.Clients_Error_NotFound, code));
            if (client.DestroyedAt is not null)
                throw ApiException.InvalidState(Messages.Error_ClientAccount_Destroyed);
            var row = await db.ClientDirectoryAccounts.FirstOrDefaultAsync(r => r.ClientCode == client.Code, ct);
            // Same ceiling as a linked group: one only gives, or takes away, what one holds on this client.
            await EnsureHeldAsync(user, client, request.Role, AuditActions.ClientPortalAccount);
            if (row is { AccountId: not null })
                await EnsureHeldAsync(user, client, (PortalRole)row.Role, AuditActions.ClientPortalAccount);
            var domaine = await DomaineAsync(ct);
            var nom = ClientPortalAccountRules.GroupName(client.Name, client.Code);
            var role = (PortalRole)(row?.Role ?? 0);

            // Same account: only the role can change, nothing is written to the directory.
            if (row is { AccountId: not null } && row.Email == email)
            {
                if (role != request.Role)
                {
                    row.Role = (int)request.Role;
                    Touch(row, user);
                    await db.SaveChangesAsync(ct);
                    await LogAsync(user, AuditActions.ClientPortalAccount, client, AuditDetail.Of(nameof(Messages.AuditText_ClientAccount_Role), email, Label(role), Label(request.Role)));
                }

                return await DtoAsync(row, ct);
            }

            try
            {
                // The account first: already the account of another client → refusal before any action.
                var compte = await graph.FindAccountAsync(email, domaine, ct);
                if (compte is not null)
                {
                    var geres = (await db.ClientDirectoryAccounts.AsNoTracking().ToListAsync(ct)).Select(Groupe).ToList();
                    if (ClientPortalAccountRules.OtherClient(await graph.AccountGroupsAsync(compte, ct), geres, client.Code, compte) is { } autre)
                    {
                        var nomAutre = await db.Clients.AsNoTracking().Where(c => c.Code == autre).Select(c => c.Name).FirstOrDefaultAsync(ct) ?? autre;
                        throw ApiException.Conflict(string.Format(CultureInfo.CurrentCulture, Messages.Error_ClientAccount_OtherClient, nomAutre));
                    }
                }

                row = await AssurerGroupeAsync(db, row, client.Code, nom, request.Role, user, ct);
                var ancien = row.AccountId is { } a && a != compte ? (Id: a, Email: row.Email) : default;
                var cree = compte is null;
                compte ??= await graph.CreateAccountAsync(email, domaine, client.Name, ct);
                if (ancien.Id is not null)
                {
                    await RetirerCompteAsync(row.GroupId, ancien.Id, ct);
                    row.AccountId = null;
                    row.Email = null;
                    await TournerGroupeAsync(db, row, user, ct);
                }

                await graph.AddMemberAsync(row.GroupId, compte, ct);
                row.AccountId = compte;
                row.Email = email;
                row.Role = (int)request.Role;
                Touch(row, user);
                await db.SaveChangesAsync(CancellationToken.None);
                var detail = ancien.Id is not null
                    ? AuditDetail.Of(nameof(Messages.AuditText_ClientAccount_Replaced), ancien.Email, email, row.GroupName, Label(request.Role))
                    : AuditDetail.Of(cree ? nameof(Messages.AuditText_ClientAccount_Created) : nameof(Messages.AuditText_ClientAccount_Existing), email, row.GroupName, Label(request.Role));
                await LogAsync(user, AuditActions.ClientPortalAccount, client, detail);
                return await DtoAsync(row, ct);
            }
            catch (ApiException ex)
            {
                await LogAsync(user, AuditActions.ClientPortalAccount, client, AuditDetail.Verbatim($"{email} : {ex.Message} {ex.TechnicalDetails}".Trim()), success: false);
                throw;
            }
        }
        finally
        {
            _Verrou.Release();
        }
    }

    public async Task<ClientPortalAccountDto> RemoveAsync(string code, AppUser user, CancellationToken ct)
    {
        await _Verrou.WaitAsync(ct);
        try
        {
            await using var db = await contexts.CreateDbContextAsync(ct);
            var client = await db.Clients.AsNoTracking().FirstOrDefaultAsync(c => c.Code == code, ct) ?? throw ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.Clients_Error_NotFound, code));
            var row = await db.ClientDirectoryAccounts.FirstOrDefaultAsync(r => r.ClientCode == client.Code, ct);
            if (row?.AccountId is not { } compte)
                throw ApiException.NotFound(Messages.Error_ClientAccount_None);
            await EnsureHeldAsync(user, client, (PortalRole)row.Role, AuditActions.ClientPortalAccountRemove);
            await DomaineAsync(ct);
            try
            {
                var supprime = await RetirerCompteAsync(row.GroupId, compte, ct);
                var email = row.Email ?? compte;
                row.AccountId = null;
                row.Email = null;
                await TournerGroupeAsync(db, row, user, ct);
                await LogAsync(user, AuditActions.ClientPortalAccountRemove, client,
                    AuditDetail.Of(supprime ? nameof(Messages.AuditText_ClientAccount_Removed) : nameof(Messages.AuditText_ClientAccount_RemovedKept), email, row.GroupName));
                return await DtoAsync(row, ct);
            }
            catch (ApiException ex)
            {
                await LogAsync(user, AuditActions.ClientPortalAccountRemove, client, AuditDetail.Verbatim($"{row.Email} : {ex.Message} {ex.TechnicalDetails}".Trim()), success: false);
                throw;
            }
        }
        finally
        {
            _Verrou.Release();
        }
    }

    public async Task<int> SyncAsync(AppUser user, CancellationToken ct)
    {
        if (!graph.SignedIn || !(await directory.StateAsync(ct)).Ready)
            return 0;
        await _Verrou.WaitAsync(ct);
        try
        {
            await using var db = await contexts.CreateDbContextAsync(ct);
            var fiches = await db.Clients.AsNoTracking().ToListAsync(ct);
            var lignes = await db.ClientDirectoryAccounts.ToListAsync(ct);
            var plan = ClientPortalAccountRules.Plan([.. fiches.Select(c => new ClientPortalClient(c.Code, c.Name, c.DestroyedAt is not null))], [.. lignes.Select(Groupe)]);
            var faits = 0;
            foreach (var etape in plan)
            {
                var fiche = fiches.FirstOrDefault(c => string.Equals(c.Code, etape.Code, StringComparison.OrdinalIgnoreCase));
                var row = lignes.FirstOrDefault(r => string.Equals(r.ClientCode, etape.Code, StringComparison.OrdinalIgnoreCase));
                try
                {
                    var detail = await SyncEtapeAsync(db, etape, row, user, ct);
                    await db.SaveChangesAsync(CancellationToken.None);
                    await LogAsync(user, AuditActions.ClientPortalGroup, fiche, detail, code: etape.Code);
                    faits++;
                }
                catch (ApiException ex)
                {
                    logger.LogWarning("Annuaire des clients : groupe de {Client} ({Geste}) pas fait : {Raison}", etape.Code, etape.Kind, ex.TechnicalDetails ?? ex.Message);
                    await LogAsync(user, AuditActions.ClientPortalGroup, fiche, AuditDetail.Verbatim($"{etape.Kind} {etape.GroupName} : {ex.Message} {ex.TechnicalDetails}".Trim()),
                        success: false, code: etape.Code);
                }
            }

            return faits;
        }
        finally
        {
            _Verrou.Release();
        }
    }

    private async Task<AuditDetail> SyncEtapeAsync(WilcoDbContext db, ClientPortalSyncStep etape, ClientDirectoryAccountRow? row, AppUser user, CancellationToken ct)
    {
        switch (etape.Kind)
        {
            case ClientPortalSyncKind.Create:
                await AssurerGroupeAsync(db, null, etape.Code, etape.GroupName, PortalRole.Consultation, user, ct);
                return AuditDetail.Of(nameof(Messages.AuditText_ClientGroup_Created), etape.GroupName);
            case ClientPortalSyncKind.Rename:
                var avant = row!.GroupName;
                await AssurerGroupeAsync(db, row, etape.Code, etape.GroupName, (PortalRole)row.Role, user, ct);
                return AuditDetail.Of(nameof(Messages.AuditText_ClientGroup_Renamed), avant, etape.GroupName);
            default:
                if (row!.AccountId is { } compte)
                    await RetirerCompteAsync(row.GroupId, compte, ct);
                await graph.DeleteGroupAsync(row.GroupId, ct);
                db.ClientDirectoryAccounts.Remove(row);
                return AuditDetail.Of(nameof(Messages.AuditText_ClientGroup_Removed), row.GroupName);
        }
    }

    /// <summary>
    ///     Client's group present under the right name: created if missing (or if it was deleted in the directory), renamed if the client was
    ///     (same identifier). The row is saved right away: a later failure does not leave an orphan group.
    /// </summary>
    private async Task<ClientDirectoryAccountRow> AssurerGroupeAsync(WilcoDbContext db, ClientDirectoryAccountRow? row, string code, string nom, PortalRole role,
        AppUser user, CancellationToken ct)
    {
        var lu = row is null ? null : await graph.GroupNameAsync(row.GroupId, ct);
        if (row is not null && lu is not null)
        {
            if (!string.Equals(lu, nom, StringComparison.Ordinal))
                await graph.RenameGroupAsync(row.GroupId, nom, ct);
            if (row.GroupName != nom)
            {
                row.GroupName = nom;
                Touch(row, user);
                await db.SaveChangesAsync(CancellationToken.None);
            }

            return row;
        }

        var id = await graph.CreateGroupAsync(nom, ct);
        if (row is null)
        {
            row = new ClientDirectoryAccountRow { ClientCode = code, Role = (int)role };
            db.ClientDirectoryAccounts.Add(row);
        }
        else
        {
            // Group deleted in the directory: its account is no longer a member of it.
            row.AccountId = null;
            row.Email = null;
        }

        row.GroupId = id;
        row.GroupName = nom;
        Touch(row, user);
        await db.SaveChangesAsync(CancellationToken.None);
        return row;
    }

    /// <summary>Refusal (403, audited) if the caller does not hold the functions of this portal role on the client.</summary>
    private Task EnsureHeldAsync(AppUser user, ClientRow client, PortalRole role, string action) =>
        rights.EnsureCallerHoldsAsync(user, ClientDirectoryGroups.Voulus(role, [client.Code]), action, AuditEntityTypes.Client, client.Code, client.Name);

    /// <summary>Account taken out of the group, then deleted from the directory if nothing else is attached to it (group, directory role); true if it was.</summary>
    private async Task<bool> RetirerCompteAsync(string groupId, string compte, CancellationToken ct)
    {
        await graph.RemoveMemberAsync(groupId, compte, ct);
        if (!ClientPortalAccountRules.DeleteAccount(await graph.AccountMembershipsAsync(compte, ct)))
            return false;
        await graph.DeleteAccountAsync(compte, ct);
        return true;
    }

    /// <summary>
    ///     Group recreated under the same name and the row that follows it: the link pushed to the portal changes, the sessions opened through the old group
    ///     are refused at their next request. The old group is deleted afterwards (a failure: noted, it no longer gives anything).
    /// </summary>
    private async Task TournerGroupeAsync(WilcoDbContext db, ClientDirectoryAccountRow row, AppUser user, CancellationToken ct)
    {
        var ancien = row.GroupId;
        row.GroupId = await graph.CreateGroupAsync(row.GroupName, ct);
        Touch(row, user);
        await db.SaveChangesAsync(CancellationToken.None);
        try
        {
            await graph.DeleteGroupAsync(ancien, CancellationToken.None);
        }
        catch (ApiException ex)
        {
            logger.LogWarning("Annuaire des clients : ancien groupe {Groupe} pas supprimé ({Raison}) ; il n'ouvre plus rien", ancien, ex.TechnicalDetails ?? ex.Message);
        }
    }

    /// <summary>Tenant domain (issuer of the "emailAddress" identities); refusal if the directory is not ready or the operator not signed in.</summary>
    private async Task<string> DomaineAsync(CancellationToken ct)
    {
        var etat = await directory.StateAsync(ct);
        if (!etat.Ready || string.IsNullOrWhiteSpace(etat.Domain))
            throw ApiException.InvalidState(Messages.Error_ClientAccount_NotReady);
        return graph.SignedIn ? etat.Domain : throw ApiException.InvalidState(Messages.Error_PortailAnnuaire_SignIn);
    }

    private async Task<ClientPortalAccountDto> DtoAsync(ClientDirectoryAccountRow? row, CancellationToken ct)
    {
        var etat = await directory.StateAsync(ct);
        return new ClientPortalAccountDto(etat.Ready, graph.SignedIn, row?.GroupName, row?.Email, (PortalRole)(row?.Role ?? 0), row?.UpdatedAt, row?.UpdatedBy);
    }

    private void Touch(ClientDirectoryAccountRow row, AppUser user)
    {
        row.UpdatedAt = time.GetUtcNow();
        row.UpdatedBy = user.Email;
    }

    private Task LogAsync(AppUser user, string action, ClientRow? client, AuditDetail detail, bool success = true, string? code = null) =>
        audit.LogAsync(user, action, AuditEntityTypes.Client, client?.Code ?? code ?? "", new AuditContext { EntityName = client?.Name ?? code, Detail = detail, Success = success });

    private static ClientPortalGroup Groupe(ClientDirectoryAccountRow r) => new(r.ClientCode, r.GroupId, r.GroupName, r.AccountId);

    private static string Label(PortalRole role) => role.ToString().ToLowerInvariant();
}
