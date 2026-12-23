using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Services;

/// <summary>
///     Lab: S, M, L sizes of a single VM (Settings), and access to Linux VMs: the cloud-init account from the Settings, the team keys
///     ticked by default and the personal keys (added and removed by the person, each change audited).
/// </summary>
internal sealed partial class LaboService
{
    public async Task<LaboSshKeyDto> AddKeyAsync(LaboSshKeyRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (CloudInitRules.PersonalKeyRefusal(request.Line) is { } error)
            throw ApiException.Validation(error);
        var key = CloudInitRules.ParseKey(request.Line)!;
        await using var db = await contexts.CreateDbContextAsync(ct);
        if (await db.LaboSshKeys.AnyAsync(k => k.OwnerId == user.Id && k.Fingerprint == key.Fingerprint, ct))
            throw ApiException.Conflict(Messages.CloudInit_KeyExists);
        // All of a person's keys go into "sshkeys" of each Linux VM created: without a cap, the value ends up refused by Proxmox.
        var max = (int)appSettings.GetInteger(Entities.Settings.LaboSettings.MaxPersonalKeys);
        if (LaboRules.TooManyKeys(await db.LaboSshKeys.CountAsync(k => k.OwnerId == user.Id, ct), max))
            throw ApiException.Validation(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Labo_Error_TooManyKeys, max));
        var row = new LaboSshKeyRow { OwnerId = user.Id, Name = key.Name, Line = key.Line, Fingerprint = key.Fingerprint, AddedAt = time.GetUtcNow() };
        db.LaboSshKeys.Add(row);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
        {
            // Double click: the same key added at the same moment by another request.
            throw ApiException.Conflict(Messages.CloudInit_KeyExists);
        }

        await AuditKeyAsync(user, AuditDetail.Of(nameof(Messages.AuditText_Labo_KeyAdded), key.Name, key.Fingerprint));
        return ToDto(row);
    }

    public async Task DeleteKeyAsync(long id, AppUser user, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.LaboSshKeys.FirstOrDefaultAsync(k => k.Id == id && k.OwnerId == user.Id, ct) ?? throw ApiException.NotFound(Messages.Error_SshKey_NotFound);
        db.LaboSshKeys.Remove(row);
        await db.SaveChangesAsync(ct);
        await AuditKeyAsync(user, AuditDetail.Of(nameof(Messages.AuditText_Labo_KeyRemoved), row.Name, row.Fingerprint));
    }

    public async Task<IReadOnlyList<LaboSshKeyDto>> ListKeysAsync(string ownerId, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return (await KeysAsync(db, ownerId, ct)).Mine;
    }

    /// <summary>S, M, L sizes of a single VM, read from the Settings.</summary>
    private IReadOnlyList<LaboSizeDto> Sizes() => LaboRules.Sizes(
        (int)appSettings.GetInteger(LaboSettings.SmallCores), (int)appSettings.GetInteger(LaboSettings.SmallMemoryGb),
        (int)appSettings.GetInteger(LaboSettings.MediumCores), (int)appSettings.GetInteger(LaboSettings.MediumMemoryGb),
        (int)appSettings.GetInteger(LaboSettings.LargeCores), (int)appSettings.GetInteger(LaboSettings.LargeMemoryGb));

    /// <summary>Account created in Linux VMs: the one cloud-init offers (Settings).</summary>
    private string LinuxUser() => appSettings.GetText(NouvelleVmSettings.CloudInitUser);

    /// <summary>My keys and the names of the team keys ticked by default, for the lab dashboard.</summary>
    private static async Task<(IReadOnlyList<LaboSshKeyDto> Mine, IReadOnlyList<string> Team)> KeysAsync(WilcoDbContext db, string ownerId, CancellationToken ct)
    {
        var mine = await db.LaboSshKeys.AsNoTracking().Where(k => k.OwnerId == ownerId).OrderBy(k => k.AddedAt).ToListAsync(ct);
        var team = await db.CloudInitKeys.AsNoTracking().Where(k => k.Default).OrderBy(k => k.Name).Select(k => k.Name).ToListAsync(ct);
        return ([.. mine.Select(ToDto)], team);
    }

    /// <summary>
    ///     Lines placed in a person's Linux VM: the team keys ticked by default then their own (except those unticked for
    ///     this environment), without duplicates.
    /// </summary>
    private async Task<IReadOnlyList<string>> KeyLinesAsync(string ownerId, IReadOnlyCollection<string> excluded, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var team = await db.CloudInitKeys.AsNoTracking().Where(k => k.Default).OrderBy(k => k.Name).Select(k => new { k.Fingerprint, k.Line }).ToListAsync(ct);
        var mine = (await db.LaboSshKeys.AsNoTracking().Where(k => k.OwnerId == ownerId).OrderBy(k => k.AddedAt).Select(k => new { k.Fingerprint, k.Line })
            .ToListAsync(ct)).Where(k => !excluded.Contains(k.Fingerprint)).ToList();
        return [.. team.Concat(mine).DistinctBy(k => k.Fingerprint).Select(k => k.Line)];
    }

    private Task AuditKeyAsync(AppUser user, AuditDetail details) =>
        audit.LogAsync(user, AuditActions.PersonalSshKey, AuditEntityTypes.Setting, "labo-ssh", new AuditContext { EntityName = "Mes clés SSH", Detail = details });

    private static LaboSshKeyDto ToDto(LaboSshKeyRow row) => new()
    {
        Id = row.Id, Name = row.Name, Fingerprint = row.Fingerprint, AddedAt = row.AddedAt, Type = CloudInitRules.ParseKey(row.Line)?.Type ?? "", Line = row.Line,
        Bits = CloudInitRules.RsaBits(row.Line)
    };
}
