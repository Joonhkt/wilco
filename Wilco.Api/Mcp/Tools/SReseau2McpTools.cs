using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Server;
using Wilco.Api.Auth;
using Wilco.Api.Controllers;
using Wilco.Api.Services;
using static Wilco.Api.Mcp.Tools.SensitiveMcpSteps;

namespace Wilco.Api.Mcp.Tools;

/// <summary>
///     MCP tools "Sensitive actions: SDN": zones, VNets and subnets written as pending, addresses reserved or released,
///     changes applied (preview then previewId) or cancelled, "New VNet". Each tool takes over the checks of its API action
///     (<see cref="McpMirrorAttribute" />), then the arming as on screen (object and value named in the request) and the same service.
/// </summary>
[McpServerToolType]
[Authorize(Roles = UserRoles.ReadInventory)]
internal sealed class SReseau2McpTools(InfraMcpGate gate, IInventoryService inventory, ISdnService sdn, ILogger<SReseau2McpTools> logger)
{
    private const string Dc = InfraMcpTools.DatacenterHelp;
    private const string Arming = InfraMcpGestures.Arming;
    private const string Typed = "The exact name, typed by the user to confirm (never filled in by you).";
    private const string Vnet = "VNet name (see get_sdn).";
    private const string Pending = " Written as pending: apply with apply_sdn.";

    private static CultureInfo C => CultureInfo.CurrentCulture;

    // ------------------------------------------------------------------ zones

    [McpServerTool(Name = "create_sdn_zone", Title = "Create an SDN zone", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Create an SDN zone (simple, vlan, qinq or vxlan) on a bridge or VXLAN peers." + Pending + Arming)]
    [McpMirror(typeof(SdnController), nameof(SdnController.CreateZoneAsync))]
    public Task<string> CreateSdnZoneAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("Zone name.")] [Required] [MaxLength(8)] string name,
        [Description("Type.")] [Required] [AllowedValues("simple", "vlan", "qinq", "vxlan")] string type,
        [Description("Bridge of the nodes (vlan, qinq).")] [MaxLength(64)] string? bridge = null,
        [Description("VXLAN peers, node addresses.")] [MaxLength(1000)] string? peers = null,
        [Description("MTU.")] [Range(576, 65520)] int? mtu = null,
        [Description("QinQ service VLAN.")] [Range(1, 4094)] int? tag = null,
        [Description("QinQ protocol (802.1q or 802.1ad).")] [MaxLength(16)] string? vlanProtocol = null,
        [Description("Nodes where the zone exists; omit for all.")] [MaxLength(64)] string[]? nodes = null,
        [Description("IPAM (default pve).")] [MaxLength(64)] string? ipam = null,
        [Description("DNS server.")] [MaxLength(64)] string? dns = null,
        [Description("Reverse DNS server.")] [MaxLength(64)] string? reverseDns = null,
        [Description("DNS zone.")] [MaxLength(255)] string? dnsZone = null,
        [Description("Automatic DHCP (simple zone).")] bool dhcp = false, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await CheckedAsync(gate, GetType(), nameof(CreateSdnZoneAsync), datacenter, ct);
            var request = InfraMcpRules.SdnZone(null, name, type, bridge, peers, mtu, tag, vlanProtocol, nodes, ipam, dns, reverseDns, dnsZone, dhcp);
            return await ArmedAsync(gate, inventory, GetType(), nameof(CreateSdnZoneAsync), dc, TokenArmingRules.SdnZoneCreate, InfraMcpRules.SdnZoneName(request),
                async () => Saved(Messages.Mcp_SReseau_Zone, request.Name, await sdn.SaveZoneAsync(dc.Id, null, request, gate.User, ct)), ct);
        });

    [McpServerTool(Name = "update_sdn_zone", Title = "Change an SDN zone", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Change an SDN zone (type unchanged); what is left out is kept, an empty text removes the value." + Pending + Arming)]
    [McpMirror(typeof(SdnController), nameof(SdnController.UpdateZoneAsync))]
    public Task<string> UpdateSdnZoneAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("Zone name.")] [Required] [MaxLength(8)] string zone,
        [Description("Bridge.")] [MaxLength(64)] string? bridge = null,
        [Description("VXLAN peers.")] [MaxLength(1000)] string? peers = null,
        [Description("MTU.")] [Range(576, 65520)] int? mtu = null,
        [Description("QinQ service VLAN.")] [Range(1, 4094)] int? tag = null,
        [Description("QinQ protocol.")] [MaxLength(16)] string? vlanProtocol = null,
        [Description("Nodes; empty for all.")] [MaxLength(64)] string[]? nodes = null,
        [Description("IPAM.")] [MaxLength(64)] string? ipam = null,
        [Description("DNS server.")] [MaxLength(64)] string? dns = null,
        [Description("Reverse DNS server.")] [MaxLength(64)] string? reverseDns = null,
        [Description("DNS zone.")] [MaxLength(255)] string? dnsZone = null,
        [Description("Automatic DHCP.")] bool? dhcp = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await CheckedAsync(gate, GetType(), nameof(UpdateSdnZoneAsync), datacenter, ct);
            var name = zone.Trim();
            var current = (await sdn.GetPageAsync(dc.Id, ct)).Zones.FirstOrDefault(z => z.Name == name);
            var request = InfraMcpRules.SdnZone(current, name, null, bridge, peers, mtu, tag, vlanProtocol, nodes, ipam, dns, reverseDns, dnsZone, dhcp);
            return await ArmedAsync(gate, inventory, GetType(), nameof(UpdateSdnZoneAsync), dc, TokenArmingRules.SdnZoneEdit, InfraMcpRules.SdnZoneName(request),
                async () => Saved(Messages.Mcp_SReseau_Zone, name, await sdn.SaveZoneAsync(dc.Id, name, request, gate.User, ct)), ct);
        });

    [McpServerTool(Name = "delete_sdn_zone", Title = "Delete an SDN zone", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Delete an SDN zone without VNet; ask the user to type its name as confirmName." + Pending + Arming)]
    [McpMirror(typeof(SdnController), nameof(SdnController.DeleteZoneAsync))]
    public Task<string> DeleteSdnZoneAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("Zone name.")] [Required] [MaxLength(8)] string zone,
        [Description(Typed)] [Required] [MaxLength(64)] string confirmName, CancellationToken ct = default) =>
        DeleteAsync(nameof(DeleteSdnZoneAsync), datacenter, SdnKind.Zone, zone, confirmName, TokenArmingRules.SdnZoneDelete, Messages.Mcp_SReseau_Zone, ct);

    // ------------------------------------------------------------------ VNets

    [McpServerTool(Name = "create_sdn_vnet", Title = "Create a VNet", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Create a VNet in a zone (tag: VLAN or VXLAN number). All in one job: create_sdn_vnet_job." + Pending + Arming)]
    [McpMirror(typeof(SdnController), nameof(SdnController.CreateVnetAsync))]
    public Task<string> CreateSdnVnetAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("VNet name.")] [Required] [MaxLength(8)] string name,
        [Description("Zone.")] [Required] [MaxLength(8)] string zone,
        [Description("VLAN or VXLAN number.")] [Range(1, 16777215)] int? tag = null,
        [Description("Alias.")] [MaxLength(255)] string? alias = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await CheckedAsync(gate, GetType(), nameof(CreateSdnVnetAsync), datacenter, ct);
            var request = InfraMcpRules.SdnVnet(null, name, zone, tag, alias);
            return await ArmedAsync(gate, inventory, GetType(), nameof(CreateSdnVnetAsync), dc, TokenArmingRules.SdnVnetCreate, InfraMcpRules.SdnVnetName(request),
                async () => Saved(Messages.Mcp_SReseau_Vnet, request.Name, await sdn.SaveVnetAsync(dc.Id, null, request, gate.User, ct)), ct);
        });

    [McpServerTool(Name = "update_sdn_vnet", Title = "Change a VNet", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Change a VNet (zone, number, alias); what is left out is kept, tag 0 removes the number." + Pending + Arming)]
    [McpMirror(typeof(SdnController), nameof(SdnController.UpdateVnetAsync))]
    public Task<string> UpdateSdnVnetAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vnet)] [Required] [MaxLength(8)] string vnet,
        [Description("Zone.")] [MaxLength(8)] string? zone = null,
        [Description("VLAN or VXLAN number; 0 for none.")] [Range(0, 16777215)] int? tag = null,
        [Description("Alias; empty to remove.")] [MaxLength(255)] string? alias = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await CheckedAsync(gate, GetType(), nameof(UpdateSdnVnetAsync), datacenter, ct);
            var name = vnet.Trim();
            var current = (await sdn.GetPageAsync(dc.Id, ct)).Vnets.FirstOrDefault(v => v.Name == name);
            var request = InfraMcpRules.SdnVnet(current, name, zone, tag, alias);
            return await ArmedAsync(gate, inventory, GetType(), nameof(UpdateSdnVnetAsync), dc, TokenArmingRules.SdnVnetEdit, InfraMcpRules.SdnVnetName(request),
                async () => Saved(Messages.Mcp_SReseau_Vnet, name, await sdn.SaveVnetAsync(dc.Id, name, request, gate.User, ct)), ct);
        });

    [McpServerTool(Name = "delete_sdn_vnet", Title = "Delete a VNet", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Delete a VNet without subnet; ask the user to type its name as confirmName." + Pending + Arming)]
    [McpMirror(typeof(SdnController), nameof(SdnController.DeleteVnetAsync))]
    public Task<string> DeleteSdnVnetAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vnet)] [Required] [MaxLength(8)] string vnet,
        [Description(Typed)] [Required] [MaxLength(64)] string confirmName, CancellationToken ct = default) =>
        DeleteAsync(nameof(DeleteSdnVnetAsync), datacenter, SdnKind.Vnet, vnet, confirmName, TokenArmingRules.SdnVnetDelete, Messages.Mcp_SReseau_Vnet, ct);

    // ------------------------------------------------------------------ subnets and addresses

    [McpServerTool(Name = "create_sdn_subnet", Title = "Create a subnet", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Create a subnet of a VNet: network, gateway, SNAT, DHCP range (simple zone only)." + Pending + Arming)]
    [McpMirror(typeof(SdnController), nameof(SdnController.CreateSubnetAsync))]
    public Task<string> CreateSdnSubnetAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vnet)] [Required] [MaxLength(8)] string vnet,
        [Description("Network, CIDR (10.0.140.0/24).")] [Required] [MaxLength(64)] string cidr,
        [Description("Gateway.")] [MaxLength(64)] string? gateway = null,
        [Description("SNAT.")] bool snat = false,
        [Description("DHCP range start.")] [MaxLength(64)] string? dhcpStart = null,
        [Description("DHCP range end.")] [MaxLength(64)] string? dhcpEnd = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await CheckedAsync(gate, GetType(), nameof(CreateSdnSubnetAsync), datacenter, ct);
            var parent = vnet.Trim();
            var request = InfraMcpRules.SdnSubnet(null, cidr, gateway, snat, dhcpStart, dhcpEnd);
            return await ArmedAsync(gate, inventory, GetType(), nameof(CreateSdnSubnetAsync), dc, TokenArmingRules.SdnSubnetCreate,
                InfraMcpRules.SdnSubnetName(parent, request),
                async () => Saved(Messages.Mcp_SReseau_Subnet, request.Cidr, await sdn.SaveSubnetAsync(dc.Id, parent, null, request, gate.User, ct)), ct);
        });

    [McpServerTool(Name = "update_sdn_subnet", Title = "Change a subnet", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Change a subnet (network unchanged): gateway, SNAT, DHCP range; what is left out is kept, an empty text removes the value." +
                 Pending + Arming)]
    [McpMirror(typeof(SdnController), nameof(SdnController.UpdateSubnetAsync))]
    public Task<string> UpdateSdnSubnetAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vnet)] [Required] [MaxLength(8)] string vnet,
        [Description("Proxmox id of the subnet (see get_sdn).")] [Required] [MaxLength(128)] string subnet,
        [Description("Gateway.")] [MaxLength(64)] string? gateway = null,
        [Description("SNAT.")] bool? snat = null,
        [Description("DHCP range start.")] [MaxLength(64)] string? dhcpStart = null,
        [Description("DHCP range end.")] [MaxLength(64)] string? dhcpEnd = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await CheckedAsync(gate, GetType(), nameof(UpdateSdnSubnetAsync), datacenter, ct);
            var (parent, id) = (vnet.Trim(), subnet.Trim());
            var current = (await sdn.GetPageAsync(dc.Id, ct)).Subnets.FirstOrDefault(s => s.Vnet == parent && s.Id == id);
            var request = InfraMcpRules.SdnSubnet(current, id, gateway, snat, dhcpStart, dhcpEnd);
            return await ArmedAsync(gate, inventory, GetType(), nameof(UpdateSdnSubnetAsync), dc, TokenArmingRules.SdnSubnetEdit,
                InfraMcpRules.SdnSubnetName(parent, request),
                async () => Saved(Messages.Mcp_SReseau_Subnet, request.Cidr, await sdn.SaveSubnetAsync(dc.Id, parent, id, request, gate.User, ct)), ct);
        });

    [McpServerTool(Name = "reserve_sdn_ip", Title = "Reserve a VNet address", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Reserve an address in the IPAM of a VNet (see get_sdn_vnet_ips for the first free one), MAC optional." + Arming)]
    [McpMirror(typeof(SdnController), nameof(SdnController.ReserveIpAsync))]
    public Task<string> ReserveSdnIpAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vnet)] [Required] [MaxLength(8)] string vnet,
        [Description("Address.")] [Required] [MaxLength(64)] string ip,
        [Description("MAC address.")] [MaxLength(17)] string? mac = null, CancellationToken ct = default) =>
        IpAsync(nameof(ReserveSdnIpAsync), datacenter, vnet, ip, mac, TokenArmingRules.SdnIpReserve, sdn.ReserveIpAsync, ct);

    [McpServerTool(Name = "release_sdn_ip", Title = "Release a reserved VNet address", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Release an address reserved by hand in the IPAM of a VNet; a VM address or a gateway is refused." + Arming)]
    [McpMirror(typeof(SdnController), nameof(SdnController.ReleaseIpAsync))]
    public Task<string> ReleaseSdnIpAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vnet)] [Required] [MaxLength(8)] string vnet,
        [Description("Address.")] [Required] [MaxLength(64)] string ip,
        [Description("MAC address, as reserved.")] [MaxLength(17)] string? mac = null, CancellationToken ct = default) =>
        IpAsync(nameof(ReleaseSdnIpAsync), datacenter, vnet, ip, mac, TokenArmingRules.SdnIpRelease, sdn.ReleaseIpAsync, ct);

    // ------------------------------------------------------------------ appliquer, annuler, nouveau VNet

    [McpServerTool(Name = "apply_sdn", Title = "Apply the SDN changes", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Apply the pending SDN changes to every node. First call: the changes and a previewId; call again with it once the " +
                 "user agreed. Returns the job (wait_job)." + Arming)]
    [McpMirror(typeof(SdnController), nameof(SdnController.ApplyAsync))]
    public Task<string> ApplySdnAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("previewId of the preview just shown, once the user agreed.")] [MaxLength(McpPreviewRules.Length)] string? previewId = null,
        [Description("Lines at most in the preview (default 100).")] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await CheckedAsync(gate, GetType(), nameof(ApplySdnAsync), datacenter, ct);
            // The changes re-read right now: what the person saw must be what will be applied (identifier derived from the preview).
            var page = await sdn.GetPageAsync(dc.Id, ct);
            var id = InfraMcpRules.SdnPreviewId("apply_sdn", dc.Id, page);
            if (!McpPreviewRules.Check(id, previewId) || InfraMcpRules.SdnPending(page).Count == 0)
                return InfraMcpRules.SdnPreview(page, id, !string.IsNullOrWhiteSpace(previewId), InfraMcpRules.Limit(limit));
            return await ArmedAsync(gate, inventory, GetType(), nameof(ApplySdnAsync), dc, TokenArmingRules.SdnApply, InfraMcpRules.SdnPendingName(page, id),
                async () => InfraMcpRules.EcrJob(F(Messages.Mcp_SReseau_Sdn, dc.Name), await sdn.ApplyAsync(dc.Id, gate.User, ct, SdnRules.PendingFingerprint(page))), ct);
        });

    [McpServerTool(Name = "rollback_sdn", Title = "Cancel the SDN changes", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Cancel the pending SDN changes (the configuration in place stays; PVE 8.4+). Ask the user to type the datacenter name as " +
                 "confirmName." + Arming)]
    [McpMirror(typeof(SdnController), nameof(SdnController.RollbackAsync))]
    public Task<string> RollbackSdnAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("The datacenter name, typed by the user to confirm (never filled in by you).")] [Required] [MaxLength(64)] string confirmName,
        CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await CheckedAsync(gate, GetType(), nameof(RollbackSdnAsync), datacenter, ct);
            if (!InfraMcpRules.ConfirmsObject(confirmName, dc.Name))
                throw await RefusedAsync(gate, GetType(), nameof(RollbackSdnAsync), Messages.Mcp_SReseau_DatacenterNotConfirmed);
            var page = await sdn.GetPageAsync(dc.Id, ct);
            return await ArmedAsync(gate, inventory, GetType(), nameof(RollbackSdnAsync), dc, TokenArmingRules.SdnRollback,
                InfraMcpRules.SdnPendingName(page, InfraMcpRules.SdnPreviewId("rollback_sdn", dc.Id, page)),
                async () => Saved(Messages.Mcp_SReseau_Sdn, dc.Name, await sdn.RollbackAsync(dc.Id, gate.User, ct, SdnRules.PendingFingerprint(page))), ct);
        });

    [McpServerTool(Name = "create_sdn_vnet_job", Title = "New VNet, applied", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("New VNet in one job: existing or new zone, the VNet, its subnet, then applied and checked on each node. Host " +
                 "networks never change. Returns the job (wait_job)." + Arming)]
    [McpMirror(typeof(SdnController), nameof(SdnController.CreateVnetJobAsync))]
    public Task<string> CreateSdnVnetJobAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("VNet name.")] [Required] [MaxLength(8)] string vnet,
        [Description("Network of the subnet, CIDR.")] [Required] [MaxLength(64)] string cidr,
        [Description("Existing zone; omit when newZone is given.")] [MaxLength(8)] string? zone = null,
        [Description("Zone to create first: its name.")] [MaxLength(8)] string? newZone = null,
        [Description("Type of the new zone.")] [AllowedValues("simple", "vlan", "vxlan")] string? newZoneType = null,
        [Description("Bridge of the new zone (vlan).")] [MaxLength(64)] string? newZoneBridge = null,
        [Description("VXLAN peers of the new zone.")] [MaxLength(1000)] string? newZonePeers = null,
        [Description("The VNet already exists: only its subnet is created.")] bool existingVnet = false,
        [Description("VLAN or VXLAN number; none in a simple zone.")] [Range(1, 16777215)] int? tag = null,
        [Description("Alias.")] [MaxLength(255)] string? alias = null,
        [Description("Gateway.")] [MaxLength(64)] string? gateway = null,
        [Description("DHCP range start (simple zone).")] [MaxLength(64)] string? dhcpStart = null,
        [Description("DHCP range end (simple zone).")] [MaxLength(64)] string? dhcpEnd = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await CheckedAsync(gate, GetType(), nameof(CreateSdnVnetJobAsync), datacenter, ct);
            var request = new SdnNewVnetRequest
            {
                Zone = Blank(zone), Vnet = vnet.Trim(), ExistingVnet = existingVnet, Tag = tag, Alias = Blank(alias), Cidr = cidr.Trim(), Gateway = Blank(gateway),
                DhcpStart = Blank(dhcpStart), DhcpEnd = Blank(dhcpEnd),
                NewZone = Blank(newZone) is { } created
                    ? new SdnZoneRequest { Name = created, Type = newZoneType ?? "vlan", Bridge = Blank(newZoneBridge), Peers = Blank(newZonePeers) }
                    : null
            };
            return await ArmedAsync(gate, inventory, GetType(), nameof(CreateSdnVnetJobAsync), dc, TokenArmingRules.SdnNewVnet,
                InfraMcpRules.SdnNewVnetName(request),
                async () => InfraMcpRules.EcrJob(F(Messages.Mcp_SReseau_Vnet, request.Vnet), await sdn.CreateVnetAsync(dc.Id, request, gate.User, ct)), ct);
        });

    // ------------------------------------------------------------------ common steps

    /// <summary>Zone or VNet deleted: retyped name re-read before any request (wrong: refusal traced, nothing is requested), then arming and service.</summary>
    private Task<string> DeleteAsync(string method, string datacenter, SdnKind kind, string name, string confirmName, string gesture, string what,
        CancellationToken ct) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await CheckedAsync(gate, GetType(), method, datacenter, ct);
            var target = name.Trim();
            if (!InfraMcpRules.ConfirmsObject(confirmName, target))
                throw await RefusedAsync(gate, GetType(), method, Messages.Mcp_EcrInfra_NotConfirmed);
            return await ArmedAsync(gate, inventory, GetType(), method, dc, gesture, $"{kind.ToString().ToLowerInvariant()} {target}", async () =>
                Saved(what, target, await sdn.DeleteAsync(dc.Id, kind, target, null, new SdnDeleteRequest { Confirm = confirmName.Trim() }, gate.User, ct)), ct);
        });

    /// <summary>Address of a VNet reserved or released: the address and the MAC named in the request.</summary>
    private Task<string> IpAsync(string method, string datacenter, string vnet, string ip, string? mac, string gesture,
        Func<string, string, SdnIpRequest, AppUser, CancellationToken, Task<OperationResult>> act, CancellationToken ct) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await CheckedAsync(gate, GetType(), method, datacenter, ct);
            var (parent, request) = (vnet.Trim(), new SdnIpRequest { Ip = ip.Trim(), Mac = Blank(mac) });
            return await ArmedAsync(gate, inventory, GetType(), method, dc, gesture, $"{parent} {request.Ip} {request.Mac}".TrimEnd(), async () =>
                Saved(Messages.Mcp_SReseau_Ip, request.Ip, await act(dc.Id, parent, request, gate.User, ct)), ct);
        });

    /// <summary>Configuration written (nothing is applied): "Zone z1 : fait.", or what the service launched.</summary>
    private static string Saved(string what, string name, OperationResult result) =>
        result.Job is not null || result.Upid is not null ? InfraMcpRules.Operation(F(what, name), result) : InfraMcpRules.Done(F(what, name));

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static string F(string format, params object?[] args) => string.Format(C, format, args);
}
