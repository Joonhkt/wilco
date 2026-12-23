using System.Globalization;
using System.Net;
using System.Net.Sockets;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     "Ready to use" templates of New VM (pure core): wilco sets the IP and the system name there itself (cloud-init drive;
///     Windows: cloudbase-init, recognized by this same drive); the others are "to finish by hand", cloned as is.
/// </summary>
public static class TemplateReadinessRules
{
    /// <summary>Can wilco set the IP and system name of the cloned VM (cloud-init drive present)?</summary>
    public static bool IsReady(CloudTemplateDto template)
    {
        ArgumentNullException.ThrowIfNull(template);
        return template.CloudInitDrive;
    }

    /// <summary>Why the template is "to finish by hand" (hover, line under the list); null if it is ready to use.</summary>
    public static string? ManualReason(CloudTemplateDto template) =>
        IsReady(template) ? null : template.Windows ? Messages.NewVm_Manual_NoCloudbase : Messages.NewVm_Manual_NoCloudInit;

    /// <summary>
    ///     Node to take to clone this template ("Open New VM" link of the wizard): its own if it is local and is not the chosen node;
    ///     null otherwise.
    /// </summary>
    public static string? PreselectNode(CloudTemplateDto template, string? node)
    {
        ArgumentNullException.ThrowIfNull(template);
        return !template.Shared && template.Node != node ? template.Node : null;
    }

    /// <summary>Sorted in-house templates: tagged "pret-a-l-emploi" first, then ready to use, then to finish by hand, each by name.</summary>
    public static IReadOnlyList<CloudTemplateDto> Ordered(IEnumerable<CloudTemplateDto> templates) =>
    [
        .. NewVmSourceRules.HomeTemplates(templates).OrderByDescending(t => t.ReadyTag).ThenByDescending(IsReady)
    ];

    /// <summary>
    ///     Refusal to clone an in-house template: only a disk local to another node (a template to finish by hand is cloned as is,
    ///     without initial configuration).
    /// </summary>
    public static string? CloneRefusal(CloudTemplateDto template, string? node)
    {
        ArgumentNullException.ThrowIfNull(template);
        return !template.Shared && template.Node != node ? string.Format(CultureInfo.CurrentCulture, Messages.NewVm_Template_OtherNode, template.Node) : null;
    }

    /// <summary>
    ///     In-house template taken by default (image missing from the node): the first ready to use one that the node can clone; null
    ///     otherwise.
    /// </summary>
    public static int? DefaultTemplate(IEnumerable<CloudTemplateDto> templates, string? node) =>
        Ordered(templates).FirstOrDefault(t => IsReady(t) && CloneRefusal(t, node) is null)?.VmId;

    /// <summary>net0 card of the initial configuration: DHCP, or the fixed address and the gateway of the network.</summary>
    public static CloudInitNicRequest FirstNic(bool dhcp, string address, string gateway) =>
        dhcp
            ? new CloudInitNicRequest { Key = "net0", Mode = CloudInitAddressMode.Dhcp }
            : new CloudInitNicRequest { Key = "net0", Mode = CloudInitAddressMode.Static, Address = address, Gateway = gateway };

    /// <summary>
    ///     Wait for the IP given by the agent after startup ("ready: IP"): VM started, ready to use, QEMU agent requested, wait
    ///     set above 0 s.
    /// </summary>
    public static bool WaitsForAddress(CloudTemplateDto template, bool start, int waitSeconds)
    {
        ArgumentNullException.ThrowIfNull(template);
        return start && IsReady(template) && template.Agent && waitSeconds > 0;
    }

    /// <summary>
    ///     Address announced "ready: IP": the fixed IP set if the agent sees it, otherwise the first IPv4 (excluding loopback and 169.254); null as long as
    ///     the agent gives none.
    /// </summary>
    public static string? ReadyAddress(IEnumerable<string> agentAddresses, string? expected)
    {
        ArgumentNullException.ThrowIfNull(agentAddresses);
        var v4 = agentAddresses.Where(IsUsableIpv4).ToList();
        var wanted = expected?.Split('/')[0].Trim();
        return v4.FirstOrDefault(a => string.Equals(a, wanted, StringComparison.Ordinal)) ?? v4.FirstOrDefault();
    }

    private static bool IsUsableIpv4(string address) =>
        IPAddress.TryParse(address, out var ip) && ip.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ip) && ip.GetAddressBytes() is not [169, 254, ..];
}
