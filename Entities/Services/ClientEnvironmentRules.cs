using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Validation;

namespace Entities.Services;

/// <summary>What Proxmox shows of a client datacenter, already read (VNets, subnets, pools, machines, backup jobs).</summary>
public sealed record ClientDatacenterRead(
    DatacenterRef Datacenter,
    IReadOnlyList<SdnVnetDto> Vnets,
    IReadOnlyList<SdnSubnetDto> Subnets,
    IReadOnlyList<(string Id, string? Comment)> Pools,
    IReadOnlyList<GuestSummary> Guests,
    IReadOnlyList<BackupJobInfo> BackupJobs,
    IReadOnlyList<string> ExcludedPools);

/// <summary>
///     Detected clients (pure core, tested): a client = a client number and the VLANs of its 3 zones (<see cref="ClientNetworkPlan" />, set in
///     Settings › Clients). Pool: the one named after a VNet of the client (alias), <c>cl-NN</c> or <c>clNN</c>, otherwise the one holding the
///     most machines named <c>clNN-…</c>. Machines: those of the pool and those named <c>clNN-…</c>. An OpenTofu state describes the client
///     as soon as it has one of its VLANs; its differences with Proxmox are listed, a machine missing from the state is only reported.
/// </summary>
public static class ClientEnvironmentRules
{
    public const int MaxCc = 99;

    public static IReadOnlyList<ClientVlanRole> Roles { get; } = [ClientVlanRole.Security, ClientVlanRole.Front, ClientVlanRole.Back];

    /// <summary>Prefix of the client's machine names ("cl38-").</summary>
    public static string MachinePrefix(int cc) => string.Create(CultureInfo.InvariantCulture, $"cl{cc:00}-");

    /// <summary>Next client number: the highest one taken + 1 (like the addressing plan), the first gap beyond 99, null if all are taken.</summary>
    public static int? NextFreeCc(IEnumerable<int> taken)
    {
        var used = taken.ToHashSet();
        if (used.Count == 0)
            return 0;
        var next = used.Max() + 1;
        return next <= MaxCc ? next : Enumerable.Range(0, MaxCc + 1).Cast<int?>().FirstOrDefault(cc => !used.Contains(cc!.Value));
    }

    /// <summary>
    ///     Clients of a datacenter: one per client number found in its VNets, or in an OpenTofu state (VLAN deleted from Proxmox) when this
    ///     datacenter already has a VLAN of that client or is the only client datacenter.
    /// </summary>
    /// <param name="plan">Addressing plan of the clients.</param>
    /// <param name="read">Proxmox reading.</param>
    /// <param name="states">OpenTofu states read from Terrakube (empty without Terrakube).</param>
    /// <param name="registry">Registry records (code, datacenter, pool).</param>
    /// <param name="probeCodes">Codes of clients that have a probe; null: probes not read (Gatus not configured), never "missing".</param>
    /// <param name="onlyDatacenter">Only client datacenter: a VLAN of the state that is absent from Proxmox belongs to it.</param>
    public static IReadOnlyList<DetectedClientDto> Detect(ClientNetworkPlan plan, ClientDatacenterRead read, IReadOnlyList<OpenTofuState> states,
        IReadOnlyList<ClientDto> registry, IReadOnlySet<string>? probeCodes, bool onlyDatacenter)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(states);
        ArgumentNullException.ThrowIfNull(registry);
        var proxmoxCcs = read.Vnets.Select(v => plan.ParseTag(v.Tag)?.Cc).OfType<int>().ToHashSet();
        var stateCcs = onlyDatacenter ? states.SelectMany(s => s.Vnets).Select(v => plan.ParseTag(v.Tag)?.Cc).OfType<int>() : [];
        return [.. proxmoxCcs.Union(stateCcs).Order().Select(cc => One(plan, cc, read, states, registry, probeCodes))];
    }

    private static DetectedClientDto One(ClientNetworkPlan plan, int cc, ClientDatacenterRead read, IReadOnlyList<OpenTofuState> states,
        IReadOnlyList<ClientDto> registry, IReadOnlySet<string>? probeCodes)
    {
        var state = states.Where(s => s.Vnets.Any(v => plan.ParseTag(v.Tag)?.Cc == cc)).OrderBy(s => s.Workspace, StringComparer.Ordinal).FirstOrDefault();
        var vnets = Roles.ToDictionary(r => r, r => read.Vnets.Where(v => v.Tag == plan.Tag(cc, r)).OrderBy(v => v.Name, StringComparer.Ordinal).FirstOrDefault());
        var vlans = Roles.Select(role => Vlan(plan, cc, role, vnets[role], read.Subnets, state)).ToList();

        var prefix = MachinePrefix(cc);
        var pool = PoolOf(cc, read, vnets.Values.OfType<SdnVnetDto>().Select(v => v.Alias).Concat(state?.Vnets.Where(v => plan.ParseTag(v.Tag)?.Cc == cc).Select(v => v.Alias) ?? []));
        var guests = read.Guests.Where(g => !g.IsTemplate && (Same(g.Pool, pool) || g.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase).ToList();
        var stateIds = state?.Machines.Select(m => m.VmId).ToHashSet();
        var machines = guests.Select(g => new ClientMachineDto
        {
            VmId = g.VmId, Name = g.Name, Type = g.Type, Os = g.OsLabel ?? g.OsName, CpuCores = g.CpuCores, MemTotal = g.MemTotal,
            Origin = stateIds is null ? ClientMachineOrigin.Unknown : stateIds.Contains(g.VmId) ? ClientMachineOrigin.OpenTofu : ClientMachineOrigin.Outside
        }).ToList();

        var drifts = new List<ClientDriftDto>();
        foreach (var vlan in vlans)
        {
            var tag = vlan.Tag.ToString(CultureInfo.InvariantCulture);
            if (vlan.State == ClientVlanState.Drift)
                drifts.Add(new ClientDriftDto(ClientDriftKind.VlanRange, tag, vlan.StateCidr, vlan.Cidr));
            else if (vlan.State == ClientVlanState.MissingInProxmox)
                drifts.Add(new ClientDriftDto(ClientDriftKind.VlanMissing, tag, vlan.StateCidr));
        }

        drifts.AddRange(machines.Where(m => m.Origin == ClientMachineOrigin.Outside).Select(m => new ClientDriftDto(ClientDriftKind.MachineOutside, m.Name)));
        if (state is not null)
        {
            var present = read.Guests.Select(g => g.VmId).ToHashSet();
            drifts.AddRange(state.Machines
                .Where(m => !present.Contains(m.VmId) && ((pool is not null && Same(m.Pool, pool)) || (m.Name?.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ?? false)))
                .Select(m => new ClientDriftDto(ClientDriftKind.MachineMissing, m.Name ?? m.VmId.ToString(CultureInfo.InvariantCulture))));
        }

        // Record with the same client number (network deployed by wilco), otherwise the one of its pool.
        var registered = registry.FirstOrDefault(c => c.DatacenterId == read.Datacenter.Id && c.Cc == cc)
                         ?? (pool is null ? null : registry.FirstOrDefault(c => c.DatacenterId == read.Datacenter.Id && Same(c.Pool, pool)));
        var suggested = pool is not null && ClientValidator.IsCode(pool) ? pool : null;
        return new DetectedClientDto
        {
            Cc = cc, Name = NameOf(cc, pool, read, vnets[ClientVlanRole.Security], vnets.Values, state), Datacenter = read.Datacenter, Pool = pool,
            RegistryCode = registered?.Code, SuggestedCode = suggested, Vlans = vlans, Machines = machines,
            Missing = Missing(vlans, pool, machines, read.BackupJobs, registered?.Code, probeCodes), Drifts = drifts,
            Workspace = state?.Workspace, StateAt = state?.At, LastRun = state?.LastRun,
            TakeOverBlocker = registered is not null ? null
                : pool is null ? string.Format(CultureInfo.CurrentCulture, Messages.ClientTakeOver_Error_NoPool, cc.ToString("00", CultureInfo.InvariantCulture))
                : suggested is null ? string.Format(CultureInfo.CurrentCulture, Messages.ClientTakeOver_Error_Code, pool)
                : registry.FirstOrDefault(c => c.Code == suggested) is { } taken
                    ? string.Format(CultureInfo.CurrentCulture, Messages.ClientTakeOver_Error_Known, suggested, taken.Name)
                    : null
        };
    }

    private static ClientVlanDto Vlan(ClientNetworkPlan plan, int cc, ClientVlanRole role, SdnVnetDto? vnet, IReadOnlyList<SdnSubnetDto> subnets,
        OpenTofuState? state)
    {
        var tag = plan.Tag(cc, role);
        var cidr = vnet is null ? null : subnets.Where(s => s.Vnet == vnet.Name).Select(s => s.Cidr).FirstOrDefault();
        var stateVnet = state?.Vnets.FirstOrDefault(v => v.Tag == tag);
        var stateCidr = stateVnet is null ? null : state!.Subnets.Where(s => s.Vnet == stateVnet.Name).Select(s => s.Cidr).FirstOrDefault();
        var vlanState = (vnet is not null, stateVnet is not null) switch
        {
            (true, true) => stateCidr is null || cidr is null || string.Equals(stateCidr, cidr, StringComparison.OrdinalIgnoreCase)
                ? ClientVlanState.UpToDate
                : ClientVlanState.Drift,
            (false, true) => ClientVlanState.MissingInProxmox,
            (true, false) => state is null ? ClientVlanState.ProxmoxOnly : ClientVlanState.OutsideOpenTofu,
            _ => ClientVlanState.Missing
        };
        return new ClientVlanDto { Tag = tag, Role = role, Zone = plan.Zone(role).Name, Vnet = vnet?.Name, Cidr = cidr, StateCidr = stateCidr, State = vlanState };
    }

    /// <summary>Pool of the client: named after a VNet of the client (alias), "cl-NN" or "clNN"; otherwise that of the "clNN-…" machines.</summary>
    private static string? PoolOf(int cc, ClientDatacenterRead read, IEnumerable<string?> aliases)
    {
        var two = cc.ToString("00", CultureInfo.InvariantCulture);
        var names = aliases.OfType<string>().Concat([$"cl-{two}", $"cl{two}"]).ToList();
        var pools = read.Pools.Where(p => !read.ExcludedPools.Contains(p.Id, StringComparer.OrdinalIgnoreCase)).ToList();
        if (pools.FirstOrDefault(p => names.Any(n => Same(n, p.Id))) is { Id: { } named })
            return named;
        var prefix = MachinePrefix(cc);
        return read.Guests.Where(g => g.Pool is not null && g.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                                      && pools.Any(p => Same(p.Id, g.Pool)))
            .GroupBy(g => g.Pool!, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => pools.First(p => Same(p.Id, g.Key)).Id).FirstOrDefault();
    }

    /// <summary>Name: pool comment, alias of the first zone's VNet (or of another), workspace, otherwise "Client CC".</summary>
    private static string NameOf(int cc, string? pool, ClientDatacenterRead read, SdnVnetDto? security, IEnumerable<SdnVnetDto?> vnets, OpenTofuState? state)
    {
        var comment = pool is null ? null : read.Pools.FirstOrDefault(p => Same(p.Id, pool)).Comment;
        var name = new[] { comment, security?.Alias }.Concat(vnets.Select(v => v?.Alias)).Append(state?.Workspace)
            .Select(n => n?.Trim()).FirstOrDefault(n => ClientValidator.Name(n) is null);
        return name ?? string.Format(CultureInfo.CurrentCulture, Messages.ClientTakeOver_DefaultName, cc.ToString("00", CultureInfo.InvariantCulture));
    }

    private static IReadOnlyList<ClientMissingPart> Missing(IReadOnlyList<ClientVlanDto> vlans, string? pool, IReadOnlyList<ClientMachineDto> machines,
        IReadOnlyList<BackupJobInfo> jobs, string? registryCode, IReadOnlySet<string>? probeCodes)
    {
        var missing = new List<ClientMissingPart>();
        foreach (var vlan in vlans.Where(v => v.Vnet is null))
            missing.Add(vlan.Role switch
            {
                ClientVlanRole.Security => ClientMissingPart.SecurityVlan,
                ClientVlanRole.Front => ClientMissingPart.FrontVlan,
                _ => ClientMissingPart.BackVlan
            });
        if (pool is null)
            missing.Add(ClientMissingPart.Pool);
        if (machines.Count > 0 && !machines.Any(m => jobs.Any(j => j.Enabled && Covers(j, m.VmId, pool))))
            missing.Add(ClientMissingPart.Backups);
        if (probeCodes is not null && machines.Count > 0 && (registryCode is null || !probeCodes.Contains(registryCode)))
            missing.Add(ClientMissingPart.Probes);
        return missing;
    }

    private static bool Covers(BackupJobInfo job, int vmId, string? pool) =>
        (job.All && !job.Excluded.Contains(vmId)) || job.VmIds.Contains(vmId) || (pool is not null && Same(job.Pool, pool));

    private static bool Same(string? a, string? b) => a is not null && b is not null && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
