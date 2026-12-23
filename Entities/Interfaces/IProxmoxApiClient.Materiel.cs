using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- Hardware of a host through its IPMI (Hardware step of "Add a node", node page) ---

    /// <summary>Saved card (without password) and hardware read through it: power, firmware compared with the catalog.</summary>
    Task<ApiResponse<NodeHardwareDto>> GetNodeHardwareAsync(string datacenterId, string node, CancellationToken ct = default);

    /// <summary>Saves the IPMI (empty password: kept); returns the hardware read again.</summary>
    Task<ApiResponse<NodeHardwareDto>> SaveManagementCardAsync(string datacenterId, string node, ManagementCardRequest request, CancellationToken ct = default);

    /// <summary>"Test" the entered card, without saving anything (empty password: the one of the saved card).</summary>
    Task<ApiResponse<ManagementCardTestDto>> TestManagementCardAsync(string datacenterId, string node, ManagementCardRequest request, CancellationToken ct = default);

    /// <summary>Starts the powered-off host through its card: arming required.</summary>
    Task<ApiResponse<NodeHardwareDto>> PowerOnNodeAsync(string datacenterId, string node, CancellationToken ct = default);

    /// <summary>Cleanly shuts down the powered-on host through its card (no running VM): arming required.</summary>
    Task<ApiResponse<NodeHardwareDto>> PowerOffNodeAsync(string datacenterId, string node, CancellationToken ct = default);

    /// <summary>Last entries of the card's event log, most recent first.</summary>
    /// <summary>Host hardware for sizing an upgrade (processor, memory with its slots, disks): read-only, an unreadable part stays empty.</summary>
    Task<ApiResponse<NodeHardwareSpecs>> GetNodeHardwareSpecsAsync(string datacenterId, string node, CancellationToken ct = default);

    Task<ApiResponse<IReadOnlyList<HardwareEventDto>>> GetNodeHardwareEventsAsync(string datacenterId, string node, CancellationToken ct = default);

    /// <summary>Forced reboot, through the card, of a frozen host that is offline for Proxmox.</summary>
    Task<ApiResponse<NodeHardwareDto>> PowerCycleNodeAsync(string datacenterId, string node, CancellationToken ct = default);

    /// <summary>Updates the firmware (all those needing an update if no key is given) in a job, node emptied first if requested: arming required.</summary>
    Task<ApiResponse<JobDto>> UpdateNodeFirmwareAsync(string datacenterId, string node, FirmwareUpdateRequest request, CancellationToken ct = default);
}
