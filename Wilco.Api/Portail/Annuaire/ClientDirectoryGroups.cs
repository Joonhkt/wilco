using System.Globalization;
using Entities.Localization;
using Entities.Models;
using Entities.Services;
using Entities.Resources;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using Wilco.Contrats;

namespace Wilco.Api.Portail.Annuaire;

/// <summary>
///     Groups of the client directory linked to a client or a partner (Permissions › Linked groups): list, link, modification,
///     removal (audited under 9252 · 9253), and access pushed to the portal. The old "securite.portail.annuaire.acces" setting is carried over a single
///     time into the table, then its row is erased.
/// </summary>
public interface IClientDirectoryGroups
{
    Task<IReadOnlyList<ClientDirectoryLinkDto>> ListAsync(CancellationToken ct);

    Task<IReadOnlyList<PartnerChoiceDto>> PartnersAsync(CancellationToken ct);

    Task<ClientDirectoryLinkDto> LinkAsync(ClientDirectoryLinkRequest request, AppUser user, CancellationToken ct);

    Task<ClientDirectoryLinkDto> UpdateAsync(string groupId, ClientDirectoryLinkRequest request, AppUser user, CancellationToken ct);

    Task UnlinkAsync(string groupId, AppUser user, CancellationToken ct);

    /// <summary>Group access pushed to the portal (a partner: one line per client currently attached).</summary>
    Task<IReadOnlyList<AccesAnnuaire>> AccesAsync(CancellationToken ct);
}

internal sealed class ClientDirectoryGroups(
    IDbContextFactory<WilcoDbContext> contexts,
    IAuditService audit,
    TimeProvider time,
    ILogger<ClientDirectoryGroups> logger,
    IRightsService rights,
    IAccessResolver access) : IClientDirectoryGroups, IDisposable
{
    /// <summary>Key of the old text setting, removed from the catalog: read once for the carry-over.</summary>
    internal const string OldSettingKey = "securite.portail.annuaire.acces";

    private readonly SemaphoreSlim _Reprise = new(1, 1);
    private bool _Repris;

    public void Dispose() => _Reprise.Dispose();

    public async Task<IReadOnlyList<ClientDirectoryLinkDto>> ListAsync(CancellationToken ct)
    {
        await ReprendreAsync(ct);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await db.ClientDirectoryGroups.AsNoTracking().ToListAsync(ct);
        var clients = await db.Clients.AsNoTracking().ToDictionaryAsync(c => c.Code, c => c.Name, StringComparer.OrdinalIgnoreCase, ct);
        var partners = await db.Partners.AsNoTracking().ToDictionaryAsync(p => p.Code, p => p.Name, StringComparer.OrdinalIgnoreCase, ct);
        return [.. rows.Select(r => Dto(r, clients, partners)).OrderBy(d => d.GroupName ?? d.GroupId, StringComparer.CurrentCultureIgnoreCase)];
    }

    public async Task<IReadOnlyList<PartnerChoiceDto>> PartnersAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var attaches = await db.ClientPartners.AsNoTracking().ToListAsync(ct);
        return [.. (await db.Partners.AsNoTracking().OrderBy(p => p.Name).ToListAsync(ct))
            .Select(p => new PartnerChoiceDto(p.Code, p.Name, [.. attaches.Where(a => a.PartnerCode == p.Code).Select(a => a.ClientCode).Order(StringComparer.Ordinal)]))];
    }

    public Task<ClientDirectoryLinkDto> LinkAsync(ClientDirectoryLinkRequest request, AppUser user, CancellationToken ct) => SaveAsync(null, request, user, ct);

    public Task<ClientDirectoryLinkDto> UpdateAsync(string groupId, ClientDirectoryLinkRequest request, AppUser user, CancellationToken ct) =>
        SaveAsync(groupId, request, user, ct);

    public async Task UnlinkAsync(string groupId, AppUser user, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.ClientDirectoryGroups.FirstOrDefaultAsync(r => r.GroupId == groupId, ct)
                  ?? throw ApiException.NotFound(Messages.Error_ClientGroup_NotFound);
        await EnsureHeldAsync(db, user, (PortalRole)row.Role, (PortalScopeType)row.ScopeType, row.ScopeCode, AuditActions.RightRevoke, row, ct);
        db.ClientDirectoryGroups.Remove(row);
        await db.SaveChangesAsync(ct);
        await audit.LogAsync(user, AuditActions.RightRevoke, AuditEntityTypes.Group, row.GroupId,
            new AuditContext { EntityName = row.GroupName ?? row.GroupId, Detail = AuditDetail.Of(nameof(Messages.AuditText_ClientGroup_Unlinked), Scope(row)) });
    }

    public async Task<IReadOnlyList<AccesAnnuaire>> AccesAsync(CancellationToken ct)
    {
        await ReprendreAsync(ct);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var lignes = await db.ClientDirectoryGroups.AsNoTracking().ToListAsync(ct);
        var manuels = lignes.Select(Lien);
        // "client-<nom>" group held by wilco (portal account of the client): a single client, by its object identifier.
        var geres = (await db.ClientDirectoryAccounts.AsNoTracking().ToListAsync(ct))
            .Select(r => new LienGroupe(r.GroupId, (PortalRole)r.Role, PortalScopeType.Client, r.ClientCode));
        var liens = RegleGroupesClients.Liens(manuels, geres);
        var clients = (await db.Clients.AsNoTracking().Select(c => c.Code).ToListAsync(ct)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var parPartenaire = (await db.ClientPartners.AsNoTracking().ToListAsync(ct))
            .GroupBy(a => a.PartnerCode, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, IReadOnlyList<string> (g) => [.. g.Select(a => a.ClientCode)], StringComparer.OrdinalIgnoreCase);
        // Link made by hand: never more than the current rights of whoever linked it, client by client (a client attached later to the
        // partner only gets in if that person sees it; gone, blocked or unknown: nothing anymore). The link held by wilco stays as is.
        var tenus = geres.Select(l => l.Groupe).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var porteurs = new Dictionary<string, IReadOnlyCollection<AccessGrant>>(StringComparer.OrdinalIgnoreCase);
        foreach (var relieur in lignes.Select(l => l.UpdatedBy ?? "").Distinct(StringComparer.OrdinalIgnoreCase))
            porteurs[relieur] = await DroitsDuMomentAsync(db, relieur, ct);
        var parGroupe = lignes.ToDictionary(l => l.GroupId, l => porteurs[l.UpdatedBy ?? ""], StringComparer.OrdinalIgnoreCase);
        return RegleGroupesClients.Acces(liens, clients, parPartenaire, (lien, client) => tenus.Contains(lien.Groupe)
            || (parGroupe.TryGetValue(lien.Groupe, out var droits) && GrantCeilingRules.Missing(droits, Voulus(lien.Role, [client])).Count == 0));
    }

    /// <summary>Current rights of the person who linked a group (local account or directory person, by their address); unknown: none.</summary>
    private async Task<IReadOnlyCollection<AccessGrant>> DroitsDuMomentAsync(WilcoDbContext db, string adresse, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(adresse))
            return [];
        bool Meme(string? a) => string.Equals(a, adresse, StringComparison.OrdinalIgnoreCase);
        if ((await db.Users.AsNoTracking().Select(u => new { u.Id, u.Login, u.Email }).ToListAsync(ct)).FirstOrDefault(u => Meme(u.Login) || Meme(u.Email)) is { } local)
            return (await access.PreviewAsync(RightsService.UserPrincipalPrefix + local.Id, ct)).Grants;
        var personne = (await db.ExternalPeople.AsNoTracking().Select(p => new { p.Id, p.Login, p.Email, p.DisplayName, p.AppRoles, p.GroupKeys }).ToListAsync(ct))
            .FirstOrDefault(p => Meme(p.Login) || Meme(p.Email));
        return personne is null ? [] : (await access.ResolveAsync(personne.Id, personne.DisplayName, personne.AppRoles, personne.GroupKeys, ct)).Grants;
    }

    internal static IEnumerable<AccessGrant> Voulus(PortalRole role, IEnumerable<string> codes) =>
        codes.SelectMany(c => RegleGroupesClients.Fonctions(role).Select(f => new AccessGrant(f, ScopeType.Client, c, null)));

    private async Task<ClientDirectoryLinkDto> SaveAsync(string? groupId, ClientDirectoryLinkRequest request, AppUser user, CancellationToken ct)
    {
        await ReprendreAsync(ct);
        var demande = request with { GroupId = (groupId ?? request.GroupId).Trim().ToLowerInvariant(), ScopeCode = request.ScopeCode.Trim(), GroupName = TextRules.NullIfBlank(request.GroupName) };
        await using var db = await contexts.CreateDbContextAsync(ct);
        var clients = (await db.Clients.AsNoTracking().Select(c => c.Code).ToListAsync(ct)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var partners = (await db.Partners.AsNoTracking().Select(p => p.Code).ToListAsync(ct)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var row = await db.ClientDirectoryGroups.FirstOrDefaultAsync(r => r.GroupId == demande.GroupId, ct);
        if (RegleGroupesClients.Refus(demande, clients, partners, groupId is null, row is not null) is { } refus)
        {
            var message = Messages.ResourceManager.GetString(refus, CultureInfo.CurrentUICulture) ?? refus;
            throw refus == nameof(Messages.Error_ClientGroup_NotFound) ? ApiException.NotFound(message)
                : refus == nameof(Messages.Error_ClientGroup_AlreadyLinked) ? ApiException.Conflict(message) : ApiException.Validation(message);
        }

        // Code as the registry writes it: another case would name the same client or partner, but match none of its attachments below.
        var codes = demande.ScopeType == PortalScopeType.Client ? clients : partners;
        demande = demande with { ScopeCode = codes.TryGetValue(demande.ScopeCode, out var connu) ? connu : demande.ScopeCode };

        // Cap of "Permissions and accounts": one only gives (or removes, by changing the link) the functions one holds on these clients.
        await EnsureHeldAsync(db, user, demande.Role, demande.ScopeType, demande.ScopeCode, AuditActions.RightGrant, row, ct);
        if (row is not null)
            await EnsureHeldAsync(db, user, (PortalRole)row.Role, (PortalScopeType)row.ScopeType, row.ScopeCode, AuditActions.RightGrant, row, ct);
        var avant = row is null ? null : Scope(row);
        if (row is null)
        {
            row = new ClientDirectoryGroupRow { GroupId = demande.GroupId };
            db.ClientDirectoryGroups.Add(row);
        }

        row.GroupName = demande.GroupName ?? row.GroupName;
        row.Role = (int)demande.Role;
        row.ScopeType = (int)demande.ScopeType;
        row.ScopeCode = demande.ScopeCode;
        row.UpdatedAt = time.GetUtcNow();
        row.UpdatedBy = user.Email;
        await db.SaveChangesAsync(ct);
        await audit.LogAsync(user, AuditActions.RightGrant, AuditEntityTypes.Group, row.GroupId, new AuditContext
        {
            EntityName = row.GroupName ?? row.GroupId,
            Detail = avant is null ? AuditDetail.Of(nameof(Messages.AuditText_ClientGroup_Linked), Scope(row))
                : AuditDetail.Of(nameof(Messages.AuditText_ClientGroup_Changed), avant, Scope(row)),
        });
        var noms = await db.Clients.AsNoTracking().ToDictionaryAsync(c => c.Code, c => c.Name, StringComparer.OrdinalIgnoreCase, ct);
        var partenaires = await db.Partners.AsNoTracking().ToDictionaryAsync(p => p.Code, p => p.Name, StringComparer.OrdinalIgnoreCase, ct);
        return Dto(row, noms, partenaires);
    }

    /// <summary>One-time carry-over of the old setting: its lines go into the table (without overwriting a link already there), then the setting row is erased.</summary>
    private async Task ReprendreAsync(CancellationToken ct)
    {
        if (_Repris)
            return;
        await _Reprise.WaitAsync(ct);
        try
        {
            if (_Repris)
                return;
            await using var db = await contexts.CreateDbContextAsync(ct);
            if (await db.AppSettings.FirstOrDefaultAsync(s => s.Key == OldSettingKey, ct) is { } ancien)
            {
                var (liens, ecartes) = RegleGroupesClients.Reprise(RegleAnnuaire.LireAcces(ancien.Value));
                var deja = (await db.ClientDirectoryGroups.Select(r => r.GroupId).ToListAsync(ct)).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var nouveaux = liens.Where(l => !deja.Contains(l.Groupe)).Select(l => new ClientDirectoryGroupRow
                {
                    GroupId = l.Groupe, Role = (int)l.Role, ScopeType = (int)l.Type, ScopeCode = l.Code, UpdatedAt = time.GetUtcNow(), UpdatedBy = ancien.UpdatedBy,
                }).ToList();
                db.ClientDirectoryGroups.AddRange(nouveaux);
                db.AppSettings.Remove(ancien);
                await db.SaveChangesAsync(ct);
                if (ecartes.Count > 0)
                    logger.LogWarning("Reprise de {Cle} : {Nombre} ligne(s) écartée(s), un seul lien par groupe : {Groupes}", OldSettingKey, ecartes.Count,
                        string.Join(", ", ecartes.Select(e => e.Groupe).Distinct()));
                foreach (var row in nouveaux)
                    await audit.LogAsync(AppUser.System, AuditActions.RightGrant, AuditEntityTypes.Group, row.GroupId,
                        new AuditContext { EntityName = row.GroupId, Detail = AuditDetail.Of(nameof(Messages.AuditText_ClientGroup_Imported), Scope(row)) });
            }

            _Repris = true;
        }
        finally
        {
            _Reprise.Release();
        }
    }

    private static LienGroupe Lien(ClientDirectoryGroupRow r) => new(r.GroupId, (PortalRole)r.Role, (PortalScopeType)r.ScopeType, r.ScopeCode);


    /// <summary>Scope and role in the audit detail: "client:acme exploitation".</summary>
    /// <summary>Refusal (403, audited) if the caller does not hold the functions of this portal role on each client of the scope.</summary>
    private async Task EnsureHeldAsync(WilcoDbContext db, AppUser user, PortalRole role, PortalScopeType type, string code, string action,
        ClientDirectoryGroupRow? row, CancellationToken ct)
    {
        var codes = type == PortalScopeType.Client
            ? [code]
            : await db.ClientPartners.AsNoTracking().Where(l => l.PartnerCode == code).Select(l => l.ClientCode).ToListAsync(ct);
        await rights.EnsureCallerHoldsAsync(user, Voulus(role, codes), action, AuditEntityTypes.Group, row?.GroupId ?? code, row?.GroupName);
    }

    private static string Scope(ClientDirectoryGroupRow r) =>
        $"{((PortalScopeType)r.ScopeType == PortalScopeType.Partner ? "partner" : "client")}:{r.ScopeCode} {((PortalRole)r.Role).ToString().ToLowerInvariant()}";

    private static ClientDirectoryLinkDto Dto(ClientDirectoryGroupRow r, IReadOnlyDictionary<string, string> clients, IReadOnlyDictionary<string, string> partners)
    {
        var type = (PortalScopeType)r.ScopeType;
        var nom = (type == PortalScopeType.Client ? clients : partners).GetValueOrDefault(r.ScopeCode) ?? r.ScopeCode;
        return new ClientDirectoryLinkDto(r.GroupId, r.GroupName, (PortalRole)r.Role, type, r.ScopeCode, nom, r.UpdatedAt, r.UpdatedBy);
    }
}
