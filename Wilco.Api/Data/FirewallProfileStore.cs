using System.Text.Json;
using Entities.Models;
using Entities.Services;
using Wilco.Api.Auth;
using Wilco.Api.Services;
using Microsoft.EntityFrameworkCore;

namespace Wilco.Api.Data;

/// <summary>Firewall profiles and their applications in the database (requests already validated by the service).</summary>
internal interface IFirewallProfileStore : IGuestStateKeeper
{
    Task<IReadOnlyList<FirewallProfileDto>> ListAsync(CancellationToken ct);
    Task<FirewallProfileDto?> GetAsync(string key, CancellationToken ct);

    /// <summary>Creates a profile under a free key taken from its name.</summary>
    Task<FirewallProfileDto> CreateAsync(FirewallProfileRequest request, string? builtinKey, string by, CancellationToken ct);

    /// <summary>Replaces a profile, version +1; null if it does not exist.</summary>
    Task<FirewallProfileDto?> UpdateAsync(string key, FirewallProfileRequest request, string by, CancellationToken ct);

    /// <summary>Deletes a profile and its recorded applications (the rules stay in Proxmox); null if it did not exist.</summary>
    Task<FirewallProfileDto?> DeleteAsync(string key, AppUser user, CancellationToken ct);

    /// <summary>Seeds again the shipped templates that are missing, without touching those present (even edited); returns those added.</summary>
    Task<IReadOnlyList<FirewallProfileDto>> RestoreBuiltinsAsync(string by, CancellationToken ct);

    /// <summary>Applications of a profile (all if <paramref name="profileKey" /> is null).</summary>
    Task<IReadOnlyList<FirewallProfileApplicationDto>> ApplicationsAsync(string? profileKey, CancellationToken ct);

    /// <summary>Applications on these targets.</summary>
    Task<IReadOnlyList<FirewallProfileApplicationDto>> ApplicationsOfAsync(IReadOnlyCollection<string> targetIds, CancellationToken ct);

    /// <summary>Forgets all the applications of a gone target (deleted VM, node or datacenter); returns the profiles it carried.</summary>
    Task<IReadOnlyList<string>> RemoveTargetAsync(string targetId, CancellationToken ct);

    /// <summary>Forgets a single profile applied to a target ("Remove from this VM"); returns whether there was still a trace of it.</summary>
    Task<bool> ForgetAsync(string targetId, string profileKey, CancellationToken ct);

    /// <summary>Remembers that a profile was applied successfully (version, answers).</summary>
    Task RecordAsync(FirewallProfileTarget target, string profileKey, int version, IReadOnlyDictionary<string, string> values, string by, CancellationToken ct);
}

internal sealed class FirewallProfileStore(IDbContextFactory<WilcoDbContext> contexts, TimeProvider time, ILogger<FirewallProfileStore>? logger = null)
    : IFirewallProfileStore
{
    private static readonly JsonSerializerOptions _Json = new(JsonSerializerDefaults.Web);

    public async Task<IReadOnlyList<FirewallProfileDto>> ListAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await db.FirewallProfiles.AsNoTracking().ToListAsync(ct);
        var counts = (await db.FirewallProfileApplications.AsNoTracking().Select(a => a.ProfileKey).ToListAsync(ct))
            .GroupBy(k => k, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        return rows.Select(r => ToDto(r) with { TargetCount = counts.GetValueOrDefault(r.Key) })
            .OrderBy(p => p.BuiltinKey is null ? 1 : 0).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public async Task<FirewallProfileDto?> GetAsync(string key, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.FirewallProfiles.AsNoTracking().FirstOrDefaultAsync(p => p.Key == key, ct);
        if (row is null)
            return null;
        var count = await db.FirewallProfileApplications.CountAsync(a => a.ProfileKey == key, ct);
        return ToDto(row) with { TargetCount = count };
    }

    public async Task<FirewallProfileDto> CreateAsync(FirewallProfileRequest request, string? builtinKey, string by, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var taken = await db.FirewallProfiles.Select(p => p.Key).ToListAsync(ct);
        var row = new FirewallProfileRow { Key = FirewallProfileRules.Slug(request.Name, taken), Name = request.Name.Trim(), BuiltinKey = builtinKey };
        Fill(row, request, by, time.GetUtcNow());
        db.FirewallProfiles.Add(row);
        await db.SaveChangesAsync(ct);
        return ToDto(row);
    }

    public async Task<FirewallProfileDto?> UpdateAsync(string key, FirewallProfileRequest request, string by, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Counted by the database, which then holds the row: two saves at once never give the same version.
        if (await db.FirewallProfiles.Where(p => p.Key == key).ExecuteUpdateAsync(s => s.SetProperty(p => p.Version, p => p.Version + 1), ct) == 0)
            return null;
        var row = await db.FirewallProfiles.FirstAsync(p => p.Key == key, ct);
        Fill(row, request, by, time.GetUtcNow());
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return ToDto(row) with { TargetCount = await db.FirewallProfileApplications.CountAsync(a => a.ProfileKey == key, ct) };
    }

    public async Task<FirewallProfileDto?> DeleteAsync(string key, AppUser user, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.FirewallProfiles.FirstOrDefaultAsync(p => p.Key == key, ct);
        if (row is null)
            return null;
        // Bin: the profile and its applications to VMs, so that the restore finds "to update" again.
        var applications = await db.FirewallProfileApplications.Where(a => a.ProfileKey == key).ToListAsync(ct);
        TrashBin.Add(db, TrashKinds.FirewallProfile, row.Name, new FirewallProfileTrashSnapshot { Profile = row, Applications = applications }, user, time.GetUtcNow());
        db.FirewallProfiles.Remove(row);
        db.FirewallProfileApplications.RemoveRange(applications);
        await db.SaveChangesAsync(ct);
        return ToDto(row);
    }

    public async Task<IReadOnlyList<FirewallProfileDto>> RestoreBuiltinsAsync(string by, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await db.FirewallProfiles.Select(p => new { p.Key, p.BuiltinKey }).ToListAsync(ct);
        var present = rows.Select(r => r.BuiltinKey).Where(k => k is not null).ToHashSet(StringComparer.Ordinal);
        var taken = rows.Select(r => r.Key).ToList();
        var added = new List<FirewallProfileRow>();
        foreach (var builtin in FirewallProfileRules.Builtins().Where(b => !present.Contains(b.BuiltinKey!)))
        {
            var row = ToRow(builtin, by, time.GetUtcNow());
            // The template key may have been taken by a profile created by hand: a free key, the rule marker follows.
            row.Key = FirewallProfileRules.Slug(builtin.Key, taken);
            taken.Add(row.Key);
            added.Add(row);
        }

        db.FirewallProfiles.AddRange(added);
        await db.SaveChangesAsync(ct);
        return added.Select(ToDto).ToList();
    }

    public async Task<IReadOnlyList<FirewallProfileApplicationDto>> ApplicationsAsync(string? profileKey, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var query = db.FirewallProfileApplications.AsNoTracking();
        if (profileKey is not null)
            query = query.Where(a => a.ProfileKey == profileKey);
        return await ToDtosAsync(db, await query.ToListAsync(ct), ct);
    }

    public async Task<IReadOnlyList<FirewallProfileApplicationDto>> ApplicationsOfAsync(IReadOnlyCollection<string> targetIds, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var ids = targetIds.ToList();
        return await ToDtosAsync(db, await db.FirewallProfileApplications.AsNoTracking().Where(a => ids.Contains(a.TargetId)).ToListAsync(ct), ct);
    }

    public async Task<IReadOnlyList<string>> RemoveTargetAsync(string targetId, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await db.FirewallProfileApplications.Where(a => a.TargetId == targetId).ToListAsync(ct);
        db.FirewallProfileApplications.RemoveRange(rows);
        await db.SaveChangesAsync(ct);
        return rows.Select(r => r.ProfileKey).ToList();
    }

    public async Task<bool> ForgetAsync(string targetId, string profileKey, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await db.FirewallProfileApplications.Where(a => a.TargetId == targetId && a.ProfileKey == profileKey).ToListAsync(ct);
        db.FirewallProfileApplications.RemoveRange(rows);
        await db.SaveChangesAsync(ct);
        return rows.Count > 0;
    }

    /// <summary>
    ///     Ended VMs (<see cref="GuestLives" />): profiles applied before the end, on the former VM of the number, forgotten. Otherwise the new VM
    ///     showed them ticked and editing a profile would have pushed its rules there. The rules stay in Proxmox.
    /// </summary>
    public async Task ForgetGuestsAsync(string datacenterId, IReadOnlyCollection<int> vmIds, DateTimeOffset before, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(vmIds);
        var ids = vmIds.Select(id => (int?)id).ToList();
        var kind = nameof(FirewallTargetKind.Guest);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await db.FirewallProfileApplications
            .Where(a => a.TargetKind == kind && a.DatacenterId == datacenterId && ids.Contains(a.VmId) && a.AppliedAt < before).ToListAsync(ct);
        await RemoveAsync(db, rows, "VM supprimée ou remplacée", ct);
    }

    /// <summary>Profiles applied to numbers absent from the inventory (VMs deleted outside wilco, wilco stopped), forgotten.</summary>
    public async Task RetainGuestsAsync(string datacenterId, IReadOnlySet<int> alive, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(alive);
        var kind = nameof(FirewallTargetKind.Guest);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = (await db.FirewallProfileApplications.Where(a => a.TargetKind == kind && a.DatacenterId == datacenterId).ToListAsync(ct))
            .Where(a => a.VmId is not { } vmId || (GuestLifeRules.IsGuest(vmId) && !alive.Contains(vmId))).ToList();
        await RemoveAsync(db, rows, "VM absente de l'inventaire", ct);
    }

    public async Task<IReadOnlyCollection<int>> KeptGuestsAsync(string datacenterId, CancellationToken ct)
    {
        var kind = nameof(FirewallTargetKind.Guest);
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.FirewallProfileApplications.Where(a => a.TargetKind == kind && a.DatacenterId == datacenterId && a.VmId != null).Select(a => a.VmId!.Value)
            .Distinct().ToListAsync(ct);
    }

    private async Task RemoveAsync(WilcoDbContext db, List<FirewallProfileApplicationRow> rows, string reason, CancellationToken ct)
    {
        if (rows.Count == 0)
            return;
        db.FirewallProfileApplications.RemoveRange(rows);
        await db.SaveChangesAsync(ct);
        foreach (var row in rows)
            logger?.LogWarning("Profil de pare-feu {Profile} oublié sur {Target} ({Reason}, posé le {AppliedAt:u})", row.ProfileKey, row.TargetId, reason, row.AppliedAt);
    }

    public async Task RecordAsync(FirewallProfileTarget target, string profileKey, int version, IReadOnlyDictionary<string, string> values, string by,
        CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var id = $"{target.Id}|{profileKey}";
        var row = await db.FirewallProfileApplications.FirstOrDefaultAsync(a => a.Id == id, ct);
        if (row is null)
        {
            row = new FirewallProfileApplicationRow
            {
                Id = id, TargetId = target.Id, TargetKind = target.Kind.ToString(), DatacenterId = target.DatacenterId, VmId = target.VmId, Node = target.Node,
                ProfileKey = profileKey
            };
            db.FirewallProfileApplications.Add(row);
        }

        row.AppliedVersion = version;
        row.ValuesJson = JsonSerializer.Serialize(values, _Json);
        row.AppliedAt = time.GetUtcNow();
        row.AppliedBy = by;
        await db.SaveChangesAsync(ct);
    }

    private static async Task<IReadOnlyList<FirewallProfileApplicationDto>> ToDtosAsync(WilcoDbContext db, List<FirewallProfileApplicationRow> rows, CancellationToken ct)
    {
        var keys = rows.Select(r => r.ProfileKey).Distinct().ToList();
        var versions = await db.FirewallProfiles.AsNoTracking().Where(p => keys.Contains(p.Key)).ToDictionaryAsync(p => p.Key, p => p.Version, ct);
        return rows.Select(r => new FirewallProfileApplicationDto
        {
            Target = new FirewallProfileTarget
            {
                Kind = Enum.TryParse<FirewallTargetKind>(r.TargetKind, out var kind) ? kind : FirewallTargetKind.Guest, DatacenterId = r.DatacenterId,
                VmId = r.VmId, Node = r.Node
            },
            ProfileKey = r.ProfileKey, AppliedVersion = r.AppliedVersion, AppliedAt = r.AppliedAt,
            Values = JsonSerializer.Deserialize<Dictionary<string, string>>(r.ValuesJson, _Json) ?? [],
            Outdated = versions.TryGetValue(r.ProfileKey, out var version) && version > r.AppliedVersion
        }).ToList();
    }

    private static void Fill(FirewallProfileRow row, FirewallProfileRequest request, string by, DateTimeOffset now)
    {
        row.Name = request.Name.Trim();
        row.Description = TextRules.NullIfBlank(request.Description);
        row.PolicyIn = request.PolicyIn;
        row.PolicyOut = request.PolicyOut;
        row.EnableFirewall = request.EnableFirewall;
        row.RulesJson = JsonSerializer.Serialize(request.Rules, _Json);
        row.VariablesJson = JsonSerializer.Serialize(request.Variables, _Json);
        row.UpdatedAt = now;
        row.UpdatedBy = by;
    }

    /// <summary>Row of a shipped template (seed of the migration and "Restore templates").</summary>
    internal static FirewallProfileRow ToRow(FirewallProfileDto profile, string by, DateTimeOffset now)
    {
        var row = new FirewallProfileRow { Key = profile.Key, Name = profile.Name, BuiltinKey = profile.BuiltinKey, Version = 1 };
        Fill(row, new FirewallProfileRequest
        {
            Name = profile.Name, Description = profile.Description, PolicyIn = profile.PolicyIn, PolicyOut = profile.PolicyOut,
            EnableFirewall = profile.EnableFirewall, Rules = profile.Rules, Variables = profile.Variables
        }, by, now);
        return row;
    }

    internal static FirewallProfileDto ToDto(FirewallProfileRow row) => new()
    {
        Key = row.Key, Name = row.Name, Description = row.Description, BuiltinKey = row.BuiltinKey, Version = row.Version, PolicyIn = row.PolicyIn,
        PolicyOut = row.PolicyOut, EnableFirewall = row.EnableFirewall, UpdatedAt = row.UpdatedAt, UpdatedBy = row.UpdatedBy,
        Rules = JsonSerializer.Deserialize<List<FirewallProfileRuleDto>>(row.RulesJson, _Json) ?? [],
        Variables = JsonSerializer.Deserialize<List<FirewallProfileVariableDto>>(row.VariablesJson, _Json) ?? []
    };
}
