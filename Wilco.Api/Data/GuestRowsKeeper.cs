using Microsoft.EntityFrameworkCore;
using Wilco.Api.Services;

namespace Wilco.Api.Data;

/// <summary>
///     Database rows kept per VM number, forgotten when the VM of the number ends (<see cref="GuestLives" />): a new
///     VM that takes the number inherits neither the environment and role stored for the former one, nor its still open vulnerabilities, nor the
///     ports seen in its services, nor its Docker connection (address, account, retained host key), its applied compose.yaml files or its images
///     from before an update. Only what was noted before the end is forgotten. Fixed vulnerabilities stay in the report history (name of
///     the former VM); the audit log and the task archive are never touched.
/// </summary>
internal sealed class GuestRowsKeeper(IDbContextFactory<WilcoDbContext> contexts, ILogger<GuestRowsKeeper> logger) : IGuestStateKeeper
{
    public async Task ForgetGuestsAsync(string datacenterId, IReadOnlyCollection<int> vmIds, DateTimeOffset before, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(vmIds);
        var ids = vmIds.ToList();
        if (ids.Count == 0)
            return;
        await using var db = await contexts.CreateDbContextAsync(ct);
        var removed = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["environnement et rôle"] = await db.ServerClasses.Where(r => r.DatacenterId == datacenterId && ids.Contains(r.VmId) && r.UpdatedAt < before)
                .ExecuteDeleteAsync(ct),
            // Still open vulnerability of an ended VM: never "fixed" (the new VM, once read, would have marked it fixed or kept it under its date).
            ["failles ouvertes"] = await db.VulnerabilityFindings
                .Where(r => r.DatacenterId == datacenterId && ids.Contains(r.VmId) && r.FixedAt == null && r.FirstSeen < before).ExecuteDeleteAsync(ct),
            ["ports des services"] = await db.GuestServicePorts.Where(r => r.DatacenterId == datacenterId && ids.Contains(r.VmId) && r.FirstSeen < before)
                .ExecuteDeleteAsync(ct),
            ["connexion Docker"] = await db.DockerHosts.Where(r => r.DatacenterId == datacenterId && ids.Contains(r.VmId) && r.CreatedAt < before)
                .ExecuteDeleteAsync(ct),
            ["compose Docker"] = await db.DockerComposes.Where(r => r.DatacenterId == datacenterId && ids.Contains(r.VmId) && r.AppliedAt < before)
                .ExecuteDeleteAsync(ct),
            ["images Docker d'avant"] = await db.DockerPreviousImages
                .Where(r => r.DatacenterId == datacenterId && ids.Contains(r.VmId) && r.SavedAt < before).ExecuteDeleteAsync(ct)
        };
        Log(datacenterId, string.Join(", ", ids), "VM supprimée ou remplacée", removed);
    }

    /// <summary>
    ///     Numbers absent from the inventory, forgotten; only those of VMs (positive numbers): a node is stored under a negative number
    ///     (<see cref="Entities.Services.HostSoftwareRules.NodeKey" />), never in the VM inventory (otherwise 738 open vulnerabilities of the nodes
    ///     erased at each restart).
    /// </summary>
    public async Task RetainGuestsAsync(string datacenterId, IReadOnlySet<int> alive, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(alive);
        var ids = alive.ToList();
        await using var db = await contexts.CreateDbContextAsync(ct);
        var removed = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["environnement et rôle"] = await db.ServerClasses.Where(r => r.DatacenterId == datacenterId && r.VmId > 0 && !ids.Contains(r.VmId)).ExecuteDeleteAsync(ct),
            ["failles ouvertes"] = await db.VulnerabilityFindings.Where(r => r.DatacenterId == datacenterId && r.VmId > 0 && !ids.Contains(r.VmId) && r.FixedAt == null)
                .ExecuteDeleteAsync(ct),
            ["ports des services"] = await db.GuestServicePorts.Where(r => r.DatacenterId == datacenterId && r.VmId > 0 && !ids.Contains(r.VmId)).ExecuteDeleteAsync(ct),
            ["connexion Docker"] = await db.DockerHosts.Where(r => r.DatacenterId == datacenterId && r.VmId > 0 && !ids.Contains(r.VmId)).ExecuteDeleteAsync(ct),
            ["compose Docker"] = await db.DockerComposes.Where(r => r.DatacenterId == datacenterId && r.VmId > 0 && !ids.Contains(r.VmId)).ExecuteDeleteAsync(ct),
            ["images Docker d'avant"] = await db.DockerPreviousImages.Where(r => r.DatacenterId == datacenterId && r.VmId > 0 && !ids.Contains(r.VmId)).ExecuteDeleteAsync(ct)
        };
        Log(datacenterId, "absentes de l'inventaire", "VM absente de l'inventaire", removed);
    }

    public async Task<IReadOnlyCollection<int>> KeptGuestsAsync(string datacenterId, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.ServerClasses.Where(r => r.DatacenterId == datacenterId && r.VmId > 0).Select(r => r.VmId)
            .Union(db.VulnerabilityFindings.Where(r => r.DatacenterId == datacenterId && r.VmId > 0 && r.FixedAt == null).Select(r => r.VmId))
            .Union(db.GuestServicePorts.Where(r => r.DatacenterId == datacenterId && r.VmId > 0).Select(r => r.VmId))
            .Union(db.DockerHosts.Where(r => r.DatacenterId == datacenterId && r.VmId > 0).Select(r => r.VmId))
            .Union(db.DockerComposes.Where(r => r.DatacenterId == datacenterId && r.VmId > 0).Select(r => r.VmId))
            .Union(db.DockerPreviousImages.Where(r => r.DatacenterId == datacenterId && r.VmId > 0).Select(r => r.VmId))
            .ToListAsync(ct);
    }

    private void Log(string datacenterId, string vmIds, string reason, Dictionary<string, int> removed)
    {
        var done = removed.Where(r => r.Value > 0).Select(r => $"{r.Key} ({r.Value})").ToList();
        if (done.Count > 0)
            logger.LogWarning("VM {VmIds} de {Datacenter} : {Removed} oubliés ({Reason})", vmIds, datacenterId, string.Join(", ", done), reason);
    }
}
