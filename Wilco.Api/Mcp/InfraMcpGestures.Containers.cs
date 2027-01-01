using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using Wilco.Api.Controllers;

namespace Wilco.Api.Mcp;

/// <summary>Creation of an LXC container through the MCP server: same service, same checks and same arming as "New LXC".</summary>
internal sealed partial class InfraMcpGestures
{
    [McpServerTool(Name = "create_container", Title = "Create a container", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Create an LXC container (New LXC window): template or appliance, unprivileged; on a VNet (octet) or a bridge (vlan, ip, gateway). Root password or SSH keys. See get_new_vm_options. A job." + Arming)]
    [McpMirror(typeof(NewVmController), nameof(NewVmController.CreateContainerAsync))]
    public Task<string> CreateContainerAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("Container host name: letters, digits and '-'.")] [Required] [MaxLength(63)] string name,
        [Description("Node name.")] [Required] [MaxLength(64)] string node,
        [Description("Root disk storage on that node (see get_new_vm_options, container storages).")] [Required] [MaxLength(64)] string storage,
        [Description("Number of vCPU.")] [Range(1, 512)] int cores,
        [Description("RAM in MiB, by steps of 512.")] [Range(NewLxcRules.MemoryStepMb, 4194304)] int memoryMb,
        [Description("Root disk in GiB.")] [Range(NewLxcRules.MinRootGb, 65536)] int diskGb,
        [Description("Template volume id already on the node (e.g. local:vztmpl/debian-12-standard_12.7-1_amd64.tar.zst). Give template or appliance.")] [MaxLength(256)] string? template = null,
        [Description("Template file of the Proxmox repository, downloaded first (see get_new_vm_options). Give template or appliance.")] [MaxLength(256)] string? appliance = null,
        [Description("Storage of the node that receives the downloaded appliance (appliance only).")] [MaxLength(64)] string? downloadStorage = null,
        [Description("Root password (at least 5 characters). Never logged. Give a password or sshKeys.")] [MaxLength(256)] string? password = null,
        [Description("SSH public keys for root. Give a password or sshKeys.")] string[]? sshKeys = null,
        [Description("Start the container once created (default true).")] bool start = true,
        [Description("Proxmox pool for the new container (see get_new_vm_options). Omit for none.")] [MaxLength(64)] string? pool = null,
        [Description("Tags: lowercase letters, digits and - _ + . (see get_new_vm_options for the existing ones).")] string[]? tags = null,
        [Description("VNet name. Give vnet (with octet) or bridge.")] [MaxLength(64)] string? vnet = null,
        [Description("VNet only: last number of the fixed IP on the VNet (see get_new_vm_options for a free one).")] [Range(1, 254)] int? octet = null,
        [Description("Bridge of the node (vmbr0...), instead of a VNet. Give vnet or bridge.")] [MaxLength(64)] string? bridge = null,
        [Description("Bridge only: VLAN tag 1 to 4094; omit for none.")] [Range(1, 4094)] int? vlan = null,
        [Description("Bridge only: IPv4 in CIDR (10.0.0.5/24) or 'dhcp' (default).")] [MaxLength(64)] string? ip = null,
        [Description("Bridge only, with a fixed ip: IPv4 gateway.")] [MaxLength(64)] string? gateway = null,
        CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await gate.DatacenterAsync(datacenter, ct, Tool());
            await gate.CheckAsync(Mirror(), new McpTarget(dc.Id), Tool(), true, ct);
            if (string.IsNullOrWhiteSpace(template) == string.IsNullOrWhiteSpace(appliance))
                throw new McpException(Messages.Error_Mcp_CtSourceMissing);
            var onBridge = EnsureOneNetwork(vnet, octet, bridge, vlan, ip, gateway);
            var record = await inventory.GetDatacenterAsync(dc.Id, ct);
            var request = new NewLxcRequest
            {
                Name = name.Trim(), Node = node.Trim(), Storage = storage.Trim(), Vnet = onBridge ? "" : vnet!.Trim(), Octet = octet ?? 0,
                Bridge = onBridge ? bridge!.Trim() : null, VlanTag = onBridge ? vlan : null, Ip = onBridge ? ip?.Trim() : null,
                Gateway = onBridge ? gateway?.Trim() : null, Cores = cores, MemoryMb = memoryMb,
                DiskGb = diskGb, Template = TextRules.NullIfBlank(template),
                Appliance = TextRules.NullIfBlank(appliance),
                DownloadStorage = TextRules.NullIfBlank(downloadStorage),
                Password = string.IsNullOrEmpty(password) ? null : password, SshKeys = sshKeys ?? [], Start = start,
                Pool = TextRules.NullIfBlank(pool), Tags = tags ?? []
            };
            return await gate.RunArmedAsync([new McpGesture(record, TokenArmingRules.Create, null, request.Name)], async () =>
                InfraMcpRules.Job(string.Format(C, Messages.Mcp_What_Create, request.Name), await newVms.CreateContainerAsync(dc.Id, request, gate.User, ct)), ct);
        });

    /// <summary>
    ///     Network of a creation: a VNet (with its octet) or a bridge of the node (true), never both; input checked before arming, bridge re-read on
    ///     the node afterwards.
    /// </summary>
    private static bool EnsureOneNetwork(string? vnet, int? octet, string? bridge, int? vlan, string? ip, string? gateway)
    {
        var onBridge = !string.IsNullOrWhiteSpace(bridge);
        if (onBridge == !string.IsNullOrWhiteSpace(vnet)
            || (onBridge ? octet is not null : octet is null || vlan is not null || ip is not null || gateway is not null))
            throw new McpException(Messages.Error_Mcp_CtNetworkMissing);
        if (onBridge && Entities.Validation.ProxmoxValidator.NewLxcBridge(bridge!.Trim(), vlan, ip, gateway) is { } bridgeError)
            throw new McpException(bridgeError);
        return onBridge;
    }
}
