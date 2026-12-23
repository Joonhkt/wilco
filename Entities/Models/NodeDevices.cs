namespace Entities.Models;

/// <summary>SMART of a node's disk: verdict, attributes (ATA) or raw text (NVMe, SAS), read without starting anything.</summary>
public sealed record NodeSmartDto
{
    public required string Disk { get; init; }

    /// <summary>Verdict de Proxmox (PASSED, FAILED, UNKNOWN…).</summary>
    public string? Health { get; init; }

    public IReadOnlyList<NodeSmartAttributeDto> Attributes { get; init; } = [];

    /// <summary>Text output (disks without ATA attributes), otherwise null.</summary>
    public string? Text { get; init; }

    /// <summary>Attributes to watch (reallocated sectors, pending sectors, below the threshold).</summary>
    public int Watch { get; init; }
}

/// <summary>A SMART attribute: name, normalized value, threshold, raw value, to watch or not.</summary>
public sealed record NodeSmartAttributeDto
{
    public int? Id { get; init; }
    public required string Name { get; init; }
    public string? Value { get; init; }
    public string? Threshold { get; init; }
    public string? Raw { get; init; }
    public bool Watch { get; init; }
}

/// <summary>State of a PCI or USB device of the node with regard to passthrough to a VM.</summary>
public enum NodeDeviceState
{
    Free,
    Mapped,
    System
}

/// <summary>PCI and USB hardware of a node: only read; IOMMU active or not.</summary>
public sealed record NodeHardwareListDto
{
    public bool Iommu { get; init; }
    public IReadOnlyList<NodePciDeviceDto> Pci { get; init; } = [];
    public IReadOnlyList<NodeUsbDeviceDto> Usb { get; init; } = [];
    public string? PciError { get; init; }
    public string? UsbError { get; init; }
}

public sealed record NodePciDeviceDto
{
    /// <summary>Address "0000:01:00.0".</summary>
    public required string Path { get; init; }

    /// <summary>"vendor:model" (10de:1eb8), required by a mapping.</summary>
    public string? VendorDevice { get; init; }

    public string? ClassName { get; init; }
    public string? Name { get; init; }
    public int? IommuGroup { get; init; }
    public NodeDeviceState State { get; init; }

    /// <summary>Mapping that covers it, if there is one.</summary>
    public string? Mapping { get; init; }
}

public sealed record NodeUsbDeviceDto
{
    /// <summary>Port "1-1.2".</summary>
    public required string Port { get; init; }

    /// <summary>"vendor:product" (0781:5583).</summary>
    public string? VendorDevice { get; init; }

    public string? Name { get; init; }
    public string? ClassName { get; init; }
    public NodeDeviceState State { get; init; }
    public string? Mapping { get; init; }
}

/// <summary>PCI and USB mappings of the datacenter and the token's right to create some.</summary>
public sealed record HardwareMappingsDto
{
    public IReadOnlyList<HardwareMappingDto> Mappings { get; init; } = [];

    /// <summary>The token has Mapping.Modify on /mapping: creation is possible.</summary>
    public bool CanModify { get; init; }

    /// <summary>Token rights unreadable (creation greyed out as a precaution).</summary>
    public bool RightsUnknown { get; init; }
}

public sealed record HardwareMappingDto
{
    public required string Name { get; init; }

    /// <summary>"pci" or "usb".</summary>
    public required string Type { get; init; }

    public string? Description { get; init; }

    /// <summary>One piece of hardware per node.</summary>
    public IReadOnlyList<HardwareMappingEntryDto> Entries { get; init; } = [];
}

public sealed record HardwareMappingEntryDto
{
    public required string Node { get; init; }

    /// <summary>PCI : adresse ; USB : port (facultatif).</summary>
    public string? Path { get; init; }

    /// <summary>"vendor:model".</summary>
    public string? VendorDevice { get; init; }

    public int? IommuGroup { get; init; }
}

/// <summary>New PCI or USB mapping: one piece of hardware per node.</summary>
public sealed record HardwareMappingCreateRequest
{
    public string Name { get; init; } = "";

    /// <summary>"pci" or "usb".</summary>
    public string Type { get; init; } = "pci";

    public string? Description { get; init; }
    public IReadOnlyList<HardwareMappingEntryDto> Entries { get; init; } = [];
}

/// <summary>Device passed to a VM through a mapping (hostpciN or usbN).</summary>
public sealed record GuestDeviceAddRequest
{
    /// <summary>"pci" or "usb".</summary>
    public string Type { get; init; } = "pci";

    public string Mapping { get; init; } = "";

    /// <summary>PCI : carte PCI Express (pcie=1, machine q35).</summary>
    public bool Pcie { get; init; }
}
