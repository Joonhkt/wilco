using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- VM services (inventory, VM page, Services page) and QEMU agent ---

    /// <summary>Services of the visible VMs of all datacenters (last background reading).</summary>
    Task<ApiResponse<IReadOnlyList<DatacenterServicesDto>>> GetServicesAsync(CancellationToken ct = default);

    /// <summary>Like <see cref="GetServicesAsync(CancellationToken)" />, new and gone ones over the period (Reports › Services).</summary>
    Task<ApiResponse<IReadOnlyList<DatacenterServicesDto>>> GetServicesAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct = default);

    /// <summary>Background reading in progress (bar of the Services page).</summary>
    Task<ApiResponse<ServicesProgressDto>> GetServicesProgressAsync(CancellationToken ct = default);

    /// <summary>"Run the detection": starts at once the reading of all VMs, in the background (same pass as the 24 h one); progress through <see cref="GetServicesProgressAsync" />.</summary>
    Task<ApiResponse<ServicesDetectStartDto>> DetectServicesAsync(CancellationToken ct = default);

    /// <summary>Services of the visible VMs of a datacenter.</summary>
    Task<ApiResponse<DatacenterServicesDto>> GetDatacenterServicesAsync(string datacenterId, CancellationToken ct = default);

    /// <summary>Services of a VM from the last reading (null: not read yet).</summary>
    Task<ApiResponse<GuestServicesDto?>> GetGuestServicesAsync(string datacenterId, int vmId, CancellationToken ct = default);

    /// <summary>Reads the VM at once.</summary>
    Task<ApiResponse<GuestServicesDto>> RefreshGuestServicesAsync(string datacenterId, int vmId, CancellationToken ct = default);

    /// <summary>Enables / disables the QEMU agent (at the next start).</summary>
    Task<ApiResponse<OperationResult>> SetAgentAsync(string datacenterId, int vmId, bool enabled, CancellationToken ct = default);

    /// <summary>CPU type of the VM and the best one common to the hosts, if it is better.</summary>
    Task<ApiResponse<GuestBalloonDto>> GetGuestBalloonAsync(string datacenterId, int vmId, CancellationToken ct = default);

    Task<ApiResponse<OperationResult>> SetGuestBalloonAsync(string datacenterId, int vmId, long minimumMb, CancellationToken ct = default);

    Task<ApiResponse<OperationResult>> BalloonNowAsync(string datacenterId, int vmId, long targetMb, CancellationToken ct = default);

    Task<ApiResponse<GuestCpuTypeDto>> GetGuestCpuTypeAsync(string datacenterId, int vmId, CancellationToken ct = default);

    /// <summary>Changes the VM's CPU type (at the next cold start).</summary>
    Task<ApiResponse<OperationResult>> SetGuestCpuTypeAsync(string datacenterId, int vmId, string cpuType, CancellationToken ct = default);

    /// <summary>Writes the VM's note (Proxmox description); empty: removes it.</summary>
    Task<ApiResponse<OperationResult>> SetGuestNotesAsync(string datacenterId, int vmId, string notes, CancellationToken ct = default);

    /// <summary>VM tags replaced; empty: all removed.</summary>
    Task<ApiResponse<OperationResult>> SetGuestTagsAsync(string datacenterId, int vmId, IReadOnlyList<string> tags, CancellationToken ct = default);

    /// <summary>VM pool changed; empty: removed from its pool.</summary>
    Task<ApiResponse<OperationResult>> SetGuestPoolAsync(string datacenterId, int vmId, string pool, CancellationToken ct = default);

    /// <summary>Pools (with their client) and tags of the datacenter, for the "Tags and pool" window of the page.</summary>
    Task<ApiResponse<GuestPoolTagsOptionsDto>> GetGuestPoolTagsOptionsAsync(string datacenterId, int vmId, CancellationToken ct = default);

    /// <summary>VM firewall: enabled or not, policies, rules.</summary>
    Task<ApiResponse<GuestFirewallDto>> GetGuestFirewallAsync(string datacenterId, int vmId, CancellationToken ct = default);

    /// <summary>Enables or disables the VM firewall.</summary>
    Task<ApiResponse<OperationResult>> SetGuestFirewallAsync(string datacenterId, int vmId, bool enabled, CancellationToken ct = default);

    /// <summary>Adds a rule at the top of the VM firewall.</summary>
    Task<ApiResponse<OperationResult>> AddGuestFirewallRuleAsync(string datacenterId, int vmId, FirewallRuleRequest request, CancellationToken ct = default);

    /// <summary>Edits the rule at this position (version read in <see cref="FirewallRuleRequest.Digest" />).</summary>
    Task<ApiResponse<OperationResult>> UpdateGuestFirewallRuleAsync(string datacenterId, int vmId, int pos, FirewallRuleRequest request, CancellationToken ct = default);

    /// <summary>Deletes the rule at this position (refused if the list has changed since it was read).</summary>
    Task<ApiResponse<OperationResult>> DeleteGuestFirewallRuleAsync(string datacenterId, int vmId, int pos, string? digest, CancellationToken ct = default);

    /// <summary>Links between services (Links view) and their sources.</summary>
    Task<ApiResponse<LinksDto>> GetLinksAsync(CancellationToken ct = default);

    /// <summary>Links of a VM (VM page).</summary>
    Task<ApiResponse<LinksDto>> GetGuestLinksAsync(string datacenterId, int vmId, CancellationToken ct = default);
}
