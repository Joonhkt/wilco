namespace Entities.Models;

/// <summary>State of a cell of the Templates page (an image on a datacenter).</summary>
public enum CloudModelState
{
    /// <summary>No VM under the template number: created in one click.</summary>
    Absent,

    /// <summary>Template made from the latest published image (or publication date unknown).</summary>
    UpToDate,

    /// <summary>Template made from an image older than the latest published one: refreshed in one click.</summary>
    Stale,

    /// <summary>Number taken by a VM that is not this template: nothing to do here (free it, or remove the image in the Settings).</summary>
    Taken,

    /// <summary>
    ///     Outdated, but some VMs are linked clones of it (the Lab makes them by default): Proxmox would refuse to delete it, the refresh is
    ///     refused and the old one kept.
    /// </summary>
    Linked
}

/// <summary>Tracked image (Settings › Cloud-init templates: offered images): template number, latest publication, what uses it.</summary>
public sealed record CloudModelImageDto
{
    public string Id { get; init; } = "";
    public string Label { get; init; } = "";
    public int VmId { get; init; }

    /// <summary>Date of the latest image published on the official site, null if it could not be read.</summary>
    public DateOnly? Published { get; init; }

    /// <summary>Lab environment templates that use this number.</summary>
    public int LaboModels { get; init; }
}

/// <summary>Cell: the template of an image on a datacenter.</summary>
public sealed record CloudModelCellDto
{
    public string ImageId { get; init; } = "";
    public int VmId { get; init; }
    public CloudModelState State { get; init; }

    /// <summary>Date of the image the template is made from (null: missing or unknown).</summary>
    public DateOnly? ImageDate { get; init; }

    /// <summary>Name of the VM under this number (template or VM that takes it).</summary>
    public string? Name { get; init; }

    public string? Node { get; init; }

    /// <summary>Linked clones that rely on this template (counted for an outdated template only).</summary>
    public int LinkedClones { get; init; }
}

/// <summary>
///     Template of the datacenter outside the tracked images ("other templates" of the Templates page): QEMU template, ready or not for New
///     VM (which only offers ready ones), and the Lab profiles that use it.
/// </summary>
public sealed record CloudModelOtherDto
{
    /// <summary>The template: where it is, its checks (cloud-init drive, agent, serial console) and "ready".</summary>
    public CloudTemplateDto Template { get; init; } = new();

    /// <summary>Lab environment templates that use it.</summary>
    public int LaboModels { get; init; }
}

/// <summary>A column of the Templates page: the cells of a datacenter, with the tracked images and the automatic refresh.</summary>
public sealed record CloudModelColumnDto
{
    public DatacenterRef? Datacenter { get; init; }
    public IReadOnlyList<CloudModelImageDto> Images { get; init; } = [];
    public IReadOnlyList<CloudModelCellDto> Cells { get; init; } = [];

    /// <summary>Other templates of the datacenter (outside tracked images, outside old templates kept), sorted by name.</summary>
    public IReadOnlyList<CloudModelOtherDto> Others { get; init; } = [];

    /// <summary>Lab datacenter: its templates are used for the environments.</summary>
    public bool Labo { get; init; }

    public bool AutoRefresh { get; init; }

    /// <summary>Next automatic refresh (server local time).</summary>
    public DateTimeOffset? NextRefresh { get; init; }

    /// <summary>Days during which the old template is kept.</summary>
    public int KeepDays { get; init; }
}

/// <summary>
///     Latest image of a tracked image on the nodes (Settings › Cloud-init templates, "Latest image" column): the most recent among the
///     templates of the datacenters, its version and how many datacenters have it.
/// </summary>
public sealed record CloudImageLatestDto
{
    public string Id { get; init; } = "";

    /// <summary>Date of the image of the most recent template (null: no template on the nodes).</summary>
    public DateOnly? Date { get; init; }

    /// <summary>Version of this image, the one of the imported file ("20261018").</summary>
    public string? Version { get; init; }

    /// <summary>Datacenters whose template is made from this image.</summary>
    public int Datacenters { get; init; }

    /// <summary>Datacenters lus.</summary>
    public int Total { get; init; }
}
