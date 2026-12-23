using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     MCP tools "Writes: configuration of a VM": responses of the tools that change a VM (start, agent, CPU, I/O, cards, note, tags, pool,
///     protection, template, CD, disks, boot order, cloud-init, options of a container). Short text, never a repeated argument that could be
///     a secret.
/// </summary>
public static partial class InfraMcpRules
{
    /// <summary>
    ///     Key typed back by the person to remove a named item of the VM (disk "scsi1", card "net1"): the same rule as the screen
    ///     (case and surrounding spaces ignored), refusal without doing anything otherwise.
    /// </summary>
    public static bool ConfirmsKey(string key, string? typed) => key.Trim().Length > 0 && ConfirmNameRules.Matches(typed, key.Trim());

    /// <summary>Job launched by a tool: the common sentence (<see cref="Job(string, JobDto)" />) then its identifier, to follow with wait_job or get_job.</summary>
    public static string EcrJob(string what, JobDto job)
    {
        ArgumentNullException.ThrowIfNull(job);
        return Job(what, job) + string.Format(C, Messages.Mcp_EcrVm_JobId, job.Id);
    }

    /// <summary>
    ///     Disk modified by a tool: like the window, which starts from the current settings of the disk (<see cref="DiskEditRules.Current" />);
    ///     an omitted value (null) keeps its own, empty text: the Proxmox default.
    /// </summary>
    public static UpdateDiskRequest DiskEdit(UpdateDiskRequest current, string? cache, string? aio, bool? discard, bool? ssd, bool? ioThread, bool? backup)
    {
        ArgumentNullException.ThrowIfNull(current);
        return current with
        {
            Cache = cache?.Trim() ?? current.Cache,
            Aio = aio?.Trim() ?? current.Aio,
            Discard = discard ?? current.Discard,
            Ssd = ssd ?? current.Ssd,
            IoThread = ioThread ?? current.IoThread,
            Backup = backup ?? current.Backup
        };
    }

    /// <summary>
    ///     Network card modified by a tool: like the window, which starts from the current card; an omitted value (null) keeps its own, 0
    ///     removes the VLAN, the rate or the MTU; empty model and MAC: kept by the service.
    /// </summary>
    public static UpdateNetworkRequest NetworkEdit(GuestNetwork current, string? bridge, int? vlan, string? model, string? mac, int? rateMbps, int? mtu, bool? firewall)
    {
        ArgumentNullException.ThrowIfNull(current);
        static int? Kept(int? wanted, int? now) => wanted is null ? now : wanted == 0 ? null : wanted;
        return new UpdateNetworkRequest
        {
            Bridge = TextRules.NullIfBlank(bridge) ?? current.Bridge ?? "",
            VlanTag = Kept(vlan, current.VlanTag),
            Model = model?.Trim() ?? "",
            Mac = TextRules.NullIfBlank(mac),
            RateMbps = Kept(rateMbps, current.RateMbps),
            Mtu = Kept(mtu, current.Mtu),
            Firewall = firewall ?? current.Firewall
        };
    }

    /// <summary>
    ///     Options of a container changed by a tool: like the Options card, which starts from the current settings; an omitted value (null) keeps
    ///     its own; empty DNS or domain: those of the host; omitted IPv6: net0 unchanged.
    /// </summary>
    public static UpdateContainerOptionsRequest ContainerOptionsEdit(GuestContainerOptions current, int? swapMb, string? nameserver, string? searchdomain,
        string? ip6Mode, string? ip6Address, string? ip6Gateway, IReadOnlyList<string>? features, string? console)
    {
        ArgumentNullException.ThrowIfNull(current);
        return new UpdateContainerOptionsRequest
        {
            SwapMb = swapMb ?? current.SwapMb,
            Nameserver = nameserver is null ? current.Nameserver : TextRules.NullIfBlank(nameserver),
            Searchdomain = searchdomain is null ? current.Searchdomain : TextRules.NullIfBlank(searchdomain),
            Ip6Mode = TextRules.NullIfBlank(ip6Mode),
            Ip6Address = TextRules.NullIfBlank(ip6Address),
            Ip6Gateway = TextRules.NullIfBlank(ip6Gateway),
            Features = features is null ? current.Features : [.. features.Select(f => f.Trim()).Where(f => f.Length > 0)],
            Console = TextRules.NullIfBlank(console) ?? current.Console
        };
    }
}
