using Entities.Constants;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Tools of an account limited to pools or VMs of a datacenter (it only sees the tools of its VMs): pure core shared by the Tools page
///     and the API. Only the "VM object" tools open, each with the feature of its action on each VM (the one of the VM page); the "Tools"
///     feature is still granted on a whole datacenter, nothing changes for those who have it there.
/// </summary>
public static class ToolPerimeterRules
{
    /// <summary>Feature of the action of a "VM object" tool on each VM; null: infrastructure tool (nodes, cluster), never opened.</summary>
    public static string? GuestFunction(string? tool) => tool switch
    {
        ToolIds.Onboot or ToolIds.OsType or ToolIds.CloudInit => Capabilities.VmConfig,
        ToolIds.DiskMove => Capabilities.VmDisks,
        _ => null
    };

    /// <summary>Features required on each VM run on: the one of the action, plus "Lifecycle" when "OS type" restarts the VMs.</summary>
    public static IReadOnlyList<string> LaunchFunctions(string tool, bool option) =>
        GuestFunction(tool) is not { } function ? []
        : tool == ToolIds.OsType && option ? [function, Capabilities.VmPower]
        : [function];

    /// <summary>The person does not read the whole datacenter for <paramref name="scope" />: their tools are reduced to their VMs.</summary>
    public static bool Limited(AccessScope scope, string datacenterId) => !scope.CoversDatacenter(datacenterId);

    /// <summary>Tool open to a limited account on this datacenter: "VM object" tool and the feature of its action somewhere in the datacenter.</summary>
    public static bool Opens(string? tool, Func<string, AccessScope> scopeOf, string datacenterId) =>
        GuestFunction(tool) is { } function && scopeOf(function).TouchesDatacenter(datacenterId);

    /// <summary>VM kept for a limited account: they see it and have every required feature on it (VM from elsewhere: never listed).</summary>
    public static bool Covers(AccessScope read, IEnumerable<AccessScope> gestures, string datacenterId, int vmId, string? pool) =>
        read.CoversGuest(datacenterId, vmId, pool) && gestures.All(g => g.CoversGuest(datacenterId, vmId, pool));
}
