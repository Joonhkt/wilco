using System.Text.Json.Serialization;
using Entities.Services;

namespace Entities.Models;

/// <summary>"no subscription" banner of the Proxmox interface (proxmox-widget-toolkit) on a node or a PBS.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SubscriptionNagState>))]
public enum SubscriptionNagState
{
    /// <summary>Not read (key missing, node not joined, unreachable), or file of an unrecognized version.</summary>
    Unknown,

    /// <summary>The banner is displayed at login.</summary>
    Present,

    /// <summary>Removed by the maintenance script.</summary>
    Removed
}

/// <summary>What became of the previous network of a node after a change under automatic return.</summary>
public enum NodeNetworkReturn
{
    /// <summary>Not said (older script) or nothing kept.</summary>
    None,

    /// <summary>Still kept, its timer runs.</summary>
    Waiting,

    /// <summary>Still kept, no timer any more.</summary>
    Alone,

    /// <summary>Its file is back, the node is putting it in service.</summary>
    Trying,

    /// <summary>Its file is back, the node could not put it in service.</summary>
    Stuck,

    /// <summary>Back in service.</summary>
    Back
}

/// <summary>What a node's maintenance script says about itself ("facts" command, read-only).</summary>
public sealed record NodeFacts
{
    public int Version { get; init; }
    public string Node { get; init; } = "";

    /// <summary>"pve", "pbs" or "other".</summary>
    public string Product { get; init; } = "";

    /// <summary>CPU governor in place (cpu0), null if the node does not expose cpufreq (virtual machine, driver missing).</summary>
    public string? Governor { get; init; }

    /// <summary>Governors offered by the node's cpufreq driver.</summary>
    public IReadOnlyList<string> Governors { get; init; } = [];

    /// <summary>Governor restored at boot by the service installed by the script, null if there is none.</summary>
    public string? BootGovernor { get; init; }

    public SubscriptionNagState Nag { get; init; }

    /// <summary>Previous network of the node (core only, never in the API).</summary>
    [JsonIgnore]
    public NodeNetworkReturn NetworkReturn { get; init; }

    /// <summary>Repositories of an unfinished major upgrade still in place (core only, never in the API).</summary>
    [JsonIgnore]
    public bool ReposPending { get; init; }
}

/// <summary>Optimizations of a node or a PBS (CPU governor and Subscription banner tools): state read through the SSH key and choices stored.</summary>
public sealed record NodeTuningDto
{
    /// <summary>Node ("localhost" for a PBS, like its API).</summary>
    public required string Node { get; init; }

    /// <summary>Displayed name: the node, or the name of the PBS.</summary>
    public required string Label { get; init; }

    public bool Online { get; init; } = true;

    /// <summary>Key already tried on this node (fingerprint stored): only these nodes are read and tuned by the optimizations.</summary>
    public bool Joined { get; init; }

    public int? ScriptVersion { get; init; }
    public NodeSshScriptState ScriptState { get; init; }

    /// <summary>Read impossible (node unreachable, script too old…), null otherwise.</summary>
    public string? Error { get; init; }

    public NodeFacts? Facts { get; init; }

    /// <summary>Governor wanted for this node: the one chosen, otherwise the one from the "Optimisations: proposed CPU governor" setting.</summary>
    public required string WantedGovernor { get; init; }

    /// <summary>A governor was chosen for this node (otherwise: the one from the setting).</summary>
    public bool GovernorChosen { get; init; }

    /// <summary>The governor in place is not the wanted one (and the wanted one is offered by the node).</summary>
    public bool GovernorDeviates { get; init; }

    /// <summary>Removing the banner was requested for this node: the removal is reapplied after each update started by the application.</summary>
    public bool NagRemovalWanted { get; init; }
}

/// <summary>Optimizations of the nodes of a datacenter, or of a PBS (a single row).</summary>
public sealed record NodeTuningListDto
{
    public required string EndpointId { get; init; }
    public required string EndpointName { get; init; }
    public EndpointKind Kind { get; init; }

    /// <summary>The maintenance SSH key exists.</summary>
    public bool HasKey { get; init; }

    /// <summary>Demo: commands played by the fake Proxmox.</summary>
    public bool Simulated { get; init; }

    /// <summary>Governor from the "Optimisations: proposed CPU governor" setting.</summary>
    public required string DefaultGovernor { get; init; }

    public IReadOnlyList<NodeTuningDto> Nodes { get; init; } = [];
}

/// <summary>CPU governor to set on a node (and to remember for it).</summary>
public sealed record NodeGovernorRequest
{
    public string Governor { get; init; } = "";

    /// <summary>
    ///     Follow the "Optimizations: proposed CPU governor" setting: the governor from Settings is applied and the node's own choice
    ///     is forgotten (the node will follow a change of the setting); <see cref="Governor" /> is then ignored.
    /// </summary>
    public bool FollowDefault { get; init; }
}
