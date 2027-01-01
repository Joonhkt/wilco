using System.Globalization;
using System.Text.Json;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Validation;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     "Clone" of the VM page with the New VM rules: number derived from the first free IP of the source VNet; cloud-init VM
///     with a fixed IP: the clone receives a free IP of the same VNet (verified, pinged, reserved like a creation), set before any
///     start, in a job (clone, then address). Off VNet (vmbr0…): a free IP of the source /24, never silently its own.
/// </summary>
internal sealed partial class NewVmService
{
    /// <summary>
    ///     Clone choices reduced to the nodes and storages of their groups (<see cref="ResourceScopeRules.CloneOptions" />): the same rule as on
    ///     send.
    /// </summary>
    public async Task<CloneOptionsDto> GetCloneOptionsAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        var infrastructure = resources.Of(Capabilities.Infrastructure);
        var options = ResourceScopeRules.CloneOptions(await CloneOptionsUnscopedAsync(datacenterId, vmId, ct), resources.Of(Capabilities.VmCreate), infrastructure, datacenterId);
        if (!ResourceScopeRules.Restricted(infrastructure, datacenterId))
            return options;
        // Names and numbers taken reduced to the VMs they see, like "New VM" (security): never the name or number of a VM outside their groups;
        // a number taken out of scope is refused on send with the next free one (VmIds.EnsureFreeAsync).
        var visible = infrastructure.Filter(await inventory.GetGuestsAsync(await inventory.GetDatacenterAsync(datacenterId, ct), ct)).ToList();
        return ResourceScopeRules.CloneUsed(options, visible);
    }

    private async Task<CloneOptionsDto> CloneOptionsUnscopedAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        var options = await guests.GetCloneOptionsAsync(datacenterId, vmId, ct);
        var source = await CloneSourceAsync(datacenterId, vmId, ct);
        options = options with { CloudInitKeys = source.Keys };
        if (source.Bridge is null)
            return options;

        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var allTask = inventory.GetGuestsAsync(datacenter, ct);
        var facts = await network.GetSureFactsAsync(datacenter, ct);
        var defaults = Defaults();
        var all = await allTask;
        var owners = await OwnersAsync(datacenter, facts, all, ct);
        var taken = Taken(datacenter, all);
        var vnet = NewVmRules.Vnets(NetworkReport.VnetNetworks(facts).Where(v => v.Vnet.Name == source.Bridge), IpRange(defaults), defaults.DhcpStart,
            defaults.DhcpEnd, owners.Keys.ToHashSet(StringComparer.Ordinal), taken) is [var found, ..]
            // The source IP (read right then in its configuration) never among the free ones or suggested: the last reading of the Network
            // report may date from before it received it, and the send would refuse it anyway.
            ? CloneFormRules.WithFree(found, NewVmIpRules.FreeOctets(found, IpRange(defaults), defaults.DhcpStart, defaults.DhcpEnd, owners, taken), source.StaticIp)
            : null;
        // Off VNet (vmbr0…) with a fixed IP: the source /24, same rules; a free IP suggested, otherwise to be entered.
        if (vnet is null && CloneFormRules.SourceNetwork(source.Bridge, source.StaticIp, source.Gateway) is { } outside)
            vnet = CloneFormRules.WithFree(outside, NewVmIpRules.FreeOctets(outside, IpRange(defaults), defaults.DhcpStart, defaults.DhcpEnd, owners, taken), source.StaticIp);
        // Suggested number read again on the cluster: the inventory in memory may date from before the creation of another VM ("108" already taken).
        if (vnet is not null)
            vnet = await WithFreeClusterVmIdAsync(datacenter, vnet, ct);
        return vnet is null
            ? options with { CloudInitIp = source.StaticIp }
            : options with { Vnet = vnet, NextVmId = vnet.SuggestedVmId ?? options.NextVmId, CloudInitIp = source.StaticIp };
    }

    /// <summary>
    ///     First free IP whose number is free in the cluster (read again live, <see cref="CloneFormRules.VmIdCandidates" />); none: the network
    ///     keeps its suggestion, the form refuses the taken number.
    /// </summary>
    private async Task<NewVmVnetDto> WithFreeClusterVmIdAsync(DatacenterRecord datacenter, NewVmVnetDto vnet, CancellationToken ct)
    {
        var reader = clients.CreateReader(datacenter);
        foreach (var (octet, vmId) in CloneFormRules.VmIdCandidates(vnet))
        {
            if (await VmIds.IsFreeAsync(reader, vmId, ct))
                return octet == vnet.SuggestedOctet ? vnet : vnet with { SuggestedOctet = octet, SuggestedVmId = vmId };
        }

        return vnet;
    }

    public async Task<OperationResult> CloneAsync(string datacenterId, int vmId, CloneRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        request = await EnsureCloneInScopeAsync(datacenterId, vmId, request, ct);
        if (request.AddKeys.Any(k => CloudInitRules.ParseKey(k) is null))
            throw ApiException.Validation(Messages.Validation_SshKey);
        if (request.Dhcp)
            return await CloneWithDhcpAsync(datacenterId, vmId, request, user, ct);
        if (request.Octet is { } && GuestOperationsService.CloneRefusal(request) is { } refusal)
            throw ApiException.Validation(refusal);
        // Clone of a template: as a job, to remove the template note like "New VM".
        if (request.Octet is not { } octet)
            return request.Start || request.AddKeys.Count > 0 || (await inventory.FindGuestAsync(datacenterId, vmId, ct)).Guest.IsTemplate
                ? await CloneThenStartAsync(datacenterId, vmId, request, user, ct)
                : await guests.CloneAsync(datacenterId, vmId, request, user, ct);

        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        var source = await CloneSourceAsync(datacenterId, vmId, ct);
        if (source.Bridge is null || source.StaticIp is null)
            throw ApiException.Validation(Messages.Clone_Ip_NotCloudInit);
        var name = request.Name.Trim();
        var defaults = Defaults();
        var node = string.IsNullOrEmpty(request.TargetNode) ? context.Guest.Node : request.TargetNode;
        var outside = CloneFormRules.SourceNetwork(source.Bridge, source.StaticIp, source.Gateway);
        var (vnet, reserved) = await ReserveIpAsync(context.Datacenter, source.Bridge, octet, node, defaults, user, ct, outside, request.VmId);
        var (address, gateway) = NewVmRules.StaticAddress(vnet, octet);
        // Source network (off VNet): its gateway as is (it may be outside the /24).
        if (ReferenceEquals(vnet, outside) && source.Gateway is { Length: > 0 } sourceGateway)
            gateway = sourceGateway;
        var ipConfig = CloudInitRules.IpConfig(CloudInitAddressMode.Static, address, gateway);
        // Number holding the address when the clone has its own (reserved by ReserveIpAsync): kept until the end of the job, once the address is set.
        var addressNumber = NewVmRules.OwnAddressNumber(reserved, NewVmRules.VmIdFromIp(NewVmRules.Ip(vnet.Prefix, octet)));
        var started = false;
        try
        {
            if (CloneFormRules.SourceOctet(vnet, source.StaticIp) == octet)
                throw ApiException.Conflict(F(Messages.Clone_Block_Ip, Messages.Clone_Ip_NotFree));
            var steps = new List<JobStep>
            {
                new(F(Messages.Clone_Step_Clone, context.Guest.Name, name), async token =>
                {
                    try
                    {
                        return (await guests.CloneAsync(datacenterId, vmId, request with { Octet = null }, user, token)).Upid;
                    }
                    finally
                    {
                        // Clone posted (the VM exists in Proxmox) or refused: the address no longer needs to be reserved.
                        _Reserved.TryRemove((context.Datacenter.Id, reserved), out _);
                    }
                }) { Guard = true },
                IpStep(datacenterId, request, F(Messages.Clone_Step_Ip, name, address), ipConfig, context.Guest.Name, source.StaticIp, user)
            };
            var result = await StartCloneJobAsync(context, datacenterId, request, name, steps, user);
            started = true;
            if (result.Job is not null)
                KeepUntilNetworkRead(context.Datacenter, addressNumber);
            // Cut before its first step: the numbers are given back at the end of the job, not at the next restart.
            if (result.Job is { } job)
                HoldUntilFinished(job, context.Datacenter.Id, Numbers(reserved, addressNumber));
            return result;
        }
        finally
        {
            if (!started)
            {
                foreach (var number in Numbers(reserved, addressNumber))
                    _Reserved.TryRemove((context.Datacenter.Id, number), out _);
            }
        }
    }

    /// <summary>
    ///     The clone is born in the scope of whoever clones, like a New VM (security): storage and arrival node of their groups;
    ///     account with object groups: arrival pool (the chosen one, otherwise the source's) theirs and template network cards on their networks.
    ///     Controller and MCP go through here. Whole datacenter: only the chosen pool is validated.
    /// </summary>
    private async Task<CloneRequest> EnsureCloneInScopeAsync(string datacenterId, int vmId, CloneRequest request, CancellationToken ct)
    {
        var pool = string.IsNullOrWhiteSpace(request.Pool) ? null : request.Pool.Trim();
        if (pool is not null && ProxmoxValidator.PoolId(pool) is { } poolError)
            throw ApiException.Validation(poolError);
        request = request with { Pool = pool };
        // Unknown arrival pool: refused here, said in French, before any send (Proxmox would answer "pool 'x' does not exist").
        await EnsurePoolExistsAsync(await inventory.GetDatacenterAsync(datacenterId, ct), pool, ct, named: true);
        // Empty storage (that of the source): only for whoever has them all.
        await resources.EnsureStorageAsync(Capabilities.VmCreate, datacenterId, request.Linked ? null : request.Storage, ct);
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        // "(auto)" of an account without a member node: the arrival node taken here, same rule as its choices.
        if (request.TargetNode == ResourceScopeRules.AutoNodeAlias)
        {
            var target = ResourceScopeRules.CloneTarget(await CloneOptionsUnscopedAsync(datacenterId, vmId, ct), resources.Of(Capabilities.VmCreate),
                             resources.Of(Capabilities.Infrastructure), datacenterId)
                         ?? throw ApiException.InvalidState(F(Messages.ResourceScope_NoNode, request.Storage ?? ""));
            request = request with { TargetNode = target == context.Guest.Node ? null : target };
        }

        // Arrival node (that of the source when nothing is chosen) in their groups: a node that is a member elsewhere does not receive the clone.
        await resources.EnsureNodeAsync(Capabilities.VmCreate, datacenterId, string.IsNullOrEmpty(request.TargetNode) ? context.Guest.Node : request.TargetNode, ct);
        var scope = resources.Of(Capabilities.VmCreate);
        if (!ResourceScopeRules.Restricted(scope, datacenterId))
            return request;
        var arrival = pool ?? (string.IsNullOrEmpty(context.Guest.Pool) ? null : context.Guest.Pool);
        if (arrival is null)
            throw ApiException.Validation(Messages.Clone_PoolRequired);
        await resources.EnsurePoolAsync(Capabilities.VmCreate, datacenterId, arrival, ct);
        var raw = PveJson.TextMap(await clients.CreateReader(context.Datacenter).GetAsync<JsonElement>($"{context.Path}/config", ct: ct));
        var bridges = GuestConfigParser.Parse(context.Guest.Type, raw).Networks
            .Where(n => !string.IsNullOrEmpty(n.Bridge)).Select(n => (Bridge: n.Bridge!, n.VlanTag)).ToList();
        if (bridges.Count > 0)
        {
            var facts = await network.GetSureFactsAsync(context.Datacenter, ct);
            if (bridges.Any(n => !ResourceScopeRules.CoversBridge(scope, datacenterId, n.Bridge, n.VlanTag, facts.Vnets)))
                throw ApiException.Validation(Messages.Clone_NetworkRefused);
        }
        return request with { Pool = arrival };
    }

    /// <summary>
    ///     Clone in DHCP: a job, the clone, its <c>ipconfig0=ip=dhcp</c> (cloud-init regenerated), my keys, then its start; nothing to
    ///     reserve, the clone does not take the fixed IP of the source (so "Start afterwards" is allowed).
    /// </summary>
    private async Task<OperationResult> CloneWithDhcpAsync(string datacenterId, int vmId, CloneRequest request, AppUser user, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        var source = await CloneSourceAsync(datacenterId, vmId, ct);
        if (CloneFormRules.DhcpRefusal(source.StaticIp) is { } refusal)
            throw ApiException.Validation(refusal);
        var name = request.Name.Trim();
        var ipConfig = CloudInitRules.IpConfig(CloudInitAddressMode.Dhcp, null, null);
        List<JobStep> steps =
        [
            new(F(Messages.Clone_Step_Clone, context.Guest.Name, name), async token => (await guests.CloneAsync(datacenterId, vmId, request with { Octet = null, Dhcp = false }, user, token)).Upid)
                { Guard = true },
            IpStep(datacenterId, request, F(Messages.Clone_Step_Ip, name, "DHCP"), ipConfig, context.Guest.Name, source.StaticIp, user)
        ];
        return await StartCloneJobAsync(context, datacenterId, request, name, steps, user);
    }

    /// <summary>
    ///     "Start afterwards" or my keys to add, without a new IP: a job, the clone, my keys, then its start; starting is refused
    ///     when the clone keeps the fixed cloud-init IP of the source (two machines on the same address).
    /// </summary>
    private async Task<OperationResult> CloneThenStartAsync(string datacenterId, int vmId, CloneRequest request, AppUser user, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        var source = await CloneSourceAsync(datacenterId, vmId, ct);
        if (request.Start && CloneFormRules.StartRefusal(source.StaticIp, newIp: false) is { } refusal)
            throw ApiException.Validation(refusal);
        if (request.AddKeys.Count > 0 && source.Keys is null)
            throw ApiException.Validation(Messages.Clone_Keys_NotCloudInit);
        var name = request.Name.Trim();
        List<JobStep> steps =
        [
            new(F(Messages.Clone_Step_Clone, context.Guest.Name, name), async token => (await guests.CloneAsync(datacenterId, vmId, request, user, token)).Upid)
                { Guard = true }
        ];
        return await StartCloneJobAsync(context, datacenterId, request, name, steps, user);
    }

    /// <summary>Common end of the clones as jobs: my keys, the requested start, then the job launched (link to the clone page).</summary>
    private async Task<OperationResult> StartCloneJobAsync(GuestContext context, string datacenterId, CloneRequest request, string name, List<JobStep> steps, AppUser user)
    {
        if (context.Guest.IsTemplate)
            steps.Add(TemplateNoteStep(datacenterId, request, context.Guest.Name, user));
        if (request.AddKeys.Count > 0)
            steps.Add(KeysStep(datacenterId, context.Guest.Name, request, user));
        if (request.Start)
            steps.Add(StartStep(datacenterId, request, user));
        var job = await jobs.StartAsync(ToolIds.Clone, F(Messages.Clone_Job_Title, context.Guest.Name, name, request.VmId), context.Datacenter, user, steps, 1,
            $"/datacenters/{Uri.EscapeDataString(context.Datacenter.Id)}/vms/{request.VmId.ToString(CultureInfo.InvariantCulture)}",
            OperationCodes.ForAudit(AuditActions.Clone, AuditEntityTypes.FromGuest(context.Guest.Type)));
        return new OperationResult { Job = job, OperationNumber = job.OperationNumber };
    }

    /// <summary>Clone address (<c>ipconfig0</c>, fixed or DHCP) set in place of the source's, then the cloud-init image regenerated.</summary>
    private JobStep IpStep(string datacenterId, CloneRequest request, string label, string? ipConfig, string sourceName, string? sourceIp, AppUser user) =>
        new(label, async token =>
        {
            await guests.ConfigureAsync(datacenterId, request.VmId, new Dictionary<string, string?> { ["ipconfig0"] = ipConfig }, AuditActions.CloudInit,
                $"ipconfig0={ipConfig} (clone de {sourceName}, au lieu de {sourceIp})", user, token);
            return (await guests.RegenerateCloudInitAsync(datacenterId, request.VmId, user, token)).Upid;
        }) { Guard = true };

    /// <summary>
    ///     My SSH keys added to those the clone gets from the source (cloud-init), then the image regenerated: before any start, for
    ///     the person who clones only.
    /// </summary>
    private JobStep KeysStep(string datacenterId, string sourceName, CloneRequest request, AppUser user) =>
        new(F(Messages.Clone_Step_Keys, request.Name.Trim(), request.AddKeys.Count), async token =>
        {
            var current = await guests.GetCloudInitAsync(datacenterId, request.VmId, token);
            var keys = CloudInitRules.MergeKeys(current.Keys, request.AddKeys);
            await guests.ConfigureAsync(datacenterId, request.VmId, new Dictionary<string, string?> { ["sshkeys"] = CloudInitRules.EncodeKeys(keys) },
                AuditActions.CloudInit, $"sshkeys : {keys.Count.ToString(CultureInfo.InvariantCulture)} clé(s) (clone de {sourceName}, clés de la personne ajoutées)",
                user, token);
            return (await guests.RegenerateCloudInitAsync(datacenterId, request.VmId, user, token)).Upid;
        }) { Guard = true };

    /// <summary>Clone of a template: its note ("clones essai-*.") stays on the template, the clone is born without a note, like a New VM.</summary>
    private JobStep TemplateNoteStep(string datacenterId, CloneRequest request, string sourceName, AppUser user) =>
        new(F(Messages.Clone_Step_TemplateNote, request.Name.Trim()), async token =>
        {
            var values = new Dictionary<string, string?>(StringComparer.Ordinal);
            ReadyTemplateRules.DropTemplateNote(values, (await guests.GetRawConfigAsync(datacenterId, request.VmId, token)).GetValueOrDefault("description"));
            return values.Count == 0
                ? null
                : (await guests.ConfigureAsync(datacenterId, request.VmId, values, AuditActions.UpdateConfig, $"note du modèle {sourceName} retirée", user, token)).Upid;
        });

    /// <summary>Last step of a cloning with "Start afterwards": the clone started under its number.</summary>
    private JobStep StartStep(string datacenterId, CloneRequest request, AppUser user) =>
        new(F(Messages.NewVm_Step_Start, request.Name.Trim()), async token => (await guests.PowerAsync(datacenterId, request.VmId, PowerAction.Start, user, token)).Upid);

    /// <summary>
    ///     VNet (or bridge) of the source net0 card, the fixed address that cloud-init gives it and its gateway (null: no cloud-init, DHCP
    ///     or nothing).
    /// </summary>
    private async Task<(string? Bridge, string? StaticIp, string? Gateway, int? Keys)> CloneSourceAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        var raw = PveJson.TextMap(await clients.CreateReader(context.Datacenter).GetAsync<JsonElement>($"{context.Path}/config", ct: ct));
        var config = GuestConfigParser.Parse(context.Guest.Type, raw);
        var bridge = config.Networks.FirstOrDefault(n => n.Key == "net0")?.Bridge;
        var staticIp = context.Guest.Type == GuestType.Lxc ? null : CloneFormRules.CloudInitStaticIp(config.Disks.Any(d => d.IsCloudInit), raw.GetValueOrDefault("ipconfig0"));
        var gateway = staticIp is null ? null : CloudInitRules.ParseIpConfig(raw.GetValueOrDefault("ipconfig0")).Gateway;
        // Keys already in the source cloud-init (VMs only, with a cloud-init drive): those of the clone, my keys are added to them.
        int? keys = context.Guest.Type == GuestType.Qemu && config.Disks.Any(d => d.IsCloudInit) ? CloudInitRules.ParseKeys(raw.GetValueOrDefault("sshkeys")).Count : null;
        return (string.IsNullOrEmpty(bridge) ? null : bridge, staticIp, gateway, keys);
    }
}
