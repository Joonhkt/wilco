namespace Entities.Models;

/// <summary>
///     Official cloud image offered by "Prepare a template…": identifier, name, site Proxmox downloads it from, QEMU agent already in the
///     image (Debian and Ubuntu do not have it: to install in the VM).
/// </summary>
public sealed record CloudImageDto(string Id, string Label, string Host, bool Agent);

/// <summary>
///     Template of a datacenter and its checks: cloud-init drive, QEMU agent, serial console (Linux only); ready when everything is there.
/// </summary>
public sealed record CloudTemplateDto
{
    public int VmId { get; init; }
    public string Name { get; init; } = "";
    public string Node { get; init; } = "";

    /// <summary>Boot disk ("scsi0") and its storage (null: no disk read).</summary>
    public string? Disk { get; init; }

    public string? Storage { get; init; }

    /// <summary>Disk on a shared storage: can be cloned to any node.</summary>
    public bool Shared { get; init; }

    public long DiskBytes { get; init; }
    public bool Windows { get; init; }
    public bool CloudInitDrive { get; init; }
    public bool Agent { get; init; }
    public bool SerialConsole { get; init; }

    /// <summary>"pret-a-l-emploi" tag: listed first in New VM.</summary>
    public bool ReadyTag { get; init; }
    public DateTimeOffset? CreatedAt { get; init; }

    /// <summary>Cloud-init account of the template (ciuser), null if it has none: the one offered for its clones.</summary>
    public string? CloudInitUser { get; init; }

    /// <summary>Image of the cloud-init template (Templates page) this is the template of, null for another template.</summary>
    public string? Model { get; init; }

    /// <summary>Date of the image the template is made from (its mark), null for another template: "image of 18/10" in New VM.</summary>
    public DateOnly? ImageDate { get; init; }

    /// <summary>Old template kept for a few days after a refresh: neither New VM nor Lab.</summary>
    public bool Superseded { get; init; }

    public bool Ready => CloudInitDrive && Agent && (Windows || SerialConsole);
}

/// <summary>Choices of "Prepare a template…": images, nodes, storages for disks and imported images, proposed number.</summary>
public sealed record CloudTemplateOptionsDto
{
    public IReadOnlyList<CloudImageDto> Images { get; init; } = [];
    public IReadOnlyList<NewVmNodeDto> Nodes { get; init; } = [];
    public IReadOnlyList<NewVmStorageDto> Storages { get; init; } = [];

    /// <summary>Storages that accept imported images ("import" content): the image is downloaded there.</summary>
    public IReadOnlyList<NewVmStorageDto> ImportStorages { get; init; } = [];

    public int NextVmId { get; init; }
}

/// <summary>"Prepare a template…": image, node and storage of the disk, number and name of the template.</summary>
public sealed record CloudTemplateRequest
{
    public string Image { get; init; } = "";
    public string Node { get; init; } = "";
    public string Storage { get; init; } = "";
    public int VmId { get; init; }
    public string Name { get; init; } = "";
}
