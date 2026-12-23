using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Validation;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Services;

/// <summary>SSH keys of the team (Settings): list, add, checked by default or not, removal; each change audited.</summary>
public interface ICloudInitKeyService
{
    Task<IReadOnlyList<CloudInitTeamKeyDto>> GetAllAsync(CancellationToken ct);
    Task<CloudInitTeamKeyDto> AddAsync(CloudInitTeamKeyRequest request, AppUser user, CancellationToken ct);
    Task<CloudInitTeamKeyDto> SetDefaultAsync(long id, bool isDefault, AppUser user, CancellationToken ct);
    Task DeleteAsync(long id, AppUser user, CancellationToken ct);
}

internal sealed class CloudInitKeyService(IDbContextFactory<WilcoDbContext> contexts, IAuditService audit, TimeProvider time) : ICloudInitKeyService
{
    public async Task<IReadOnlyList<CloudInitTeamKeyDto>> GetAllAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return [.. (await db.CloudInitKeys.AsNoTracking().ToListAsync(ct)).OrderBy(k => k.Name, StringComparer.OrdinalIgnoreCase).Select(ToDto)];
    }

    public async Task<CloudInitTeamKeyDto> AddAsync(CloudInitTeamKeyRequest request, AppUser user, CancellationToken ct)
    {
        if (ProxmoxValidator.SshPublicKey(request.Line) is { } error)
            throw ApiException.Validation(error);
        var key = CloudInitRules.ParseKey(request.Line)!;
        await using var db = await contexts.CreateDbContextAsync(ct);
        if (await db.CloudInitKeys.AnyAsync(k => k.Fingerprint == key.Fingerprint, ct))
            throw ApiException.Conflict(Messages.CloudInit_KeyExists);
        var row = new CloudInitKeyRow
        {
            Name = key.Name, Line = key.Line, Fingerprint = key.Fingerprint, Default = request.Default, AddedBy = user.Email, AddedAt = time.GetUtcNow()
        };
        db.CloudInitKeys.Add(row);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
        {
            // Double click: the same key added at the same moment by another request.
            throw ApiException.Conflict(Messages.CloudInit_KeyExists);
        }

        await LogAsync(user, request.Default
            ? AuditDetail.Of(nameof(Messages.AuditText_TeamKey_AddedDefault), key.Name, key.Fingerprint)
            : AuditDetail.Of(nameof(Messages.AuditText_TeamKey_Added), key.Name, key.Fingerprint));
        return ToDto(row);
    }

    public async Task<CloudInitTeamKeyDto> SetDefaultAsync(long id, bool isDefault, AppUser user, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.CloudInitKeys.FirstOrDefaultAsync(k => k.Id == id, ct) ?? throw ApiException.NotFound(Messages.Error_Validation_Data);
        row.Default = isDefault;
        await SaveOrNotFoundAsync(db, ct);
        await LogAsync(user, AuditDetail.Of(isDefault ? nameof(Messages.AuditText_TeamKey_Ticked) : nameof(Messages.AuditText_TeamKey_Unticked), row.Name));
        return ToDto(row);
    }

    public async Task DeleteAsync(long id, AppUser user, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.CloudInitKeys.FirstOrDefaultAsync(k => k.Id == id, ct) ?? throw ApiException.NotFound(Messages.Error_Validation_Data);
        db.CloudInitKeys.Remove(row);
        await SaveOrNotFoundAsync(db, ct);
        await LogAsync(user, AuditDetail.Of(nameof(Messages.AuditText_TeamKey_Removed), row.Name, row.Fingerprint));
    }

    /// <summary>Key removed by another request between the reading and the writing: not found (404), not an internal error.</summary>
    private static async Task SaveOrNotFoundAsync(WilcoDbContext db, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw ApiException.NotFound(Messages.Error_Validation_Data);
        }
    }

    // Audit texts by Messages key (read in the language of whoever looks), never hard-coded French.
    private Task LogAsync(AppUser user, AuditDetail detail) =>
        audit.LogAsync(user, AuditActions.CloudInitKey, AuditEntityTypes.Setting, "cloud-init",
            new AuditContext { EntityName = Messages.AuditText_TeamKey_Entity, Detail = detail });

    private static CloudInitTeamKeyDto ToDto(CloudInitKeyRow row) => new()
    {
        Id = row.Id, Name = row.Name, Line = row.Line, Fingerprint = row.Fingerprint, Default = row.Default, AddedBy = row.AddedBy, AddedAt = row.AddedAt,
        Type = CloudInitRules.ParseKey(row.Line)?.Type ?? ""
    };
}
