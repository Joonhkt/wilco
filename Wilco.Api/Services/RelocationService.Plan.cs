using System.Globalization;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>Plan of a move (destinations, path, networks of the arrival) and verdict on the new addresses and VM numbers.</summary>
internal sealed partial class RelocationService
{
    public async Task<RelocationPlanDto> PlanAsync(IReadOnlyList<GuestTarget> targets, string? destinationId, string? node, CancellationToken ct) =>
        (await BuildAsync(targets, destinationId, node, ct)).Plan;

    /// <summary>Plan and what serves at launch (datacenters read, configurations, networks of the arrival).</summary>
    private async Task<PlanContext> BuildAsync(IReadOnlyList<GuestTarget> targets, string? destinationId, string? requestedNode, CancellationToken ct)
    {
        var sourceId = SingleDatacenter(targets);
        var source = await inventory.GetDatacenterAsync(sourceId, ct);
        var create = access.Scope(Capabilities.VmCreate);
        var read = access.Scope(Capabilities.Infrastructure);
        var others = (await datacenters.GetAllAsync(ct))
            .Where(d => d.Id != sourceId && (read.TouchesDatacenter(d.Id) || create.TouchesDatacenter(d.Id)))
            .OrderBy(d => d.Number).ThenBy(d => d.Name, StringComparer.Ordinal).ToList();
        if (destinationId == sourceId)
            throw ApiException.Validation(Messages.Relocation_Error_SameDatacenter);

        var sourcePbs = await PbsStoragesAsync(source, ct) ?? [];
        var routes = await Task.WhenAll(others.Select(d => RouteAsync(d, create.CoversDatacenter(d.Id), sourcePbs, ct)));
        var sourceFacts = await FactsAsync(source, ct);
        var guestPlans = new List<GuestPlan>();
        foreach (var wanted in targets.DistinctBy(t => t.VmId))
        {
            var context = await inventory.FindGuestAsync(sourceId, wanted.VmId, ct);
            var raw = await guests.GetRawConfigAsync(sourceId, wanted.VmId, ct);
            // The list of the cluster keeps the state of a VM for some seconds after it started or stopped: read from the VM itself.
            var status = await LiveAsync(sourceId, wanted.VmId, ct) ?? context.Guest.Status;
            guestPlans.Add(new GuestPlan(context with { Guest = context.Guest with { Status = status } }, raw, await clients.MovedConfigAsync(context, ct)));
        }

        var chosen = routes.FirstOrDefault(r => r.Destination.Id == destinationId && r.Destination.Mode is not null)
                     ?? (destinationId is null ? await DefaultRouteAsync(routes, guestPlans, sourceFacts, ct) : null);

        if (chosen is null)
        {
            return new PlanContext(source, null, null, null, [], guestPlans, new RelocationPlanDto
            {
                SourceId = source.Id, SourceName = source.Name, Destinations = [.. routes.Select(r => r.Destination)],
                Guests = [.. guestPlans.Select(g => Describe(g, sourceFacts, null, null, null, false))], ParallelMax = ParallelMax, ReminderDays = ReminderDays,
                IpFrom = IpRange.From, IpTo = IpRange.To
            });
        }

        var destination = chosen.Record;
        var lxc = guestPlans.Any(g => g.Context.Guest.Type == GuestType.Lxc);
        var qemu = guestPlans.Any(g => g.Context.Guest.Type == GuestType.Qemu);
        // A VM never arrives on a node without KVM (it would not start there); a container does.
        var noKvm = qemu ? await maintenances.NoKvmNodesAsync(destination, ct) : new HashSet<string>(StringComparer.Ordinal);
        var nodes = (await inventory.GetNodesAsync(destination, ct)).Where(n => n.Online && !noKvm.Contains(n.Name)).OrderByDescending(n => n.MemTotal - n.MemUsed)
            .ThenBy(n => n.Name, StringComparer.Ordinal).ToList();
        var node = nodes.FirstOrDefault(n => n.Name == requestedNode)?.Name ?? nodes.FirstOrDefault()?.Name;
        var storages = (await inventory.GetStoragesAsync(destination, ct))
            .Where(s => s.Node == node && s.Active && (!qemu || s.Accepts("images")) && (!lxc || s.Accepts("rootdir")))
            .OrderByDescending(s => s.Shared).ThenByDescending(s => s.Total - s.Used).ThenBy(s => s.Storage, StringComparer.Ordinal)
            .Select(s => s.Storage).Distinct(StringComparer.Ordinal).ToList();
        var destinationFacts = await FactsAsync(destination, ct);
        var destinationGuests = (await inventory.GetGuestsAsync(destination, ct)).Select(g => g.VmId).ToHashSet();
        var networks = destinationFacts is null ? [] : NetworkReport.VnetNetworks(destinationFacts);
        var target = Target(destinationFacts);
        var described = guestPlans.Select(g => Describe(g, sourceFacts, destination, destinationGuests, target, chosen.Destination.Mode == RelocationMode.Pbs, networks)).ToList();
        var pbs = chosen.Destination.Mode == RelocationMode.Pbs ? chosen.Pbs : null;
        return new PlanContext(source, destination, chosen.Destination.Mode, pbs, networks, guestPlans, new RelocationPlanDto
        {
            SourceId = source.Id, SourceName = source.Name, Destinations = [.. routes.Select(r => r.Destination)], DestinationId = destination.Id,
            Mode = chosen.Destination.Mode, Nodes = [.. nodes.Select(n => n.Name)], Node = node, Storages = storages, Storage = storages.FirstOrDefault(),
            Networks =
            [
                .. networks.Select(n => new RelocationNetworkDto { Name = n.Vnet.Name, Tag = n.Vnet.Tag, Network = n.Network, Gateway = n.Gateway })
                    .OrderBy(n => n.Tag ?? int.MaxValue).ThenBy(n => n.Name, StringComparer.Ordinal)
            ],
            Guests = described, PbsStorage = pbs?.Source, PbsTargetStorage = pbs?.Target,
            Estimate = pbs is null ? null : RelocationRules.Estimate(described.Where(g => g.Refusal is null).Sum(g => g.DiskBytes),
                (int)settings.GetInteger(OperationsSettings.RelocationPbsRate)),
            ParallelMax = ParallelMax, ReminderDays = ReminderDays, IpFrom = IpRange.From, IpTo = IpRange.To
        });
    }

    /// <summary>Destination chosen by default: the first possible one where at least one VM can go, otherwise the first possible one.</summary>
    private async Task<Route?> DefaultRouteAsync(IReadOnlyList<Route> routes, IReadOnlyList<GuestPlan> guestPlans, NetworkDatacenterFacts? sourceFacts,
        CancellationToken ct)
    {
        var possible = routes.Where(r => r.Destination.Mode is not null).ToList();
        foreach (var route in possible)
        {
            var taken = (await inventory.GetGuestsAsync(route.Record, ct)).Select(g => g.VmId).ToHashSet();
            if (guestPlans.Any(g => Describe(g, sourceFacts, route.Record, taken, null, route.Destination.Mode == RelocationMode.Pbs).Refusal is null))
                return route;
        }

        return possible.FirstOrDefault();
    }

    private int ParallelMax => (int)Math.Max(1, settings.GetInteger(OperationsSettings.RelocationParallelMax));
    /// <summary>VM IP range (Settings): new IPs offered and checked within it.</summary>
    private VmIpRange IpRange => VmIpRange.Of(settings.GetInteger(NouvelleVmSettings.VmIpFrom), settings.GetInteger(NouvelleVmSettings.VmIpTo));

    private int ReminderDays => (int)Math.Max(1, settings.GetInteger(OperationsSettings.RelocationReminderDays));

    /// <summary>Path to a destination: direct link (token permissions), otherwise a common PBS; or the reason.</summary>
    private async Task<Route> RouteAsync(DatacenterRecord destination, bool canCreate, IReadOnlyList<RelocationPbsStorage> sourcePbs, CancellationToken ct)
    {
        string? unreachable = null;
        string? directRefusal = null;
        (string Source, string Target)? pbs = null;
        if (canCreate)
        {
            var reader = clients.CreateReader(destination);
            try
            {
                var root = await TokenPrivileges.ReadAsync(reader, "/", ct);
                var vms = await TokenPrivileges.ReadAsync(reader, "/vms", ct);
                directRefusal = RelocationRules.DirectRefusal(destination.Name, root, vms);
            }
            catch (ApiException ex)
            {
                directRefusal = F(Messages.Relocation_Detail_TokenUnread, destination.Name, ex.Message);
            }

            var destinationPbs = await PbsStoragesAsync(destination, ct);
            if (destinationPbs is null && directRefusal is not null)
                unreachable = directRefusal;
            pbs = RelocationRules.CommonPbs(sourcePbs, destinationPbs ?? []);
        }

        var (mode, reason, detail) = RelocationRules.Choose(canCreate, unreachable, directRefusal, pbs is not null);
        return new Route(destination, pbs, new RelocationDestinationDto
        {
            Id = destination.Id, Name = destination.Name, Protection = destination.Protection, Mode = mode, Reason = reason, Detail = detail
        });
    }

    /// <summary>PBS storages of the datacenter (GET /storage); null if unreadable.</summary>
    private async Task<IReadOnlyList<RelocationPbsStorage>?> PbsStoragesAsync(DatacenterRecord datacenter, CancellationToken ct)
    {
        try
        {
            return (await clients.CreateReader(datacenter).GetAsync<List<PveStorageConfig>>("storage", ct: ct))
                .Where(s => s.Type == "pbs" && s.Server is { Length: > 0 } && s.Accepts("backup"))
                .Select(s => new RelocationPbsStorage(s.Storage, s.Server!, s.Datastore, s.Namespace, s.Disable != 1, s.Port, s.Fingerprint, s.EncryptionKey)).ToList();
        }
        catch (ApiException ex)
        {
            logger.LogInformation("Déménager : stockages de {Datacenter} illisibles ({Message})", datacenter.Name, ex.Message);
            return null;
        }
    }

    /// <summary>Network report of the datacenter (VNets, addresses), read again if needed; null if unreadable.</summary>
    private async Task<NetworkDatacenterFacts?> FactsAsync(DatacenterRecord datacenter, CancellationToken ct)
    {
        try
        {
            return await network.GetSureFactsAsync(datacenter, ct);
        }
        catch (ApiException ex)
        {
            logger.LogInformation("Déménager : réseau de {Datacenter} illisible ({Message})", datacenter.Name, ex.Message);
            return network.LatestFacts(datacenter.Id);
        }
    }

    /// <summary>VNets, VLANs already seen (VNets, network cards, node interfaces) and node bridges of the arrival.</summary>
    private static RelocationTarget Target(NetworkDatacenterFacts? facts)
    {
        if (facts is null)
            return new RelocationTarget([], new HashSet<int>(), new HashSet<string>(StringComparer.Ordinal));
        var vlans = facts.Vnets.Select(v => v.Tag)
            .Concat(facts.Guests.SelectMany(g => g.Nics.Select(n => RelocationRules.VlanOf(n, facts.Vnets))))
            .Concat(facts.Nodes.SelectMany(n => n.Interfaces).Select(i => VlanOfInterface(i.Name)))
            .OfType<int>().ToHashSet();
        var bridges = facts.Nodes.SelectMany(n => n.Interfaces).Where(i => i.Type is "bridge" or "OVSBridge").Select(i => i.Name)
            .ToHashSet(StringComparer.Ordinal);
        return new RelocationTarget(facts.Vnets, vlans, bridges);
    }

    private static int? VlanOfInterface(string name) =>
        name.LastIndexOf('.') is var dot and > 0 && int.TryParse(name[(dot + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var tag) ? tag : null;

    /// <summary>A VM of the plan: size, reason not to leave, network cards and their fate on arrival.</summary>
    private static RelocationGuestDto Describe(GuestPlan plan, NetworkDatacenterFacts? sourceFacts, DatacenterRecord? destination, IReadOnlySet<int>? taken,
        RelocationTarget? target, bool byPbs, IReadOnlyList<NetworkVnetNetwork>? networks = null)
    {
        var guest = plan.Context.Guest;
        var config = GuestConfigParser.Parse(guest.Type, plan.Raw);
        var cloudInit = config.Disks.Any(d => d.IsCloudInit);
        var ips = sourceFacts?.Guests.FirstOrDefault(g => g.VmId == guest.VmId)?.Ips ?? [];
        var fallback = config.Networks.Count == 1 ? ips.FirstOrDefault(ip => NetworkAddress.Ip(ip)?.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork) : null;
        var vnets = sourceFacts?.Vnets ?? [];
        var local = plan.Raw.Keys.Where(k => k.StartsWith("hostpci", StringComparison.Ordinal)
                                             || (k.StartsWith("usb", StringComparison.Ordinal) && !plan.Raw[k].StartsWith("spice", StringComparison.Ordinal)))
            .Order(StringComparer.Ordinal).ToList();
        string? refusal = guest.IsTemplate ? Messages.Relocation_Refusal_Template
            : local.Count > 0 ? F(Messages.Relocation_Refusal_LocalResources, ObjectList.Block(local))
            : guest.Lock is { Length: > 0 } held ? F(Messages.Relocation_Refusal_Busy, held)
            : byPbs && RelocationSafetyRules.LeftByBackup(guest.Type, plan.Raw) is { Count: > 0 } left ? F(Messages.Relocation_Refusal_NotBackedUp, ObjectList.Block(left))
            : destination is not null && RelocationSafetyRules.RootOnly(guest.Type, plan.Moved, byPbs) is { Count: > 0 } root
                ? F(Messages.Relocation_Refusal_RootOnly, ObjectList.Block(root))
            // By the direct link, Proxmox refuses any snapshot, of a VM or a container, running or stopped, after having stopped a running container.
            : destination is not null && !byPbs && config.HasSnapshots
                ? Messages.Relocation_Refusal_Snapshots
            : null;
        var nics = config.Networks.Select(n =>
        {
            var address = RelocationRules.NicAddress(guest.Type, plan.Raw, n.Key, cloudInit, fallback);
            if (target is null)
                return new RelocationNicDto { Key = n.Key, Bridge = n.Bridge, Vlan = RelocationRules.VlanOf(n, vnets), Ip = address.Ip };
            // Same VLAN, but the kept address falls outside the declared subnet of the arrival VNet: a new IP to choose (the VM would arrive unreachable).
            var mapped = RelocationRules.MapNic(n, address, vnets, target);
            var subnet = networks?.FirstOrDefault(v => v.Vnet.Name == mapped.TargetNetwork && !v.Guessed)?.Network;
            return mapped.Present && RelocationRules.OutOfSubnet(mapped.Ip, subnet) ? mapped with { OutOfSubnet = subnet } : mapped;
        }).ToList();
        return new RelocationGuestDto
        {
            VmId = guest.VmId, Name = guest.Name, Type = guest.Type, Running = guest.IsRunning || guest.IsPaused, DiskBytes = DiskBytes(config, guest),
            Refusal = refusal, PendingLeft = byPbs ? [] : RelocationSafetyRules.PendingLeft(guest.Type, plan.Raw, plan.Moved), VmIdTaken = destination is not null && taken is not null && taken.Contains(guest.VmId),
            AutoIp = guest.Type == GuestType.Lxc || cloudInit, Nics = nics
        };
    }

    private static long DiskBytes(GuestConfig config, GuestSummary guest)
    {
        var sum = config.Disks.Where(d => d is { IsCdrom: false, IsCloudInit: false, IsUnused: false }).Sum(d => d.SizeBytes ?? 0);
        return sum > 0 ? sum : guest.DiskTotal;
    }

    // ============================================================================ adresses

    public async Task<RelocationCheckDto> CheckAsync(IReadOnlyList<GuestTarget> targets, RelocationIpCheckRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var sourceId = SingleDatacenter(targets);
        if (request.DestinationId == sourceId)
            throw ApiException.Validation(Messages.Relocation_Error_SameDatacenter);
        // Like the launch: only towards a datacenter where one can create (never the numbers, names and addresses of another one).
        if (!access.Scope(Capabilities.VmCreate).CoversDatacenter(request.DestinationId))
            throw ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.Error_Datacenter_NotFound, request.DestinationId));
        var destination = await inventory.GetDatacenterAsync(request.DestinationId, ct);
        var names = (await inventory.GetGuestsAsync(await inventory.GetDatacenterAsync(sourceId, ct), ct)).Where(g => targets.Any(t => t.VmId == g.VmId))
            .ToDictionary(g => g.VmId, g => g.Name);
        var items = request.Items.Where(i => names.ContainsKey(i.VmId)).ToList();
        var owners = await VmIdOwnersAsync(destination, ct);
        NetworkDatacenterFacts? facts;
        try
        {
            facts = await network.GetSureFactsAsync(destination, ct);
        }
        catch (ApiException)
        {
            facts = null;
        }

        var unread = F(Messages.Relocation_Ip_Unread, destination.Name);
        var ips = facts is null
            ? [.. items.Select(i => new RelocationIpVerdictDto { VmId = i.VmId, Key = i.Key, Refusal = unread })]
            : Verdicts(items, facts, destination.Name, names, IpRange);
        var networks = facts is null ? [] : NetworkReport.VnetNetworks(facts);
        return new RelocationCheckDto
        {
            Ips = ips, VmIds = VmIdVerdicts([.. request.VmIds.Where(v => names.ContainsKey(v.VmId)).DistinctBy(v => v.VmId)], items, ips, networks, owners,
                destination.Name, names)
        };
    }

    /// <summary>Who holds each number on arrival (VMs, containers, templates): number → name.</summary>
    private async Task<IReadOnlyDictionary<int, string>> VmIdOwnersAsync(DatacenterRecord destination, CancellationToken ct) =>
        (await inventory.GetGuestsAsync(destination, ct)).GroupBy(g => g.VmId).ToDictionary(g => g.Key, g => g.First().Name);

    /// <summary>
    ///     Verdict on the number of each VM: a typed number is checked (range, free, not twice); otherwise it is offered, derived from the address of the
    ///     first network card (kept, or the new one if it is free) when its network is a VNet of the arrival, otherwise the same, otherwise the first
    ///     free one. Typed numbers first: an offered number never takes them.
    /// </summary>
    private static List<RelocationVmIdVerdictDto> VmIdVerdicts(IReadOnlyList<RelocationVmIdChoice> choices, IReadOnlyList<RelocationNicChoice> items,
        IReadOnlyList<RelocationIpVerdictDto> ips, IReadOnlyList<NetworkVnetNetwork> networks, IReadOnlyDictionary<int, string> owners, string destinationName,
        IReadOnlyDictionary<int, string> names)
    {
        var typed = choices.Where(c => !c.Propose && c.TargetVmId is not null).ToList();
        var taken = owners.Keys.ToHashSet();
        taken.UnionWith(typed.Select(t => t.TargetVmId!.Value));
        var verdicts = new List<RelocationVmIdVerdictDto>();
        foreach (var choice in choices)
        {
            if (!choice.Propose)
            {
                var other = typed.FirstOrDefault(o => o.VmId != choice.VmId && o.TargetVmId == choice.TargetVmId);
                verdicts.Add(new RelocationVmIdVerdictDto
                {
                    VmId = choice.VmId, TargetVmId = choice.TargetVmId, Origin = RelocationVmIdOrigin.Typed,
                    Refusal = RelocationRules.VmIdRefusal(choice.TargetVmId ?? choice.VmId, destinationName, owners, other is null ? null : names.GetValueOrDefault(other.VmId))
                });
                continue;
            }

            // First network card moved to another network: its new address, if free; otherwise the kept card, as the dialog gives it.
            var item = choice.Network is null ? items.FirstOrDefault(i => i.VmId == choice.VmId) : null;
            var ip = item is null ? choice.Ip : ips.FirstOrDefault(v => v.VmId == item.VmId && v.Key == item.Key) is { Refusal: null } free ? free.Ip : null;
            var net = networks.FirstOrDefault(n => n.Vnet.Name == (item?.Network ?? choice.Network));
            var dto = net is null ? null : new RelocationNetworkDto { Name = net.Vnet.Name, Tag = net.Vnet.Tag, Network = net.Network, Gateway = net.Gateway };
            var (proposed, origin) = RelocationRules.ProposeVmId(choice.VmId, ip, dto, taken);
            if (proposed is { } id)
                taken.Add(id);
            verdicts.Add(new RelocationVmIdVerdictDto
            {
                VmId = choice.VmId, TargetVmId = proposed, Origin = origin, Vlan = origin == RelocationVmIdOrigin.Rule ? net?.Vnet.Tag : null,
                Network = origin == RelocationVmIdOrigin.Rule ? net?.Vnet.Name : null,
                Refusal = proposed is null ? RelocationRules.VmIdRefusal(null, destinationName, owners, null) : null
            });
        }

        return verdicts;
    }

    /// <summary>Verdict on each chosen address: network of the arrival, addresses taken, duplicates in the request.</summary>
    private static List<RelocationIpVerdictDto> Verdicts(IReadOnlyList<RelocationNicChoice> items, NetworkDatacenterFacts facts, string destinationName,
        IReadOnlyDictionary<int, string> names, VmIpRange range)
    {
        var networks = NetworkReport.VnetNetworks(facts);
        var owners = Owners(facts);
        // Typed addresses first: an offered address never takes them, nor one already offered to another network card.
        var typed = items.Where(i => !i.Propose).ToList();
        var used = new HashSet<string>(owners.Keys, StringComparer.Ordinal);
        used.UnionWith(typed.Select(i => i.Ip?.Trim()).OfType<string>().Where(ip => ip.Length > 0));
        var verdicts = new List<RelocationIpVerdictDto>();
        foreach (var item in items)
        {
            var net = networks.FirstOrDefault(n => n.Vnet.Name == item.Network);
            var ip = item.Ip?.Trim();
            string? refusal;
            if (net is null)
                refusal = Messages.Relocation_Ip_NoNetwork;
            else if (item.Propose && RelocationRules.FreeIp(ip, net.Network, net.Gateway, range, used) is { } free)
            {
                (ip, refusal) = (free, null);
                used.Add(free);
            }
            else if (item.Propose)
                refusal = RelocationRules.IpRefusal(ip, net.Network, net.Gateway, range, destinationName, owners, null);
            else
            {
                var other = typed.FirstOrDefault(o => !ReferenceEquals(o, item) && (o.VmId != item.VmId || o.Key != item.Key)
                                                      && string.Equals(o.Ip?.Trim(), ip, StringComparison.Ordinal) && !string.IsNullOrEmpty(ip));
                refusal = RelocationRules.IpRefusal(ip, net.Network, net.Gateway, range, destinationName, owners,
                    other is null ? null : names.GetValueOrDefault(other.VmId));
            }

            verdicts.Add(new RelocationIpVerdictDto { VmId = item.VmId, Key = item.Key, Refusal = refusal, Ip = ip });
        }

        return verdicts;
    }

    /// <summary>Who holds each address on arrival: its VMs and its nodes.</summary>
    private static Dictionary<string, string> Owners(NetworkDatacenterFacts facts)
    {
        var owners = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var guest in facts.Guests)
            foreach (var ip in guest.Ips.Select(NetworkAddress.Ip).OfType<System.Net.IPAddress>())
                owners.TryAdd(ip.ToString(), guest.Name);
        foreach (var node in facts.Nodes)
            foreach (var ip in node.Interfaces.Select(i => i.Cidr?.Split('/')[0]).Append(node.ManagementIp).Select(NetworkAddress.Ip).OfType<System.Net.IPAddress>())
                owners.TryAdd(ip.ToString(), F(Messages.Relocation_Ip_NodeOwner, node.Name));
        return owners;
    }
}
