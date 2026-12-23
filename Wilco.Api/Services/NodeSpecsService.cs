using Wilco.Connecteur.Bmc;
using System.Text.Json;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

public interface INodeSpecsService
{
    /// <summary>
    ///     Host hardware to size an upgrade: processor (model, frequencies, cores), memory (total; type and speed through the management
    ///     card), disks (kind NVMe, SATA, SAS, HDD). Read-only; an unreadable part stays null, without error.
    /// </summary>
    Task<NodeHardwareSpecs> GetAsync(string datacenterId, string node, CancellationToken ct);
}

/// <summary>
///     <see cref="INodeSpecsService" />: node status and list of its disks read from Proxmox (in parallel), then, if a Redfish card
///     is registered, memory modules and disks from the card (RAM type, disk protocol). Without modules read by the card:
///     dmidecode through the maintenance SSH key if it is installed on the node (optional reading). No writes: neither Proxmox nor card nor
///     node.
/// </summary>
internal sealed class NodeSpecsService(IInventoryService inventory, IProxmoxClientFactory clients, NodeFirmwareSteps firmware, IRedfishClient redfish,
    IDmiMemoryReader dmi, ISettingsService settings, ILogger<NodeSpecsService> logger) : INodeSpecsService
{
    public async Task<NodeHardwareSpecs> GetAsync(string datacenterId, string node, CancellationToken ct)
    {
        if (NodeValidator.Name(node) is { } invalid)
            throw ApiException.Validation(invalid);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var reader = clients.CreateReader(datacenter);
        var path = $"nodes/{Uri.EscapeDataString(node)}";
        var statusTask = TryAsync(async () => NodeParsers.Status(await reader.GetAsync<JsonElement>($"{path}/status", ct: ct)));
        var disksTask = TryAsync(() => reader.GetAsync<List<PveDisk>>($"{path}/disks/list", ct: ct));
        var cardTask = ReadCardAsync(datacenter, node, ct);
        await Task.WhenAll(statusTask, disksTask, cardTask);

        var (modules, drives, power, cardUnread) = cardTask.Result;
        var (memory, memorySource) = await MemoryAsync(modules, statusTask.Result is not null, () => dmi.ReadAsync(datacenter, node, ct));
        modules = memory;

        var disks = disksTask.Result?.Select(d => new PveDiskReading(d.DevPath, d.Type, d.Model, d.Serial, d.Size ?? 0)).ToList();
        return NodeSpecsRules.Build(statusTask.Result, disks, modules, drives, power, cardUnread, memorySource);
    }

    /// <summary>
    ///     Memory modules of the node: those of the card when it gave some (source "ipmi", no SSH); otherwise, if the node answers Proxmox, those
    ///     of
    ///     dmidecode through the maintenance key (source "ssh"); otherwise nothing (the hardware stays as before, without error).
    /// </summary>
    internal static async Task<(IReadOnlyList<MemoryModuleReading>? Modules, string? Source)> MemoryAsync(IReadOnlyList<MemoryModuleReading>? card, bool nodeAnswers,
        Func<Task<IReadOnlyList<MemorySlot>?>> readDmi)
    {
        if (card is { Count: > 0 })
            return (card, "ipmi");
        if (!nodeAnswers || await readDmi() is not { Count: > 0 } slots)
            return (card, null);
        return (DmiMemoryRules.ToReadings(slots), "ssh");
    }

    /// <summary>
    ///     Modules and disks read by the Redfish card of the node; no card or IPMI card: null, nothing to read. Card configured but failed reading:
    ///     null
    ///     and <c>Unread</c> true (never an error), so that the cache does not keep this empty result.
    /// </summary>
    private async Task<(IReadOnlyList<MemoryModuleReading>? Modules, IReadOnlyList<DriveReading>? Drives, NodePowerSpecs? Power, bool Unread)> ReadCardAsync(DatacenterRecord datacenter, string node,
        CancellationToken ct)
    {
        try
        {
            var row = await firmware.CardAsync(datacenter.Id, node, ct);
            if (row is null || row.Kind == ManagementCardKind.Ipmi)
                return (null, null, null, false);
            var target = firmware.Target(datacenter, row);
            var root = await redfish.GetAsync(target, NodeHardwareRules.ServiceRoot, ct);
            var systems = await redfish.GetAsync(target, RedfishJson.Link(root, "Systems") ?? $"{NodeHardwareRules.ServiceRoot}/Systems", ct);
            var systemPath = RedfishJson.Members(systems) is { Count: > 0 } members ? members[0] : null;
            if (systemPath is null)
                return (null, null, null, true);
            var system = await redfish.GetAsync(target, systemPath, ct);
            var memoryTask = TryAsync(() => ReadMemoryAsync(target, RedfishJson.Link(system, "Memory") ?? $"{systemPath}/Memory", ct));
            var drivesTask = TryAsync(() => ReadDrivesAsync(target, RedfishJson.Link(system, "Storage") ?? $"{systemPath}/Storage", ct));
            var powerTask = TryAsync(() => ReadPowerAsync(target, root, ct));
            await Task.WhenAll(memoryTask, drivesTask, powerTask);
            return (memoryTask.Result, drivesTask.Result, powerTask.Result, memoryTask.Result is null && drivesTask.Result is null && powerTask.Result is null);
        }
        catch (Exception ex) when (ex is RedfishException or ApiException)
        {
            logger.LogDebug("Matériel de {Node} par la carte illisible : {Message}", node, ex.Message);
            return (null, null, null, true);
        }
    }

    /// <summary>
    ///     Power consumption (Chassis/{id}/Power) of the first chassis of the card; card without this resource: null (the part is missing, the rest
    ///     is returned).
    /// </summary>
    private async Task<NodePowerSpecs> ReadPowerAsync(RedfishTarget target, JsonElement root, CancellationToken ct)
    {
        var chassis = RedfishJson.Members(await redfish.GetAsync(target, RedfishJson.Link(root, "Chassis") ?? $"{NodeHardwareRules.ServiceRoot}/Chassis", ct));
        if (chassis.Count == 0)
            throw new RedfishException($"Pas de châssis sur la carte de {target.Node}");
        var first = await redfish.GetAsync(target, chassis[0], ct);
        return RedfishInventory.Power(await redfish.GetAsync(target, RedfishJson.Link(first, "Power") ?? $"{chassis[0]}/Power", ct))
               ?? throw new RedfishException($"Pas de consommation lisible sur la carte de {target.Node}");
    }

    private async Task<IReadOnlyList<MemoryModuleReading>> ReadMemoryAsync(RedfishTarget target, string path, CancellationToken ct)
    {
        var members = RedfishJson.Members(await redfish.GetAsync(target, path, ct));
        return await ReadAllAsync(members, async link => RedfishInventory.MemoryModule(await redfish.GetAsync(target, link, ct)), ct);
    }

    private async Task<IReadOnlyList<DriveReading>> ReadDrivesAsync(RedfishTarget target, string path, CancellationToken ct)
    {
        var controllers = RedfishJson.Members(await redfish.GetAsync(target, path, ct));
        var links = (await ReadAllAsync(controllers, async link => RedfishInventory.DriveLinks(await redfish.GetAsync(target, link, ct)), ct)).SelectMany(l => l)
            .Distinct(StringComparer.Ordinal).ToList();
        return await ReadAllAsync(links, async link => RedfishInventory.Drive(await redfish.GetAsync(target, link, ct)), ct);
    }

    /// <summary>
    ///     Reads the resources in parallel (at most "operations.materiel.specs-lectures-paralleles" at a time: a card does not withstand dozens of
    ///     calls); the collection order is kept.
    /// </summary>
    private async Task<IReadOnlyList<T>> ReadAllAsync<T>(IReadOnlyList<string> links, Func<string, Task<T>> read, CancellationToken ct)
    {
        using var gate = new SemaphoreSlim((int)Math.Max(1, settings.GetInteger(MaterielSettings.SpecsParallelReads)));
        var tasks = links.Select(async link =>
        {
            await gate.WaitAsync(ct);
            try
            {
                return await read(link);
            }
            finally
            {
                gate.Release();
            }
        }).ToList();
        return await Task.WhenAll(tasks);
    }

    /// <summary>Tolerant reading: an error from Proxmox or the card returns null (the part is missing, the rest is returned).</summary>
    private static async Task<T?> TryAsync<T>(Func<Task<T>> read) where T : class
    {
        try
        {
            return await read();
        }
        catch (Exception ex) when (ex is ApiException or RedfishException)
        {
            return null;
        }
    }
}
