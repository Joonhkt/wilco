using System.Text.Json;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>CPU type of a VM: the best one common to the hosts of the datacenter (<see cref="CpuTypeRules" />).</summary>
public interface ICpuTypeService
{
    /// <summary>
    ///     Processor of each host (model, flags, accepted types), kept for the time set in Settings, then the best common type and
    ///     those that work everywhere. Never a failure: an unreadable host keeps the default type.
    /// </summary>
    Task<CpuChoiceDto> GetAsync(DatacenterRecord datacenter, CancellationToken ct);
}

/// <summary>Reads GET /nodes/{node}/status (cpuinfo) and GET /nodes/{node}/capabilities/qemu/cpu of each online node, in parallel.</summary>
internal sealed class CpuTypeService(
    IInventoryService inventory,
    IProxmoxClientFactory clients,
    ISettingsService settings,
    TimeProvider time,
    ILogger<CpuTypeService> logger) : ICpuTypeService
{
    private readonly AsyncTtlCache<CpuChoiceDto> _Choices = new(time);

    public Task<CpuChoiceDto> GetAsync(DatacenterRecord datacenter, CancellationToken ct) =>
        _Choices.GetOrAddAsync(datacenter.Id, TimeSpan.FromMinutes(Math.Max(1, settings.GetInteger(NouvelleVmSettings.CpuTypeCacheMinutes))),
            token => ReadAsync(datacenter, token), ct);

    private async Task<CpuChoiceDto> ReadAsync(DatacenterRecord datacenter, CancellationToken ct)
    {
        IReadOnlyList<NodeSummary> nodes;
        try
        {
            nodes = await inventory.GetNodesAsync(datacenter, ct);
        }
        catch (ApiException ex)
        {
            logger.LogInformation("Type de CPU : nœuds de {Datacenter} illisibles : {Message}", datacenter.Name, ex.Message);
            return CpuTypeRules.Choose([]);
        }

        var reader = clients.CreateReader(datacenter);
        var hosts = await Task.WhenAll(nodes.OrderBy(n => n.Name, StringComparer.Ordinal).Select(async node =>
        {
            if (!node.Online)
                return new CpuHostFacts(node.Name, null, null, null);
            var statusTask = TryAsync(() => reader.GetAsync<JsonElement>($"nodes/{node.Name}/status", ct: ct), datacenter, node.Name);
            var typesTask = TryAsync(() => reader.GetAsync<JsonElement>($"nodes/{node.Name}/capabilities/qemu/cpu", ct: ct), datacenter, node.Name);
            var (model, flags) = await statusTask is { } status ? NodeParsers.CpuInfo(status) : (null, null);
            return new CpuHostFacts(node.Name, model, flags, await typesTask is { } types ? NodeParsers.CpuTypes(types) : null);
        }));
        return CpuTypeRules.Choose(hosts) with { NodeModels = hosts.ToDictionary(h => h.Node, h => h.Model, StringComparer.Ordinal) };
    }

    /// <summary>Read of a node; refused or failed: null (noted in the log).</summary>
    private async Task<JsonElement?> TryAsync(Func<Task<JsonElement>> read, DatacenterRecord datacenter, string node)
    {
        try
        {
            return await read();
        }
        catch (ApiException ex)
        {
            logger.LogInformation("Type de CPU : lecture de {Node} ({Datacenter}) impossible : {Message}", node, datacenter.Name, ex.Message);
            return null;
        }
    }
}
