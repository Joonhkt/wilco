using System.Diagnostics;
using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using static Wilco.Api.Services.TolerantReads;

namespace Wilco.Api.Services;

/// <summary>SMART of a disk, PCI/USB hardware of a node and datacenter mappings.</summary>
public interface INodeDevicesService
{
    Task<NodeSmartDto> GetSmartAsync(string datacenterId, string node, string disk, CancellationToken ct);
    Task<NodeHardwareListDto> GetHardwareAsync(string datacenterId, string node, CancellationToken ct);
    Task<HardwareMappingsDto> GetMappingsAsync(string datacenterId, CancellationToken ct);

    /// <summary>Creates a PCI or USB mapping: refused as long as the token does not have Mapping.Modify; armed, audited.</summary>
    Task<HardwareMappingsDto> CreateMappingAsync(string datacenterId, HardwareMappingCreateRequest request, AppUser user, CancellationToken ct);
}

/// <summary>
///     Hardware readings (SMART, PCI, USB, mappings) and creation of a mapping (armed client, veto, audit on success and failure). Nothing is
///     run on the disk: SMART is read as Proxmox keeps it.
/// </summary>
internal sealed class NodeDevicesService(IInventoryService inventory, IProxmoxClientFactory clients, IAuditService audit, ILogger<NodeDevicesService> logger)
    : INodeDevicesService
{
    private static string E(string value) => Uri.EscapeDataString(value);

    public async Task<NodeSmartDto> GetSmartAsync(string datacenterId, string node, string disk, CancellationToken ct)
    {
        if (!disk.StartsWith("/dev/", StringComparison.Ordinal) || disk.Contains("..", StringComparison.Ordinal))
            throw ApiException.Validation(Messages.Smart_Disk);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var data = await clients.CreateReader(datacenter).GetAsync<JsonElement>($"nodes/{E(node)}/disks/smart",
            new Dictionary<string, string?> { ["disk"] = disk }, ct: ct);
        return ParseSmart(disk, data);
    }

    public async Task<NodeHardwareListDto> GetHardwareAsync(string datacenterId, string node, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var reader = clients.CreateReader(datacenter);
        var mappings = (await ReadMappingsAsync(reader, ct)).Mappings;
        var (pci, pciError) = await TryAsync(() => reader.GetAsync<JsonElement>($"nodes/{E(node)}/hardware/pci", ct: ct));
        var (usb, usbError) = await TryAsync(() => reader.GetAsync<JsonElement>($"nodes/{E(node)}/hardware/usb", ct: ct));
        var pciList = ParsePci(pci, node, mappings);
        return new NodeHardwareListDto
        {
            Pci = pciList, Usb = ParseUsb(usb, node, mappings), PciError = pciError, UsbError = usbError,
            Iommu = pciList.Any(p => p.IommuGroup is >= 0)
        };
    }

    public async Task<HardwareMappingsDto> GetMappingsAsync(string datacenterId, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var reader = clients.CreateReader(datacenter);
        var read = await ReadMappingsAsync(reader, ct);
        try
        {
            var privileges = await TokenPrivileges.ReadAsync(reader, NodeDeviceRules.MappingPath, ct);
            return read with { CanModify = privileges.Contains(NodeDeviceRules.ModifyPrivilege) };
        }
        catch (ApiException ex)
        {
            logger.LogInformation("Droits des mappings de {Datacenter} illisibles : {Message}", datacenter.Name, ex.Message);
            return read with { RightsUnknown = true };
        }
    }

    public async Task<HardwareMappingsDto> CreateMappingAsync(string datacenterId, HardwareMappingCreateRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var current = await GetMappingsAsync(datacenterId, ct);
        var reasons = new List<string>(NodeDeviceRules.MappingRefusals(request, current.Mappings));
        if (!current.CanModify)
            reasons.Insert(0, Messages.Mapping_NoRight);
        var path = $"cluster/mapping/{request.Type}";
        var form = new List<KeyValuePair<string, string?>> { new("id", request.Name) };
        form.AddRange(request.Entries.Select(e => new KeyValuePair<string, string?>("map", NodeDeviceRules.MapEntry(request.Type, e))));
        if (request.Description is { Length: > 0 } description)
            form.Add(new("description", description.Trim()));
        var details = $"POST {path} {string.Join(' ', form.Select(kv => $"{kv.Key}={kv.Value}"))}";
        var context = new AuditContext { EntityName = $"{request.Type} {request.Name}", Datacenter = datacenter, Details = details };
        if (reasons.Count > 0)
        {
            var message = string.Join(Words.Semicolon, reasons);
            await audit.LogAsync(user, AuditActions.HardwareMapping, AuditEntityTypes.Datacenter, datacenter.Id, context.Failed(message, TimeSpan.Zero));
            throw ApiException.InvalidState(message);
        }

        var stopwatch = Stopwatch.StartNew();
        try
        {
            await clients.CreateWriter(datacenter, user).PostAsync(path, form, ct);
            await audit.LogAsync(user, AuditActions.HardwareMapping, AuditEntityTypes.Datacenter, datacenter.Id, context with { Duration = stopwatch.Elapsed });
        }
        catch (ApiException ex)
        {
            await audit.LogAsync(user, AuditActions.HardwareMapping, AuditEntityTypes.Datacenter, datacenter.Id, context.Failed(ex.Message, stopwatch.Elapsed));
            throw;
        }

        return await GetMappingsAsync(datacenterId, ct);
    }

    /// <summary>PCI and USB mappings (each unreadable one: empty).</summary>
    internal static async Task<HardwareMappingsDto> ReadMappingsAsync(ProxmoxClient reader, CancellationToken ct)
    {
        var (pci, _) = await TryAsync(() => reader.GetAsync<JsonElement>("cluster/mapping/pci", ct: ct));
        var (usb, _) = await TryAsync(() => reader.GetAsync<JsonElement>("cluster/mapping/usb", ct: ct));
        return new HardwareMappingsDto { Mappings = [.. ParseMappings(pci, "pci"), .. ParseMappings(usb, "usb")] };
    }

    private static IEnumerable<JsonElement> Items(JsonElement data) =>
        data.ValueKind == JsonValueKind.Array ? data.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.Object) : [];

    private static string? Text(JsonElement item, string name) => NodeParsers.Text(item, name);

    // ------------------------------------------------------------------ parsers (tested)

    /// <summary>GET /nodes/{n}/disks/smart: "health", "attributes" (ATA) or "text" (NVMe, SAS).</summary>
    internal static NodeSmartDto ParseSmart(string disk, JsonElement data)
    {
        if (data.ValueKind != JsonValueKind.Object)
            return new NodeSmartDto { Disk = disk };
        var attributes = data.TryGetProperty("attributes", out var list)
            ? Items(list).Select(a =>
            {
                var name = Text(a, "name") ?? "?";
                var value = Text(a, "value");
                var threshold = Text(a, "threshold");
                var raw = Text(a, "raw");
                return new NodeSmartAttributeDto
                {
                    Id = NodeParsers.Number(a, "id") is { } id ? (int)id : null, Name = name, Value = value, Threshold = threshold, Raw = raw,
                    Watch = NodeDeviceRules.Watch(name, value, threshold, raw, Text(a, "fail"))
                };
            }).ToList()
            : [];
        return new NodeSmartDto
        {
            Disk = disk, Health = Text(data, "health"), Attributes = attributes, Text = attributes.Count == 0 ? Text(data, "text") : null,
            Watch = attributes.Count(a => a.Watch)
        };
    }

    /// <summary>GET /nodes/{n}/hardware/pci: address, class, vendor and model, IOMMU group (-1: IOMMU inactive).</summary>
    internal static IReadOnlyList<NodePciDeviceDto> ParsePci(JsonElement data, string node, IReadOnlyList<HardwareMappingDto> mappings) =>
        [.. Items(data).Select(p =>
        {
            var path = Text(p, "id") ?? "?";
            var vendor = Text(p, "vendor")?.Replace("0x", "", StringComparison.OrdinalIgnoreCase);
            var device = Text(p, "device")?.Replace("0x", "", StringComparison.OrdinalIgnoreCase);
            var vendorDevice = vendor is not null && device is not null ? $"{vendor}:{device}" : null;
            var mapping = NodeDeviceRules.MappingOf(mappings, "pci", node, path, vendorDevice);
            var classCode = Text(p, "class");
            return new NodePciDeviceDto
            {
                Path = path, VendorDevice = vendorDevice, ClassName = classCode,
                Name = string.Join(" ", new[] { Text(p, "vendor_name"), Text(p, "device_name") }.Where(t => t is { Length: > 0 })),
                IommuGroup = NodeParsers.Number(p, "iommugroup") is { } g ? (int)g : null, Mapping = mapping,
                State = mapping is not null ? NodeDeviceState.Mapped : NodeDeviceRules.IsSystemPci(classCode) ? NodeDeviceState.System : NodeDeviceState.Free
            };
        }).OrderBy(p => p.Path, StringComparer.Ordinal)];

    /// <summary>GET /nodes/{n}/hardware/usb: port (busnum-usbpath), vendor:product, name; hubs are "system".</summary>
    internal static IReadOnlyList<NodeUsbDeviceDto> ParseUsb(JsonElement data, string node, IReadOnlyList<HardwareMappingDto> mappings) =>
        [.. Items(data).Select(u =>
        {
            var bus = Text(u, "busnum");
            var usbPath = Text(u, "usbpath");
            var port = bus is not null && usbPath is not null ? $"{bus}-{usbPath}" : $"{bus}-{Text(u, "devnum")}";
            var vendor = Text(u, "vendid")?.Replace("0x", "", StringComparison.OrdinalIgnoreCase);
            var product = Text(u, "prodid")?.Replace("0x", "", StringComparison.OrdinalIgnoreCase);
            var vendorDevice = vendor is not null && product is not null ? $"{vendor}:{product}" : null;
            var mapping = NodeDeviceRules.MappingOf(mappings, "usb", node, port, vendorDevice);
            var classCode = Text(u, "class");
            return new NodeUsbDeviceDto
            {
                Port = port, VendorDevice = vendorDevice, ClassName = classCode, Mapping = mapping,
                Name = string.Join(" ", new[] { Text(u, "manufacturer"), Text(u, "product") }.Where(t => t is { Length: > 0 })),
                State = mapping is not null ? NodeDeviceState.Mapped : NodeDeviceRules.IsSystemUsb(classCode) ? NodeDeviceState.System : NodeDeviceState.Free
            };
        }).OrderBy(u => u.Port, StringComparer.Ordinal)];

    /// <summary>GET /cluster/mapping/{pci|usb}: "id", "description", "map" (one entry per node).</summary>
    internal static IReadOnlyList<HardwareMappingDto> ParseMappings(JsonElement data, string type) =>
        [.. Items(data).Where(m => Text(m, "id") is not null).Select(m => new HardwareMappingDto
        {
            Name = Text(m, "id")!, Type = type, Description = Text(m, "description"),
            Entries = m.TryGetProperty("map", out var map) && map.ValueKind == JsonValueKind.Array
                ? [.. map.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => NodeDeviceRules.ParseMapEntry(e.GetString())).OfType<HardwareMappingEntryDto>()]
                : []
        }).OrderBy(m => m.Name, StringComparer.Ordinal)];

}
