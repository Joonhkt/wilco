using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Validation;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     Resource pools of a datacenter ("Pools" tab): list, create, edit (comment, storages, VMs), delete an empty
///     pool. Writes through the writer client (arming veto), audited on success and failure; VMs added or removed go through
///     the "VM pool" action (code 61, one entry per VM).
/// </summary>
public interface IPoolsService
{
    Task<ResourcePoolsDto> GetAsync(string datacenterId, CancellationToken ct);

    /// <summary>Creates (<paramref name="id" /> null) or edits a pool; returns the list read again.</summary>
    Task<ResourcePoolsDto> SaveAsync(string datacenterId, string? id, PoolRequest request, AppUser user, CancellationToken ct);

    /// <summary>Deletes an empty pool, its name typed again; a pool with members is refused (Proxmox refuses it too).</summary>
    Task<ResourcePoolsDto> DeleteAsync(string datacenterId, string id, string? confirm, AppUser user, CancellationToken ct);
}

internal sealed class PoolsService(
    IInventoryService inventory,
    IProxmoxClientFactory clients,
    IAuditService audit,
    IGuestOperationsService guests,
    IRightsService rights,
    ILogger<PoolsService> logger) : IPoolsService
{
    public async Task<ResourcePoolsDto> GetAsync(string datacenterId, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var storagesTask = inventory.GetStoragesAsync(datacenter, ct);
        var pools = await ReadAsync(clients.CreateReader(datacenter), ct);
        return new ResourcePoolsDto
        {
            Pools = pools,
            Storages = [.. (await storagesTask).Select(s => s.Storage).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)]
        };
    }

    public async Task<ResourcePoolsDto> SaveAsync(string datacenterId, string? id, PoolRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var isCreate = id is null;
        request = request with { Id = (id ?? request.Id).Trim(), Comment = request.Comment?.Trim() };
        if (ProxmoxValidator.Pool(request, isCreate) is { } invalid)
            throw ApiException.Validation(invalid);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var pools = await ReadAsync(clients.CreateReader(datacenter), ct, sure: request.Id);
        var current = pools.FirstOrDefault(p => p.Id == request.Id);
        if (isCreate && current is not null)
            throw ApiException.Conflict(F(Messages.ClusterConfig_Exists, request.Id));
        if (!isCreate && current is null)
            throw ApiException.NotFound(F(Messages.Pools_NotFound, request.Id));
        var changes = PoolRules.Changes(current, request);
        var storages = (await inventory.GetStoragesAsync(datacenter, ct)).Select(s => s.Storage).ToHashSet(StringComparer.Ordinal);
        if (changes.StoragesAdded.Any(s => !storages.Contains(s)))
            throw ApiException.Validation(Messages.Validation_StorageId);
        var known = (await inventory.GetGuestsAsync(datacenter, ct)).Select(g => g.VmId).ToHashSet();
        if (changes.Added.FirstOrDefault(v => !known.Contains(v)) is var unknown and > 0)
            throw ApiException.Validation(F(Messages.Pools_UnknownVm, unknown));

        var path = $"pools/{Uri.EscapeDataString(request.Id)}";
        var details = Details(request, changes);
        if (isCreate)
        {
            var form = new Dictionary<string, string?> { ["poolid"] = request.Id };
            if (request.Comment is { Length: > 0 } comment)
                form["comment"] = comment;
            await WriteAsync(datacenter, user, AuditActions.PoolCreate, request.Id, details, async writer =>
            {
                await CreateAsync(clients.CreateReader(datacenter), writer, rights, datacenterId, form, ct);
                await StoragesAsync(writer, path, changes, ct);
            });
        }
        else if (changes.CommentChanged || changes.StoragesAdded.Count > 0 || changes.StoragesRemoved.Count > 0)
        {
            await WriteAsync(datacenter, user, AuditActions.PoolUpdate, request.Id, details, async writer =>
            {
                if (changes.CommentChanged)
                    await writer.PutAsync(path, new Dictionary<string, string?> { ["comment"] = request.Comment ?? "" }, ct);
                await StoragesAsync(writer, path, changes, ct);
            });
        }

        // VMs: the "VM pool" action (61), which moves in one call a VM coming from another pool, audited on each VM.
        foreach (var vmId in changes.Added)
            await guests.SetPoolAsync(datacenterId, vmId, request.Id, user, ct);
        foreach (var vmId in changes.Removed)
            await guests.SetPoolAsync(datacenterId, vmId, "", user, ct);
        return await GetAsync(datacenterId, ct);
    }

    public async Task<ResourcePoolsDto> DeleteAsync(string datacenterId, string id, string? confirm, AppUser user, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var pool = (await ReadAsync(clients.CreateReader(datacenter), ct, sure: id)).FirstOrDefault(p => p.Id == id)
                   ?? throw ApiException.NotFound(F(Messages.Pools_NotFound, id));
        if (!ConfirmNameRules.Matches(confirm, id))
            throw ApiException.ConfirmationRequired(F(Messages.ClusterConfig_ConfirmName, id));
        if (!PoolRules.IsEmpty(pool))
            throw ApiException.InvalidState(F(Messages.Pools_NotEmpty, id));
        await WriteAsync(datacenter, user, AuditActions.PoolDelete, id, $"pools/{id}{(pool.Comment is { } c ? $" ({c})" : "")}",
            writer => writer.DeleteAsync($"pools/{Uri.EscapeDataString(id)}", ct: ct));
        // Deleted: what was given on it goes too, even if the request is cut.
        await rights.SuspendPoolAsync(datacenterId, id, CancellationToken.None);
        return await GetAsync(datacenterId, ct);
    }

    /// <summary>
    ///     Creates the pool of this form, which gets nothing from a former one of its name deleted outside wilco. The rights of that one are
    ///     suspended before when Proxmox says that no pool has the name, so that nothing can fail in between; otherwise (a pool that the token may
    ///     not see) as soon as Proxmox has created it.
    /// </summary>
    internal static async Task CreateAsync(ProxmoxClient reader, ProxmoxClient writer, IRightsService rights, string datacenterId, Dictionary<string, string?> form,
        CancellationToken ct)
    {
        var pool = form["poolid"]!;
        var absent = false;
        try
        {
            await reader.GetAsync<JsonElement>($"pools/{Uri.EscapeDataString(pool)}", ct: ct);
        }
        catch (ProxmoxApiException ex)
        {
            // "pool 'labo' does not exist"; a refusal does not say it.
            absent = ex.Message.Contains("does not exist", StringComparison.OrdinalIgnoreCase);
        }

        if (absent)
            await rights.SuspendPoolAsync(datacenterId, pool, ct);
        await writer.PostAsync("pools", form, ct);
        if (!absent)
            await rights.SuspendPoolAsync(datacenterId, pool, CancellationToken.None);
    }

    /// <summary>Storages added, then removed (delete=1), in two calls at most.</summary>
    private static async Task StoragesAsync(ProxmoxClient writer, string path, PoolChanges changes, CancellationToken ct)
    {
        if (changes.StoragesAdded.Count > 0)
            await writer.PutAsync(path, new Dictionary<string, string?> { ["storage"] = string.Join(',', changes.StoragesAdded) }, ct);
        if (changes.StoragesRemoved.Count > 0)
            await writer.PutAsync(path, new Dictionary<string, string?> { ["storage"] = string.Join(',', changes.StoragesRemoved), ["delete"] = "1" }, ct);
    }

    /// <summary>Pools of the datacenter: GET /pools (members included since PVE 8.1), otherwise each pool read again (GET /pools/{poolid}).</summary>
    /// <remarks><paramref name="sure" />: pool about to be changed or deleted; if it cannot be read it is an error, never an empty pool.</remarks>
    private async Task<IReadOnlyList<ResourcePoolDto>> ReadAsync(ProxmoxClient reader, CancellationToken ct, string? sure = null)
    {
        var list = await reader.GetAsync<List<PvePool>>("pools", ct: ct);
        var pools = new List<ResourcePoolDto>();
        foreach (var pool in list.Where(p => !string.IsNullOrEmpty(p.Poolid)).OrderBy(p => p.Poolid, StringComparer.Ordinal))
        {
            var full = pool;
            if (pool.Members is null)
            {
                try
                {
                    full = await reader.GetAsync<PvePool>($"pools/{Uri.EscapeDataString(pool.Poolid!)}", ct: ct);
                }
                catch (ApiException ex) when (pool.Poolid != sure)
                {
                    logger.LogInformation("Pool {Pool} illisible : {Message}", pool.Poolid, ex.Message);
                }
            }

            pools.Add(PoolParsers.Pool(pool.Poolid!, full with { Comment = full.Comment ?? pool.Comment }));
        }

        return pools;
    }

    /// <summary>Log: what is written (comment, storages, VMs added and removed).</summary>
    private static string Details(PoolRequest request, PoolChanges changes) =>
        string.Join(Words.Semicolon, new[]
        {
            changes.CommentChanged ? $"comment={request.Comment}" : null,
            changes.StoragesAdded.Count > 0 ? $"storage+={string.Join(',', changes.StoragesAdded)}" : null,
            changes.StoragesRemoved.Count > 0 ? $"storage-={string.Join(',', changes.StoragesRemoved)}" : null,
            changes.Added.Count > 0 ? $"vms+={string.Join(',', changes.Added)}" : null,
            changes.Removed.Count > 0 ? $"vms-={string.Join(',', changes.Removed)}" : null
        }.OfType<string>());

    private async Task WriteAsync(DatacenterRecord datacenter, AppUser user, string action, string entityName, string details, Func<ProxmoxClient, Task> write)
    {
        var context = new AuditContext { EntityName = entityName, Datacenter = datacenter, Details = details };
        try
        {
            await write(clients.CreateWriter(datacenter, user));
        }
        catch (ApiException ex)
        {
            await audit.LogAsync(user, action, AuditEntityTypes.Datacenter, datacenter.Id, context.Failed(ex.Message));
            throw;
        }
        finally
        {
            inventory.Invalidate(datacenter.Id);
        }

        await audit.LogAsync(user, action, AuditEntityTypes.Datacenter, datacenter.Id, context);
    }
}
