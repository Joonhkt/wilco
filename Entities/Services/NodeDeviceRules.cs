using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Resources;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>
///     PCI/USB hardware, mappings and SMART (no. 27, no. 48), pure core: state of a device, "map" entry of a mapping, free slot
///     of a VM, refusal under HA, SMART attributes to watch.
/// </summary>
public static partial class NodeDeviceRules
{
    /// <summary>Proxmox privilege required to create a mapping.</summary>
    public const string ModifyPrivilege = "Mapping.Modify";

    /// <summary>Why "Create a mapping" is greyed out (failed reading, "view as", permissions of the person, permission of the token), null if allowed.</summary>
    public static string? MappingRefusal(HardwareMappingsDto? mappings, string? readError, bool allowed, bool viewingAs) =>
        mappings is null ? readError is { } error ? T("Mappings non lus : {0}", error.TrimEnd('.')) : T("Lecture des mappings")
        : viewingAs ? Messages.ToolHint_ViewingAsReason
        : !allowed ? T("Vos droits ne permettent pas de créer un mapping sur ce datacenter.")
        : mappings.CanModify ? null
        : mappings.RightsUnknown ? T("Droits du jeton illisibles : création grisée par prudence.")
        : T("« Créer un mapping » reste grisé tant que le jeton n'a pas Mapping.Modify.");

    /// <summary>Permission path of the mappings.</summary>
    public const string MappingPath = "/mapping";

    /// <summary>Slots of a VM: hostpci0 to hostpci15, usb0 to usb4 (Proxmox).</summary>
    public const int PciSlots = 16;

    public const int UsbSlots = 5;

    [GeneratedRegex(@"^[a-zA-Z][a-zA-Z0-9_-]{1,127}\z", RegexOptions.CultureInvariant)]
    private static partial Regex MappingNameRegex();

    [GeneratedRegex(@"^[0-9a-fA-F]{4}:[0-9a-fA-F]{4}\z", RegexOptions.CultureInvariant)]
    private static partial Regex VendorDeviceRegex();

    [GeneratedRegex(@"^([0-9a-fA-F]{4}:)?[0-9a-fA-F]{2}:[0-9a-fA-F]{2}(\.[0-7])?\z", RegexOptions.CultureInvariant)]
    private static partial Regex PciPathRegex();

    [GeneratedRegex(@"^\d+-\d+(\.\d+)*\z", RegexOptions.CultureInvariant)]
    private static partial Regex UsbPortRegex();

    /// <summary>ATA SMART attributes whose non-zero raw value is to be watched (reallocated, pending, uncorrectable sectors).</summary>
    private static readonly HashSet<string> _RawWatched = new(StringComparer.OrdinalIgnoreCase)
    {
        "Reallocated_Sector_Ct", "Current_Pending_Sector", "Offline_Uncorrectable", "Reported_Uncorrect", "Reallocated_Event_Count"
    };

    /// <summary>
    ///     A SMART attribute to watch: failure flag set by smartctl, normalised value at the threshold or below (non-zero threshold), or non-zero
    ///     raw value of a sector attribute.
    /// </summary>
    public static bool Watch(string name, string? value, string? threshold, string? raw, string? fail)
    {
        if (fail is { Length: > 0 } and not "-")
            return true;
        if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) && int.TryParse(threshold, NumberStyles.Integer, CultureInfo.InvariantCulture, out var t)
                                                                                                && t > 0 && v <= t)
            return true;
        return _RawWatched.Contains(name) && long.TryParse((raw ?? "").Split(' ')[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var r) && r > 0;
    }

    /// <summary>A "system" PCI device (bus bridge, host, bus controller): never offered for passthrough.</summary>
    public static bool IsSystemPci(string? classCode) =>
        classCode is { } code && code.StartsWith("0x06", StringComparison.OrdinalIgnoreCase);

    /// <summary>A "system" USB device (hub): never offered.</summary>
    public static bool IsSystemUsb(string? classCode) =>
        classCode is { } code && code.TrimStart('0', 'x').Equals("9", StringComparison.Ordinal);

    /// <summary>The mapping that covers this device on this node (PCI: address; USB: port, otherwise vendor:product), null otherwise.</summary>
    public static string? MappingOf(IReadOnlyList<HardwareMappingDto> mappings, string type, string node, string? path, string? vendorDevice)
    {
        ArgumentNullException.ThrowIfNull(mappings);
        return mappings.Where(m => m.Type == type).FirstOrDefault(m => m.Entries.Any(e => e.Node == node
            && (type == "pci" ? SamePci(e.Path, path) : e.Path is { Length: > 0 } ? e.Path == path : e.VendorDevice == vendorDevice)))?.Name;
    }

    /// <summary>Equal PCI addresses, domain "0000:" optional.</summary>
    public static bool SamePci(string? a, string? b) =>
        a is not null && b is not null && Normalize(a).Equals(Normalize(b), StringComparison.OrdinalIgnoreCase);

    private static string Normalize(string pci) => pci.Count(c => c == ':') == 1 ? $"0000:{pci}" : pci;

    /// <summary>"map" entry of a mapping (one per node): "node=…,path=…,id=…[,iommugroup=…]" (PCI), "node=…,id=…[,path=…]" (USB).</summary>
    public static string MapEntry(string type, HardwareMappingEntryDto entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var parts = new List<string> { $"node={entry.Node}" };
        if (type == "pci")
        {
            parts.Add($"path={entry.Path}");
            parts.Add($"id={entry.VendorDevice}");
            if (entry.IommuGroup is { } group and >= 0)
                parts.Add($"iommugroup={group.ToString(CultureInfo.InvariantCulture)}");
        }
        else
        {
            parts.Add($"id={entry.VendorDevice}");
            if (entry.Path is { Length: > 0 } port)
                parts.Add($"path={port}");
        }

        return string.Join(',', parts);
    }

    /// <summary>A "map" entry read in Proxmox ("node=pve1,path=0000:01:00.0,id=10de:1eb8,iommugroup=14").</summary>
    public static HardwareMappingEntryDto? ParseMapEntry(string? text)
    {
        var pairs = TextRules.CommaList(text)
            .Select(p => p.Split('=', 2)).Where(p => p.Length == 2).ToDictionary(p => p[0], p => p[1], StringComparer.Ordinal);
        return pairs.TryGetValue("node", out var node)
            ? new HardwareMappingEntryDto
            {
                Node = node, Path = pairs.GetValueOrDefault("path"), VendorDevice = pairs.GetValueOrDefault("id"),
                IommuGroup = int.TryParse(pairs.GetValueOrDefault("iommugroup"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var g) ? g : null
            }
            : null;
    }

    /// <summary>Reasons to refuse a new mapping (empty: accepted): name, type, at least one node, only one device per node, valid fields, free name.</summary>
    public static IReadOnlyList<string> MappingRefusals(HardwareMappingCreateRequest request, IReadOnlyList<HardwareMappingDto> existing)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(existing);
        var reasons = new List<string>();
        if (!MappingNameRegex().IsMatch(request.Name))
            reasons.Add(Messages.Mapping_Name);
        if (request.Type is not ("pci" or "usb"))
            reasons.Add(Messages.Mapping_Type);
        if (existing.Any(m => m.Type == request.Type && m.Name == request.Name))
            reasons.Add(F(Messages.Mapping_Exists, request.Name));
        if (request.Entries.Count == 0)
            reasons.Add(Messages.Mapping_NoNode);
        if (request.Entries.GroupBy(e => e.Node, StringComparer.Ordinal).Any(g => g.Count() > 1))
            reasons.Add(Messages.Mapping_OnePerNode);
        foreach (var entry in request.Entries)
        {
            // The node name goes as is into the Proxmox property string ("node=…,path=…"): a node name only.
            if (Validation.ProxmoxValidator.NodeName(entry.Node) is not null
                || !VendorDeviceRegex().IsMatch(entry.VendorDevice ?? "")
                || (request.Type == "pci" ? !PciPathRegex().IsMatch(entry.Path ?? "") : entry.Path is { Length: > 0 } port && !UsbPortRegex().IsMatch(port)))
                reasons.Add(F(Messages.Mapping_Device, entry.Node));
        }

        return reasons;
    }

    /// <summary>First free slot ("hostpci2", "usb0") among the configuration keys, null if there is none left.</summary>
    public static string? NextSlot(IEnumerable<string> configKeys, string type)
    {
        ArgumentNullException.ThrowIfNull(configKeys);
        var keys = configKeys.ToHashSet(StringComparer.Ordinal);
        var (prefix, count) = type == "pci" ? ("hostpci", PciSlots) : ("usb", UsbSlots);
        return Enumerable.Range(0, count).Select(i => $"{prefix}{i.ToString(CultureInfo.InvariantCulture)}").FirstOrDefault(k => !keys.Contains(k));
    }

    /// <summary>Value of the slot: "mapping=gpu-t400[,pcie=1]" or "mapping=ups".</summary>
    public static string DeviceValue(GuestDeviceAddRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return request.Type == "pci" && request.Pcie ? $"mapping={request.Mapping},pcie=1" : $"mapping={request.Mapping}";
    }

    /// <summary>
    ///     Reason to refuse the passthrough of a device (null: accepted): a container, a VM under HA (the device ties it to a node), a
    ///     mapping that is unknown or absent from the VM node.
    /// </summary>
    public static string? AddRefusal(GuestDeviceAddRequest request, GuestType guestType, string guestName, string? haState, string node,
        IReadOnlyList<HardwareMappingDto> mappings)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(mappings);
        if (guestType != GuestType.Qemu)
            return Messages.Device_VmOnly;
        if (haState is { Length: > 0 })
            return F(Messages.Device_Ha, guestName);
        if (request.Type is not ("pci" or "usb"))
            return Messages.Mapping_Type;
        var mapping = mappings.FirstOrDefault(m => m.Type == request.Type && m.Name == request.Mapping);
        if (mapping is null)
            return F(Messages.Device_UnknownMapping, request.Mapping);
        return mapping.Entries.Any(e => e.Node == node) ? null : F(Messages.Device_NotOnNode, request.Mapping, node);
    }
}
