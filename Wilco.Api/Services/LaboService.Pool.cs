using Wilco.Connecteur.Proxmox;
using System.Text.Json;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>Lab: Proxmox pool (creation, VMs of the pool) and cluster capacity seen by the safeguards.</summary>
internal sealed partial class LaboService
{
    private const long Mib = 1024 * 1024;

    public async Task<LaboPoolDto> GetPoolAsync(AppUser user, EffectiveAccessDto access, CancellationToken ct)
    {
        var settings = await GetSettingsAsync(ct);
        if (settings.DatacenterId is null)
            return new LaboPoolDto { Pool = settings.Pool };

        var datacenter = await inventory.GetDatacenterAsync(settings.DatacenterId, ct);
        if (!LaboAccessRules.CanUse(access.Grants, datacenter.Id))
            return new LaboPoolDto { Pool = settings.Pool };
        var live = await LiveGuestsAsync(datacenter, ct);
        await using var db = await contexts.CreateDbContextAsync(ct);
        // Environments of this datacenter only: a VMID designates the same VM only within its datacenter.
        var envs = (await db.LaboEnvironments.AsNoTracking().Where(e => e.DatacenterId == datacenter.Id).ToListAsync(ct))
            .ToDictionary(e => e.Id, StringComparer.Ordinal);
        var labo = (await db.LaboVms.AsNoTracking().ToListAsync(ct))
            .Where(v => envs.ContainsKey(v.EnvironmentId) && live.TryGetValue(v.VmId, out var g) && !g.IsTemplate && string.Equals(g.Name, v.Name, StringComparison.Ordinal))
            .GroupBy(v => v.VmId).ToDictionary(g => g.Key, g => g.First());
        var owner = OwnerOf(user, access);
        var admin = IsAdmin(access);

        // The VMs of the pool, and those of the environments that may have been taken out of the pool by hand: nothing of the lab escapes the list.
        var vms = live.Values.Where(g => !g.IsTemplate && (string.Equals(g.Pool, settings.Pool, StringComparison.Ordinal) || labo.ContainsKey(g.VmId)))
            .Select(g =>
            {
                var env = labo.TryGetValue(g.VmId, out var row) ? envs.GetValueOrDefault(row.EnvironmentId) : null;
                var mine = env is not null && env.OwnerId == owner;
                var open = mine || admin;
                return new LaboPoolVmDto
                {
                    VmId = open ? g.VmId : 0,
                    DatacenterId = admin ? datacenter.Id : null,
                    Name = g.Name,
                    Status = g.Status,
                    Node = g.Node,
                    MemTotal = g.MemTotal,
                    EnvironmentId = env is not null && open ? env.Id : null,
                    EnvironmentName = env?.Name,
                    DeployedBy = env?.OwnerName ?? "",
                    ExpiresAt = env?.ExpiresAt,
                    DeleteAt = env is null ? null : LaboLifetime.DeleteAt(env.ExpiresAt, env.ExpiredNoticeAt, settings.GraceDays),
                    Mine = mine,
                    Shared = env is null
                };
            })
            .OrderByDescending(v => v.Mine).ThenBy(v => v.Shared).ThenBy(v => v.DeployedBy, StringComparer.CurrentCulture)
            .ThenBy(v => v.EnvironmentName, StringComparer.Ordinal).ThenBy(v => v.Name, StringComparer.Ordinal)
            .ToList();
        return new LaboPoolDto { Configured = true, Pool = settings.Pool, Datacenter = datacenter.ToRef(), Vms = vms };
    }

    public async Task<LaboCapacityDto?> GetCapacityAsync(EffectiveAccessDto access, CancellationToken ct)
    {
        var settings = await GetSettingsAsync(ct);
        if (settings.DatacenterId is null)
            return null;
        var datacenter = await inventory.GetDatacenterAsync(settings.DatacenterId, ct);
        if (CapacityFor(new LaboCapacityDto(), access, datacenter.Id) is null)
            return null;
        var live = await LiveGuestsAsync(datacenter, ct);
        return CapacityFor(await CapacityAsync(datacenter, settings, await RetainedTemplatesAsync(settings, ct, live), live, ct), access, datacenter.Id);
    }

    /// <summary>
    ///     Capacity seen by the safeguard: RAM of the nodes, RAM of the stopped lab VMs (taken up again on start), RAM of the creations not yet
    ///     cloned, RAM reserved by the lab, and where each template can be cloned.
    /// </summary>
    private async Task<LaboCapacityDto> CapacityAsync(DatacenterRecord datacenter, LaboSettingsDto settings, IReadOnlyList<TemplateInfo> templates,
        IReadOnlyDictionary<int, GuestSummary> live, CancellationToken ct)
    {
        IReadOnlyList<NodeSummary> nodes;
        try
        {
            nodes = await inventory.GetNodesAsync(datacenter, ct);
        }
        catch (ApiException ex)
        {
            logger.LogWarning("Nœuds du labo illisibles : {Message}", ex.Message);
            nodes = [];
        }

        await using var db = await contexts.CreateDbContextAsync(ct);
        var envs = await db.LaboEnvironments.AsNoTracking().Where(e => e.DatacenterId == datacenter.Id).ToListAsync(ct);
        var vms = await db.LaboVms.AsNoTracking().ToListAsync(ct);
        var stopped = new Dictionary<string, long>(StringComparer.Ordinal);
        long pending = 0;
        foreach (var env in envs)
        {
            var ours = Ours(vms.Where(v => v.EnvironmentId == env.Id).ToList(), live);
            foreach (var guest in ours.Select(v => live[v.VmId]).Where(g => !g.IsRunning))
                stopped[guest.Node] = stopped.GetValueOrDefault(guest.Node) + guest.MemTotal / Mib;
            if (env.State == LaboState.Creating)
                pending += Math.Max(0, env.MemoryMb - ours.Sum(v => live[v.VmId].MemTotal / Mib));
        }

        var unavailable = await maintenances.UnavailableTargetsAsync(datacenter, "", ct);

        // Full clone to a local storage: the clone can only go to the template's node.
        var anywhere = settings.LinkedClone || settings.Storage is null
                       || (await StoragesAsync(datacenter, ct)).Any(s => s.Storage == settings.Storage && s.Shared);
        return new LaboCapacityDto
        {
            ClusterRamMaxPercent = settings.ClusterRamMaxPercent,
            NodeRamMaxPercent = settings.NodeRamMaxPercent,
            LaboRamMaxMb = settings.LaboRamMaxGb * 1024L,
            LaboReservedMb = envs.Sum(e => e.MemoryMb),
            PendingMb = pending,
            Nodes = nodes.OrderBy(n => n.Name, StringComparer.Ordinal).Select(n => new LaboCapacityNodeDto
            {
                Name = n.Name, Online = n.Online, MemUsedMb = n.MemUsed / Mib, MemTotalMb = n.MemTotal / Mib, LaboStoppedMb = stopped.GetValueOrDefault(n.Name),
                Maintenance = unavailable.GetValueOrDefault(n.Name)
            }).ToList(),
            Templates = templates.Where(t => t.Dto.Present).Select(t => new LaboCapacityTemplateDto
            {
                VmId = t.Dto.VmId, Name = t.Dto.Name, Node = t.Dto.Node, MemoryMb = t.Dto.MemoryMb, SharedStorage = t.SharedStorage && anywhere
            }).ToList()
        };
    }

    /// <summary>
    ///     Creates the lab's Proxmox pool if it is missing (write client: arming veto, audit); true if it was created. The pool is read
    ///     directly (GET /pools/{poolid}) and not searched in GET /pools: that list is filtered by Pool.Audit, without error, and a pool
    ///     the token does not see would be absent from it. If Proxmox answers the creation that the pool already exists (pool present but unreadable
    ///     by the token), it is considered existing: the settings are saved anyway.
    /// </summary>
    private async Task<bool> EnsurePoolAsync(DatacenterRecord datacenter, string pool, AppUser user, CancellationToken ct)
    {
        try
        {
            await clients.CreateReader(datacenter).GetAsync<JsonElement>($"pools/{Uri.EscapeDataString(pool)}", ct: ct);
            return false;
        }
        catch (ProxmoxApiException ex)
        {
            // "pool 'labo' does not exist" (500), or refusal (403, Pool.Audit missing): the creation will decide.
            logger.LogInformation("Labo sur {Datacenter} : pool {Pool} illisible ({Message}), création tentée", datacenter.Name, pool, ex.Message);
        }

        try
        {
            await PoolsService.CreateAsync(clients.CreateReader(datacenter), clients.CreateWriter(datacenter, user), rights, datacenter.Id,
                new Dictionary<string, string?> { ["poolid"] = pool, ["comment"] = $"Labo {AppIdentity.Name} (environnements de test)" }, ct);
        }
        catch (ApiException ex) when (ProxmoxErrorParser.IsAlreadyExists(ex.Message))
        {
            logger.LogWarning("Labo sur {Datacenter} : le pool {Pool} existe mais le jeton ne le voit pas (Pool.Audit manquant sur /pool/{Pool} ?) : {Message}",
                datacenter.Name, pool, pool, ex.Message);
            return false;
        }
        catch (ApiException ex)
        {
            await audit.LogAsync(user, AuditActions.LaboSettings, AuditEntityTypes.Datacenter, datacenter.Id, new AuditContext
            {
                EntityName = datacenter.Name, Datacenter = datacenter, Success = false, Detail = AuditDetail.Of(nameof(Messages.AuditText_Labo_PoolFailed), pool, ex.Message)
            });
            throw;
        }

        inventory.Invalidate(datacenter.Id);
        await audit.LogAsync(user, AuditActions.LaboSettings, AuditEntityTypes.Datacenter, datacenter.Id, new AuditContext
        {
            EntityName = datacenter.Name, Datacenter = datacenter, Detail = AuditDetail.Of(nameof(Messages.AuditText_Labo_PoolCreatedInPve), pool)
        });
        return true;
    }
}
