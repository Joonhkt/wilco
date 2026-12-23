using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Links of a VM (Reports › Services by VM, diagram of the VM page): is it this VM, what it uses, who uses it, its databases without a link.
///     Pure core, tested.
/// </summary>
public static class ServicesReportLinkRules
{
    /// <summary>The end of the link is this VM of this datacenter.</summary>
    public static bool IsVm(LinkEndDto end, string? datacenterId, int vmId) => end.Kind == LinkEndKind.Vm && end.DatacenterId == datacenterId && end.VmId == vmId;

    /// <summary>The VM has at least one link, incoming or outgoing.</summary>
    public static bool Linked(IEnumerable<GuestLinkDto> links, string datacenterId, int vmId) =>
        links.Any(l => IsVm(l.From, datacenterId, vmId) || IsVm(l.To, datacenterId, vmId));

    /// <summary>Links that the VM uses (it is their source).</summary>
    public static List<GuestLinkDto> UsesOf(IEnumerable<GuestLinkDto> links, string datacenterId, int vmId) =>
        links.Where(l => IsVm(l.From, datacenterId, vmId)).ToList();

    /// <summary>Links that target the VM.</summary>
    public static List<GuestLinkDto> UsedByOf(IEnumerable<GuestLinkDto> links, string datacenterId, int vmId) =>
        links.Where(l => IsVm(l.To, datacenterId, vmId)).ToList();

    /// <summary>Databases of the VM on which no incoming link has been seen.</summary>
    public static List<string> UnusedDatabases(GuestServicesDto guest, IReadOnlyList<GuestLinkDto> usedBy) =>
        guest.Services.SelectMany(s => s.Databases).Where(db => usedBy.All(l => l.Database != db)).Distinct().ToList();
}
