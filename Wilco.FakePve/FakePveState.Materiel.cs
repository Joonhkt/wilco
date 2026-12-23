namespace Wilco.FakePve;

/// <summary>
///     PCI/USB hardware of the nodes and mappings of the datacenter: GET /nodes/{n}/hardware/pci|usb (real format: id, class, vendor, device,
///     iommugroup; busnum, usbpath, vendid, prodid), GET /cluster/mapping/pci|usb, POST (Mapping.Modify right required, otherwise 403).
/// </summary>
public sealed partial class FakePveState
{
    private readonly List<Dictionary<string, object?>> _PciMappings = [];
    private readonly List<Dictionary<string, object?>> _UsbMappings = [];

    internal List<Dictionary<string, object?>> HardwarePci(string node)
    {
        EnsureNode(node);
        return
        [
            new() { ["id"] = "0000:00:00.0", ["class"] = "0x060000", ["vendor"] = "0x8086", ["device"] = "0x2020", ["vendor_name"] = "Intel Corporation", ["device_name"] = "Sky Lake-E DMI3 Registers", ["iommugroup"] = 0 },
            new() { ["id"] = "0000:01:00.0", ["class"] = "0x030000", ["vendor"] = "0x10de", ["device"] = "0x1ff2", ["vendor_name"] = "NVIDIA Corporation", ["device_name"] = "TU117GL [T400]", ["iommugroup"] = 14 },
            new() { ["id"] = "0000:02:00.0", ["class"] = "0x020000", ["vendor"] = "0x8086", ["device"] = "0x1572", ["vendor_name"] = "Intel Corporation", ["device_name"] = "Ethernet Controller X710 10GbE", ["iommugroup"] = 15 }
        ];
    }

    internal List<Dictionary<string, object?>> HardwareUsb(string node)
    {
        EnsureNode(node);
        return
        [
            new() { ["busnum"] = 1, ["devnum"] = 1, ["usbpath"] = "1", ["vendid"] = "1d6b", ["prodid"] = "0002", ["manufacturer"] = "Linux Foundation", ["product"] = "2.0 root hub", ["class"] = 9, ["speed"] = "480" },
            new() { ["busnum"] = 1, ["devnum"] = 3, ["usbpath"] = "1.2", ["port"] = 2, ["vendid"] = "0781", ["prodid"] = "5583", ["manufacturer"] = "SanDisk", ["product"] = "Ultra Fit", ["class"] = 0, ["speed"] = "5000" },
            new() { ["busnum"] = 1, ["devnum"] = 4, ["usbpath"] = "1.4", ["port"] = 4, ["vendid"] = "051d", ["prodid"] = "0002", ["manufacturer"] = "American Power Conversion", ["product"] = "Back-UPS", ["class"] = 0, ["speed"] = "12" }
        ];
    }

    internal List<Dictionary<string, object?>> Mappings(string type)
    {
        lock (_Lock)
            return [.. (type == "pci" ? _PciMappings : _UsbMappings).Select(m => new Dictionary<string, object?>(m))];
    }

    internal void MappingCreate(string type, string? id, IReadOnlyList<string> map, string? description)
    {
        lock (_Lock)
        {
            if (!Options.MappingModify || Options.DeniedPrivileges.Contains("Mapping.Modify", StringComparer.Ordinal))
                throw new FakePveException(403, "Permission check failed (/mapping/" + type + ", Mapping.Modify)");
            if (id is not { Length: > 0 } || map.Count == 0)
                throw new FakePveException(400, "Parameter verification failed.");
            var list = type == "pci" ? _PciMappings : _UsbMappings;
            if (list.Any(m => Equals(m["id"], id)))
                throw new FakePveException(500, $"{type} mapping '{id}' already exists");
            list.Add(new Dictionary<string, object?> { ["id"] = id, ["type"] = type, ["map"] = map.ToArray(), ["description"] = description });
        }
    }
}

/// <summary>Routes of the PCI/USB hardware and mappings of the fake Proxmox (FakePveState.Materiel).</summary>
internal static class FakePveMaterielApi
{
    public static void Map(RouteGroupBuilder api, FakePveState state)
    {
        api.MapGet("/nodes/{node}/hardware/pci", (string node) => FakePveApp.Data(state.Audited($"/nodes/{node}", () => state.HardwarePci(node))));
        api.MapGet("/nodes/{node}/hardware/usb", (string node) => FakePveApp.Data(state.Audited($"/nodes/{node}", () => state.HardwareUsb(node))));
        api.MapGet("/cluster/mapping/{type}", (string type) => type is "pci" or "usb" ? FakePveApp.Data(state.Mappings(type)) : throw new FakePveException(501, "Method not implemented"));
        api.MapPost("/cluster/mapping/{type}", async (string type, HttpRequest request) =>
        {
            var form = await request.ReadFormAsync();
            state.MappingCreate(type, form["id"].ToString(), [.. form["map"].OfType<string>()], form["description"].ToString() is { Length: > 0 } d ? d : null);
            return FakePveApp.Data(null);
        });
    }
}
