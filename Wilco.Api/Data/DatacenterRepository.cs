using Entities.Interfaces;
using Entities.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Wilco.Api.Configuration;
using Wilco.Connecteur.Coffre;

namespace Wilco.Api.Data;

/// <summary>Access points (PVE datacenters or PBS servers): same table, told apart by their nature.</summary>
public interface IEndpointRepository
{
    Task<IReadOnlyList<DatacenterRecord>> GetAllAsync(CancellationToken ct);
    Task<DatacenterRecord?> GetAsync(string id, CancellationToken ct);
    Task<bool> NameExistsAsync(string name, string? exceptId, CancellationToken ct);
    /// <summary>Adds the access point and gives it its number (next of its kind, never reused), returned.</summary>
    Task<int> InsertAsync(DatacenterRecord record, CancellationToken ct);
    Task UpdateAsync(DatacenterRecord record, CancellationToken ct);
    Task<bool> DeleteAsync(string id, CancellationToken ct);

    /// <summary>Saves the chosen colour (only column touched); false if the access point does not exist.</summary>
    Task<bool> SetColorAsync(string id, string color, CancellationToken ct);
}

/// <summary>Datacenters Proxmox VE.</summary>
public interface IDatacenterRepository : IEndpointRepository;

/// <summary>Serveurs Proxmox Backup Server.</summary>
public interface IPbsServerRepository : IEndpointRepository;

internal sealed class DatacenterRepository(IDbContextFactory<WilcoDbContext> contexts, IEncryptionService encryption, ICoffreSecrets coffre,
    IOptions<WilcoOptions> options) : EndpointRepository(contexts, encryption, coffre, options.Value.VaultBackToDatabase, EndpointKind.Pve), IDatacenterRepository;

internal sealed class PbsServerRepository(IDbContextFactory<WilcoDbContext> contexts, IEncryptionService encryption, ICoffreSecrets coffre,
    IOptions<WilcoOptions> options) : EndpointRepository(contexts, encryption, coffre, options.Value.VaultBackToDatabase, EndpointKind.Pbs), IPbsServerRepository;

/// <summary>
///     Access points in PostgreSQL; the token secret lives in the connector vault, its column stays empty. A column
///     still filled (database from before the vault, import of an old configuration) wins until the next transfer
///     (<see cref="CoffreTransfert" />). In rollback (<paramref name="retourBase" />), the column is also written, encrypted.
/// </summary>
internal abstract class EndpointRepository(IDbContextFactory<WilcoDbContext> contexts, IEncryptionService encryption, ICoffreSecrets coffre,
    bool retourBase, EndpointKind kind)
{
    public async Task<IReadOnlyList<DatacenterRecord>> GetAllAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await db.Endpoints.AsNoTracking().Where(e => e.Kind == kind).OrderBy(e => e.Name).ToListAsync(ct);
        // Address names of the links the API builds (Health, mails): "/datacenters/dc-a".
        Entities.Services.RouteNames.Remember(kind, rows.Select(r => (r.Id, r.Name)), complete: true);
        return rows.Select(Read).ToList();
    }

    public async Task<DatacenterRecord?> GetAsync(string id, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.Endpoints.AsNoTracking().FirstOrDefaultAsync(e => e.Id == id && e.Kind == kind, ct);
        return row is null ? null : Read(row);
    }

    public async Task<bool> NameExistsAsync(string name, string? exceptId, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        // Column with "ci" collation: the comparison ignores case.
        return await db.Endpoints.AnyAsync(e => e.Kind == kind && e.Name == name && (exceptId == null || e.Id != exceptId), ct);
    }

    public async Task<int> InsertAsync(DatacenterRecord record, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        // Number given on addition, never reused (counter of its kind, even after a deletion): counter and row in the same transaction.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        RangerSecret(record);
        var row = Write(new EndpointRow { Id = record.Id, Name = record.Name, ApiUrl = record.ApiUrl, TokenId = record.TokenId, TokenSecret = "" }, record);
        row.Number = await OperationCounterStore.NextAsync(db, OperationCounterStore.EndpointKey(kind), ct);
        db.Endpoints.Add(row);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return row.Number;
    }

    public async Task UpdateAsync(DatacenterRecord record, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.Endpoints.FirstOrDefaultAsync(e => e.Id == record.Id && e.Kind == kind, ct);
        if (row is null)
            return;
        RangerSecret(record);
        var createdAt = row.CreatedAt;
        var createdBy = row.CreatedBy;
        Write(row, record);
        row.CreatedAt = createdAt;
        row.CreatedBy = createdBy;
        await db.SaveChangesAsync(ct);
    }

    public async Task<bool> DeleteAsync(string id, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        // Management cards deleted with the datacenter (cascade): their passwords leave the vault too.
        var cards = await db.NodeManagementCards.AsNoTracking().Where(c => c.DatacenterId == id).Select(c => c.Node).ToListAsync(ct);
        var deleted = await db.Endpoints.Where(e => e.Id == id && e.Kind == kind).ExecuteDeleteAsync(ct) > 0;
        if (deleted)
        {
            coffre.Effacer(CleSecret.DuPointAcces(id));
            foreach (var node in cards)
                coffre.Effacer(CleSecret.DeLaCarte(id, node));
        }
        return deleted;
    }

    public async Task<bool> SetColorAsync(string id, string color, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.Endpoints.Where(e => e.Id == id && e.Kind == kind).ExecuteUpdateAsync(s => s.SetProperty(e => e.Color, color), ct) > 0;
    }

    /// <summary>Secret into the vault first (a write failure saves nothing in the database); an empty secret is not stored.</summary>
    private void RangerSecret(DatacenterRecord record)
    {
        if (!string.IsNullOrEmpty(record.TokenSecret))
            coffre.Ecrire(CleSecret.DuPointAcces(record.Id), record.TokenSecret);
    }

    private string Secret(EndpointRow row) =>
        string.IsNullOrEmpty(row.TokenSecret) ? coffre.Lire(CleSecret.DuPointAcces(row.Id)) ?? "" : encryption.Decrypt(row.TokenSecret);

    private EndpointRow Write(EndpointRow row, DatacenterRecord record)
    {
        row.Kind = kind;
        row.Name = record.Name;
        row.Description = record.Description;
        row.ApiUrl = record.ApiUrl;
        row.TokenId = record.TokenId;
        row.TokenSecret = retourBase && !string.IsNullOrEmpty(record.TokenSecret) ? encryption.Encrypt(record.TokenSecret)! : "";
        row.VerifyTls = record.VerifyTls;
        row.TlsFingerprint = record.TlsFingerprint;
        row.FallbackUrls = [.. record.FallbackUrls];
        row.TlsCaCertificate = record.TlsCaCertificate;
        row.Protection = record.Protection;
        row.BackupStorage = record.BackupDefaults.Storage;
        row.BackupMode = record.BackupDefaults.Mode;
        row.BackupCompression = record.BackupDefaults.Compression;
        row.RamWarningPercent = record.HealthThresholds.RamWarningPercent;
        row.RamCriticalPercent = record.HealthThresholds.RamCriticalPercent;
        row.CreatedAt = record.CreatedAt.ToUniversalTime();
        row.UpdatedAt = record.UpdatedAt.ToUniversalTime();
        row.CreatedBy = record.CreatedBy;
        return row;
    }

    private DatacenterRecord Read(EndpointRow row) => new()
    {
        Id = row.Id,
        Name = row.Name,
        Kind = row.Kind,
        Number = row.Number,
        Description = row.Description,
        ApiUrl = row.ApiUrl,
        TokenId = row.TokenId,
        TokenSecret = Secret(row),
        VerifyTls = row.VerifyTls,
        TlsFingerprint = row.TlsFingerprint,
        FallbackUrls = row.FallbackUrls,
        TlsCaCertificate = row.TlsCaCertificate,
        Protection = row.Protection,
        Color = row.Color,
        BackupDefaults = new BackupDefaultsDto { Storage = row.BackupStorage, Mode = row.BackupMode, Compression = row.BackupCompression },
        HealthThresholds = new HealthThresholdsDto { RamWarningPercent = row.RamWarningPercent, RamCriticalPercent = row.RamCriticalPercent },
        CreatedAt = row.CreatedAt,
        UpdatedAt = row.UpdatedAt,
        CreatedBy = row.CreatedBy
    };
}
