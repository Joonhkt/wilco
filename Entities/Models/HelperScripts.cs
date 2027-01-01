namespace Entities.Models;

/// <summary>
///     LXC script from the community-scripts catalog (Helper-Scripts): name of its file ct/&lt;script&gt;.sh, displayed name, purpose in
///     a few words (English, for the search), category in French, default values of the script (vCPU, RAM in MB, disk in GB), system and date of its last update.
/// </summary>
public sealed record HelperScriptDto
{
    /// <summary>Catalog identifier ("uptimekuma").</summary>
    public string Slug { get; init; } = "";

    /// <summary>File run on the node, without ".sh" (ct/&lt;Script&gt;.sh).</summary>
    public string Script { get; init; } = "";

    public string Name { get; init; } = "";

    /// <summary>Purpose in a few words (start of the catalog description).</summary>
    public string Usage { get; init; } = "";

    /// <summary>Catalog category in one or two French words ("supervision", "réseau"): what the card shows.</summary>
    public string Category { get; init; } = "";

    public int Cores { get; init; } = 1;
    public int MemoryMb { get; init; } = 1024;
    public int DiskGb { get; init; } = 4;

    /// <summary>System of the container ("Debian 13").</summary>
    public string? Os { get; init; }

    /// <summary>Last update of the script in the catalog ("2026-10-18").</summary>
    public string? Updated { get; init; }
}

/// <summary>Stored catalog: read in the background (at startup if missing, then every night), never when the window opens.</summary>
public sealed record HelperScriptCatalogDto
{
    public IReadOnlyList<HelperScriptDto> Scripts { get; init; } = [];

    /// <summary>Last successful read (null: never read).</summary>
    public DateTimeOffset? ReadAt { get; init; }
}

/// <summary>
///     Launch of a Helper-Scripts script: chosen script and its modified values, like a New LXC: name, VNet and last
///     number of the IP (the VMID is derived from it) or bridge of the node with a fixed address, node, storage and disk size, vCPU, RAM in MB (in steps of 512 MB).
/// </summary>
public sealed record HelperScriptRequest
{
    public string Slug { get; init; } = "";
    public string Name { get; init; } = "";
    public string Vnet { get; init; } = "";
    public int Octet { get; init; }

    /// <summary>Bridge of the node instead of a VNet: next free number; the node script takes neither DHCP nor a VLAN.</summary>
    public string? Bridge { get; init; }

    /// <summary>Address in CIDR and gateway on <see cref="Bridge" />, both required.</summary>
    public string? Ip { get; init; }

    public string? Gateway { get; init; }
    public string Node { get; init; } = "";
    public string Storage { get; init; } = "";
    public int DiskGb { get; init; }
    public int Cores { get; init; }
    public int MemoryMb { get; init; }
}
