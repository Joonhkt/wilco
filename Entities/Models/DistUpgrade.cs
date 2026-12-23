using System.Text.Json.Serialization;

namespace Entities.Models;

/// <summary>System whose major version upgrade is described by the rules.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<DistUpgradeSystem>))]
public enum DistUpgradeSystem
{
    Debian,
    ProxmoxVe
}

/// <summary>Outcome of a check before a version upgrade.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<DistCheckStatus>))]
public enum DistCheckStatus
{
    Ok,
    Warning,
    Blocking
}

/// <summary>Nature of an apt repository file, from its addresses.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<AptSourceKind>))]
public enum AptSourceKind
{
    /// <summary>Debian mirrors only (*.debian.org): the version name is rewritten.</summary>
    Official,

    /// <summary>Proxmox repositories (download, enterprise): rewritten on a node, refused in a VM.</summary>
    Proxmox,

    /// <summary>Third-party repository: disabled during the upgrade, then offered for the target version.</summary>
    ThirdParty,

    /// <summary>File that mixes Debian or Proxmox with a third-party repository: to split beforehand (wilco never splits a file in two).</summary>
    Mixed,

    /// <summary>No address read (empty file or everything commented out): left as is.</summary>
    Empty
}

/// <summary>One check line of the "Upgrade version" window (read first, nothing is written).</summary>
public sealed record DistCheckLineDto
{
    public required string Label { get; init; }
    public DistCheckStatus Status { get; init; }

    /// <summary>What was read, or what to do when the check blocks.</summary>
    public string? Detail { get; init; }
}

/// <summary>A third-party repository: disabled during the upgrade, then offered for the target version (accepted or refused).</summary>
public sealed record DistRepoDto
{
    /// <summary>File name (docker.list): what the request accepts.</summary>
    public required string Name { get; init; }

    public required string Path { get; init; }

    /// <summary>Address and suite read (https://download.docker.com/linux/debian bookworm).</summary>
    public required string Current { get; init; }

    /// <summary>The same for the target version (… trixie).</summary>
    public required string Proposed { get; init; }

    /// <summary>In sources.list.d (otherwise it stays disabled: wilco never rewrites sources.list for a third-party repository).</summary>
    public bool CanKeep { get; init; }
}

/// <summary>"Upgrade version" window of a VM: versions, checks read, third-party repositories, mandatory snapshot, blocking reason.</summary>
public sealed record DistUpgradeStateDto
{
    public required string DatacenterId { get; init; }
    public int VmId { get; init; }
    public required string Name { get; init; }
    public string? Node { get; init; }

    /// <summary>"Debian 12 (bookworm)"; null if the system is not recognized.</summary>
    public string? From { get; init; }

    /// <summary>"Debian 13 (trixie)"; null without a more recent supported version.</summary>
    public string? To { get; init; }

    public IReadOnlyList<DistCheckLineDto> Checks { get; init; } = [];
    public IReadOnlyList<DistRepoDto> Repos { get; init; } = [];

    /// <summary>Name of the snapshot taken before (mandatory).</summary>
    public string? Snapshot { get; init; }

    /// <summary>First reason that prevents launching; null: "Launch" is possible.</summary>
    public string? Blocked { get; init; }
}

/// <summary>"Upgrade version" button of the VM page: only if Debian is recognized and the rules have a more recent version.</summary>
public sealed record DistUpgradeOfferDto
{
    public bool Offered { get; init; }
    public string? From { get; init; }
    public string? To { get; init; }
}

/// <summary>Launch of the version upgrade: the VMs (one at a time, stop at the first failure), the accepted third-party repositories, the control input.</summary>
public sealed record DistUpgradeRequest
{
    public IReadOnlyList<GuestTarget> Targets { get; init; } = [];

    /// <summary>Names of the third-party repository files accepted for the target version (the others stay disabled).</summary>
    public IReadOnlyList<string> KeepRepos { get; init; } = [];

    /// <summary>VM name typed (one VM) or number of VMs typed (batch): checked by the API.</summary>
    public string? Confirm { get; init; }
}

/// <summary>Line of the pve8to9 result (PASS, WARN, FAIL, SKIP, INFO, NOTICE).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<Pve8to9Status>))]
public enum Pve8to9Status
{
    Pass,
    Info,
    Notice,
    Skip,
    Warn,
    Fail
}

/// <summary>One line of pve8to9 with the section it is written in.</summary>
public sealed record Pve8to9LineDto
{
    public Pve8to9Status Status { get; init; }
    public required string Text { get; init; }
    public string? Section { get; init; }
}

/// <summary>Result of pve8to9 --full on a node: lines, summary counts, raw text.</summary>
public sealed record Pve8to9ReportDto
{
    public required string Node { get; init; }
    public IReadOnlyList<Pve8to9LineDto> Lines { get; init; } = [];
    public int Passed { get; init; }
    public int Warnings { get; init; }
    public int Failures { get; init; }
    public int Skipped { get; init; }
    public IReadOnlyList<string> Raw { get; init; } = [];

    /// <summary>Reading impossible (script too old, pve8to9 missing, silent node): the reason.</summary>
    public string? Error { get; init; }
}

/// <summary>"Upgrade to 9" of a node: cluster prerequisites, pve8to9, verdict of "Validate", reason that greys out "Launch".</summary>
public sealed record NodeMajorUpgradeDto
{
    public required string Node { get; init; }
    public string? From { get; init; }
    public string? To { get; init; }
    public IReadOnlyList<DistCheckLineDto> Prerequisites { get; init; } = [];
    public Pve8to9ReportDto? Pve8to9 { get; init; }
    public IReadOnlyList<DistRepoDto> Repos { get; init; } = [];

    /// <summary>"Validate" done less than the configured time ago, with a good verdict: "Launch" is possible.</summary>
    public DateTimeOffset? ValidatedAt { get; init; }

    /// <summary>End of the validation (<see cref="ValidatedAt" /> plus the configured time): once past, "Launch" asks to validate again.</summary>
    public DateTimeOffset? ValidUntil { get; init; }

    public string? Blocked { get; init; }

    /// <summary>Result of "Validate" (readings of the node maintenance, nothing is written); null before.</summary>
    public ClusterSimulationDto? Simulation { get; init; }
}

/// <summary>Launch of "Upgrade to 9" on a node (after "Validate"): accepted third-party repositories, cluster name typed.</summary>
public sealed record NodeMajorUpgradeRequest
{
    public IReadOnlyList<string> KeepRepos { get; init; } = [];
    public string? Confirm { get; init; }

    /// <summary>Destination storage per VM with a local disk (like maintenance).</summary>
    public IReadOnlyDictionary<string, string> ArrivalStorages { get; init; } = new Dictionary<string, string>();
}
