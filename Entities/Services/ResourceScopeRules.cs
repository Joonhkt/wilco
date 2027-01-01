using Entities.Models;
using Entities.Resources;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>
///     Resources a person can USE (object groups): storages, networks, ISOs, templates and destination pool of a
///     creation, a clone, a restore, a disk, a card or a mounted ISO. Pure core, read by <c>IResourceScope</c> (refusal on
///     sending) and by the choices of "New VM" (reduced lists). The whole datacenter (or "all") restricts nothing.
/// </summary>
public static class ResourceScopeRules
{
    /// <summary>The person does not have the whole datacenter for this function: their resources are those of their object groups.</summary>
    public static bool Restricted(AccessScope scope, string datacenterId) => !scope.CoversDatacenter(datacenterId);

    /// <summary>
    ///     Permitted storage; null (that of the source, of a clone without a chosen storage): only for whoever covers all the storages of the
    ///     datacenter ("all" or the whole datacenter).
    /// </summary>
    public static bool CoversStorage(AccessScope scope, string datacenterId, string? storage) =>
        scope.CoversStorage(datacenterId, string.IsNullOrWhiteSpace(storage) ? ObjectGroupRules.Wildcard : storage.Trim());

    /// <summary>
    ///     Bridge of a card: a known SDN VNet is checked in its zone (a member zone covers its VNets), otherwise it is a node bridge
    ///     (zone <see cref="AccessRules.LocalNetworkZone" />, with its VLAN).
    /// </summary>
    public static bool CoversBridge(AccessScope scope, string datacenterId, string bridge, int? vlan, IEnumerable<NetworkVnet> vnets)
    {
        var name = bridge.Trim();
        var vnet = vnets.FirstOrDefault(v => string.Equals(v.Name, name, StringComparison.Ordinal));
        return vnet is { Zone.Length: > 0 }
            ? scope.CoversNetwork(datacenterId, vnet.Zone, vnet.Name)
            : scope.CoversBridge(datacenterId, name, vlan);
    }

    /// <summary>
    ///     Destination pool of a created VM: free on the whole datacenter; otherwise mandatory and granted for creation itself (pool member
    ///     of one of their groups). Returns the refusal, or null.
    /// </summary>
    public static string? PoolRefusal(AccessScope scope, string datacenterId, string? pool)
    {
        if (!Restricted(scope, datacenterId))
            return null;
        if (string.IsNullOrWhiteSpace(pool))
            return Messages.ResourceScope_PoolRequired;
        return scope.Pools(datacenterId).Contains(pool.Trim(), StringComparer.Ordinal)
            ? null
            : F(Messages.ResourceScope_PoolRefused, pool.Trim());
    }

    /// <summary>Names and numbers taken for the clone reduced to the VMs visible to the limited account: never the name or number of a VM outside
    /// their groups.</summary>
    public static CloneOptionsDto CloneUsed(CloneOptionsDto options, IReadOnlyCollection<GuestSummary> visible)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(visible);
        var names = visible.Select(g => g.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var ids = visible.Select(g => g.VmId).ToHashSet();
        return options with { UsedNames = [.. options.UsedNames.Where(names.Contains)], UsedVmIds = [.. options.UsedVmIds.Where(ids.Contains)] };
    }

    /// <summary>
    ///     "New VM" choices reduced to the resources of their groups: VNets (and unusable VNets) and bridges of their networks, storages, ISOs and
    ///     templates; nodes reduced to the name and free RAM (those where a VM can be born, "Automatic: the most free" ticked by default); names
    ///     taken reduced to the VMs they see; no container (LXC creation: whole datacenter). Whole datacenter: unchanged.
    /// </summary>
    public static NewVmOptionsDto Options(NewVmOptionsDto options, AccessScope scope, string datacenterId, IReadOnlyCollection<NetworkVnet> vnets,
        IReadOnlyDictionary<int, string?> templatePools, IEnumerable<string> visibleNames, AccessScope? infrastructure = null)
    {
        if (!Restricted(scope, datacenterId))
            return options;
        bool Vnet(string name) => CoversBridge(scope, datacenterId, name, null, vnets);
        var reduced = options with
        {
            Vnets = [.. options.Vnets.Where(v => Vnet(v.Name))],
            UnusableVnets = [.. options.UnusableVnets.Where(v => Vnet(v.Name))],
            Bridges = [.. options.Bridges.Where(b => Vnet(b.Name))],
            Storages = [.. options.Storages.Where(s => scope.CoversStorage(datacenterId, s.Storage))],
            Isos = [.. options.Isos.Where(i => scope.CoversIso(datacenterId, i.VolId))],
            Templates = [.. options.Templates.Where(t => scope.CoversTemplate(datacenterId, t.VmId, templatePools.GetValueOrDefault(t.VmId)))],
            Nodes =
            [
                .. options.Nodes.Where(n => n.Online && n.Maintenance is null && !n.NoKvm && NodeAllowed(scope, infrastructure, datacenterId, n.Name))
                    .Select(n => new NewVmNodeDto { Name = n.Name, Online = true, MemFree = NewVmRules.FreeMemory(n), Recommended = n.Recommended })
            ],
            NodesRestricted = true,
            NodesPickable = infrastructure?.HasNodeIn(datacenterId) == true,
            UsedNames = [.. visibleNames.Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal)],
            ContainerStorages = [],
            ContainerTemplates = [],
            Appliances = [],
            TemplateStorages = []
        };
        return WithoutForeignNodes(reduced, n => infrastructure?.CoversNode(datacenterId, n) == true);
    }

    /// <summary>"Automatic" node of the choices of a person without a member node: never a valid node name (parentheses), taken by the API.</summary>
    public const string AutoNodeAlias = "(auto)";

    /// <summary>
    ///     No node name outside their scope in their choices. With member nodes: bridges, storages, ISOs and nodes
    ///     lacking snippets reduced to theirs, the node of a template or an unreadable CPU elsewhere becomes "another node". Without a node:
    ///     the only start node (<see cref="AutomaticStartNode" />) under <see cref="AutoNodeAlias" />. The CPU host count is never told.
    /// </summary>
    private static NewVmOptionsDto WithoutForeignNodes(NewVmOptionsDto options, Func<string, bool> reads)
    {
        var start = options.NodesPickable ? null : AutomaticStartNode(options);
        var mine = options.NodesPickable ? options.Nodes.Select(n => n.Name).ToHashSet(StringComparer.Ordinal)
            : start is null ? [] : new HashSet<string>(StringComparer.Ordinal) { start };
        // A node they read (even without KVM, outside usable nodes) keeps its name on a template or the CPU.
        string Name(string node) => options.NodesPickable && reads(node) ? node
            : !mine.Contains(node) ? Messages.Maintenance_Hidden_Node : options.NodesPickable ? node : AutoNodeAlias;
        return options with
        {
            Nodes = [.. options.Nodes.Where(n => mine.Contains(n.Name)).Select(n => n with { Name = Name(n.Name) })],
            Bridges = [.. options.Bridges.Where(b => mine.Contains(b.Node)).Select(b => b with { Node = Name(b.Node) })],
            Storages = [.. options.Storages.Where(s => mine.Contains(s.Node)).Select(s => s with { Node = Name(s.Node) })],
            Isos = [.. options.Isos.Where(i => mine.Contains(i.Node)).Select(i => i with { Node = Name(i.Node) })],
            Templates = [.. options.Templates.Select(t => t with { Node = Name(t.Node) })],
            SnippetStorageMissingOn = [.. options.SnippetStorageMissingOn.Where(mine.Contains).Select(Name)],
            Cpu = options.Cpu with
            {
                Hosts = 0, Unread = options.Cpu.Unread is { } unread ? Name(unread) : null,
                NodeModels = options.Cpu.NodeModels.Where(m => mine.Contains(m.Key)).ToDictionary(m => Name(m.Key), m => m.Value, StringComparer.Ordinal)
            }
        };
    }

    /// <summary>
    ///     CPU type seen by a person who does not read the whole datacenter (VM page): hosts never counted (0), models of the
    ///     nodes they read only, node unreadable elsewhere "another node".
    /// </summary>
    public static CpuChoiceDto CpuChoice(CpuChoiceDto cpu, Func<string, bool> reads)
    {
        ArgumentNullException.ThrowIfNull(cpu);
        ArgumentNullException.ThrowIfNull(reads);
        return cpu with
        {
            Hosts = 0, Unread = cpu.Unread is { } unread && !reads(unread) ? Messages.Maintenance_Hidden_Node : cpu.Unread,
            NodeModels = cpu.NodeModels.Where(m => reads(m.Key)).ToDictionary(m => m.Key, m => m.Value, StringComparer.Ordinal)
        };
    }

    /// <summary>
    ///     Start node of a limited creation with no node to choose: the one the API would take (<see cref="AutomaticNode" />, the most free) among
    ///     those that have one of their storages and something to install (one of their ISOs, or a clonable template); failing that, one of their
    ///     storages only.
    ///     Same computation at the API (choices sent under <see cref="AutoNodeAlias" />) and on screen.
    /// </summary>
    public static string? AutomaticStartNode(NewVmOptionsDto options)
    {
        ArgumentNullException.ThrowIfNull(options);
        bool Storage(string node) => options.Storages.Any(s => s.Node == node);
        bool Source(string node) => options.Isos.Any(i => i.Node == node) || options.Templates.Any(t => TemplateReadinessRules.CloneRefusal(t, node) is null);
        return AutomaticNode(options.Nodes, n => Storage(n) && Source(n)) ?? AutomaticNode(options.Nodes, Storage);
    }

    /// <summary>
    ///     Node permitted to create or clone: without the whole datacenter or a member node in their groups (<paramref name="infrastructure" />: what
    ///     their member nodes open), any usable node ("Automatic: the most free"); with a member node, those only.
    /// </summary>
    public static bool NodeAllowed(AccessScope scope, AccessScope? infrastructure, string datacenterId, string node) =>
        !Restricted(scope, datacenterId) || infrastructure is null || !infrastructure.HasNodeIn(datacenterId) || infrastructure.CoversNode(datacenterId, node);

    /// <summary>
    ///     "Automatic: the most free" node: among the usable nodes (online, not in maintenance, with KVM) that carry what is put on them
    ///     (<paramref name="carries" />: chosen storage, ISO, template), the one with the most free RAM, then the name. Same computation on screen
    ///     (node shown) and at the API (node taken when the request names none): both land on the same node.
    /// </summary>
    public static string? AutomaticNode(IEnumerable<NewVmNodeDto> nodes, Func<string, bool> carries) =>
        nodes.Where(n => NewVmRules.NodeRefusal(n) is null && carries(n.Name))
            .OrderByDescending(NewVmRules.FreeMemory)
            .ThenBy(n => n.Name, StringComparer.Ordinal)
            .FirstOrDefault()?.Name;

    /// <summary>
    ///     "(auto)" node of a migration requested by an account without a member node: among the permitted targets (<paramref name="allowed" />)
    ///     that Proxmox accepts and where the VM fits, the one with the most free RAM, then the name (same rule as New VM).
    /// </summary>
    public static string? MigrationAutomaticNode(IEnumerable<MigrationCandidate> candidates, Func<string, bool> allowed) =>
        candidates.Where(c => c.Allowed && c.Fits && allowed(c.Node))
            .OrderByDescending(c => c.MemTotal - c.MemUsed)
            .ThenBy(c => c.Node, StringComparer.Ordinal)
            .FirstOrDefault()?.Node;

    /// <summary>Storages of the list that their groups permit (whole datacenter: all).</summary>
    public static IReadOnlyList<T> Storages<T>(IEnumerable<T> items, AccessScope scope, string datacenterId, Func<T, string> storage) =>
        [.. items.Where(i => !Restricted(scope, datacenterId) || scope.CoversStorage(datacenterId, storage(i)))];

    /// <summary>
    ///     Backup shown: that of a previous VM with the same number (number reused) only to whoever reads the whole datacenter;
    ///     the earlier VM was not in the scope of a limited person (same rule as the tasks of a reused number).
    /// </summary>
    public static bool ShowsBackup(BackupDto backup, AccessScope read, string datacenterId)
    {
        ArgumentNullException.ThrowIfNull(backup);
        return !backup.OfEarlierGuest || !Restricted(read, datacenterId);
    }

    /// <summary>
    ///     Storage chosen by default on restore ("": the original ones): original if they are all theirs (or whole datacenter), otherwise the
    ///     first of their permitted storages ("original" would be refused with a 403 on sending).
    /// </summary>
    public static string RestoreDefault(AccessScope scope, string datacenterId, IEnumerable<string> origin, IEnumerable<string> mine) =>
        OriginAllowed(scope, datacenterId, origin) ? "" : mine.FirstOrDefault() ?? "";

    /// <summary>"Original storages" of a restore permitted: whole datacenter, or all the original storages in their groups (same rule as the API).</summary>
    public static bool OriginAllowed(AccessScope scope, string datacenterId, IEnumerable<string> origin) =>
        !Restricted(scope, datacenterId) || origin.All(s => scope.CoversStorage(datacenterId, s));

    /// <summary>ISOs of the list that their groups permit (whole datacenter: all).</summary>
    public static IReadOnlyList<T> Isos<T>(IEnumerable<T> items, AccessScope scope, string datacenterId, Func<T, string> volumeId) =>
        [.. items.Where(i => !Restricted(scope, datacenterId) || scope.CoversIso(datacenterId, volumeId(i).Trim()))];

    /// <summary>Networks (VNets, bridges) of the list that their groups permit, without VLAN (whole datacenter: all).</summary>
    public static IReadOnlyList<NetworkChoiceDto> Networks(IEnumerable<NetworkChoiceDto> choices, AccessScope scope, string datacenterId,
        IReadOnlyCollection<NetworkVnet> vnets) =>
        [.. choices.Where(c => !Restricted(scope, datacenterId) || CoversBridge(scope, datacenterId, c.Name, null, vnets))];

    /// <summary>
    ///     Targets of a clone reduced to their groups: permitted nodes, permitted storages of each; "same storage as the source" (linked clone,
    ///     empty storage) only for whoever has them all (<see cref="CoversStorage" />); a node without a storage of theirs is not offered. Whole
    ///     datacenter: unchanged.
    /// </summary>
    public static CloneOptionsDto CloneOptions(CloneOptionsDto options, AccessScope scope, AccessScope? infrastructure, string datacenterId)
    {
        var reduced = CloneReduced(options, scope, infrastructure, datacenterId);
        if (ReferenceEquals(reduced, options) || reduced.NodesPickable)
            return reduced;
        // Without a member node, the only destination node (CloneStartNode), named only if it carries the source (their VM: node they see),
        // otherwise "(auto)", taken by the API on sending; no other node.
        // None can receive it: the first one, for its reason only.
        var start = CloneStartNode(reduced) ?? (reduced.Nodes.Count > 0 ? reduced.Nodes[0].Name : null);
        string Name(string node) => node == reduced.SourceNode ? node : AutoNodeAlias;
        return reduced with
        {
            Nodes =
            [
                .. reduced.Nodes.Where(n => n.Name == start)
                    .Select(n => n with { Name = Name(n.Name), Storages = [.. n.Storages.Select(st => st with { Node = Name(st.Node) })] })
            ]
        };
    }

    /// <summary>Destination node of a clone without a named node, for an account without a member node ("(auto)" on sending); null: none.</summary>
    public static string? CloneTarget(CloneOptionsDto options, AccessScope scope, AccessScope? infrastructure, string datacenterId) =>
        CloneStartNode(CloneReduced(options, scope, infrastructure, datacenterId));

    /// <summary>Destination node offered by default (same rule as the window): that of the source if it can receive it, otherwise the first one
    /// that can.</summary>
    public static string? CloneStartNode(CloneOptionsDto options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return options.Nodes.FirstOrDefault(n => n.Name == options.SourceNode && n.Unavailable is null)?.Name
               ?? options.Nodes.FirstOrDefault(n => n.Unavailable is null)?.Name;
    }

    private static CloneOptionsDto CloneReduced(CloneOptionsDto options, AccessScope scope, AccessScope? infrastructure, string datacenterId) =>
        !Restricted(scope, datacenterId)
            ? options
            : options with
            {
                SourceStorageAllowed = CoversStorage(scope, datacenterId, null),
                NodesPickable = infrastructure?.HasNodeIn(datacenterId) == true,
                Pools = [.. scope.Pools(datacenterId).Order(StringComparer.Ordinal)],
                Nodes =
                [
                    .. options.Nodes.Where(n => NodeAllowed(scope, infrastructure, datacenterId, n.Name))
                        .Select(n => n with { Storages = Storages(n.Storages, scope, datacenterId, s => s.Storage) })
                        .Where(n => n.Storages.Count > 0)
                ]
            };

    /// <summary>Plan of a bulk migration: targets reduced to the nodes they read; without a member node, none ("(auto)").</summary>
    public static BulkMigrationPlanDto BulkMigrationPlan(BulkMigrationPlanDto plan, AccessScope infrastructure, string datacenterId)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(infrastructure);
        return !Restricted(infrastructure, datacenterId) ? plan : plan with
        {
            Candidates = [.. plan.Candidates.Where(c => infrastructure.CoversNode(datacenterId, c.Node))],
            AutoTarget = !infrastructure.HasNodeIn(datacenterId)
        };
    }

    /// <summary>
    ///     Migration plan reduced to their groups: storages offered for the local disks (shared, per node, choice squares); the
    ///     default of a node outside their groups becomes the first of theirs, or nothing. Whole datacenter: unchanged (same instance).
    /// </summary>
    public static MigrationPlanDto MigrationPlan(MigrationPlanDto plan, AccessScope scope, string datacenterId, AccessScope? infrastructure = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var reduced = MigrationStoragesPlan(plan, scope, datacenterId);
        if (infrastructure is null || !Restricted(infrastructure, datacenterId))
            return reduced;
        // Target nodes reduced to those they read (member nodes); none: empty list, without name or count. Raw Proxmox answer
        // never shown: masked, its node lists would still tell their number ("another node" repeated).
        return reduced with
        {
            Candidates =
            [
                .. reduced.Candidates.Where(c => infrastructure.CoversNode(datacenterId, c.Node)).Select(c => c with
                {
                    Move = c.Move with
                    {
                        Reasons = [.. c.Move.Reasons.Select(r => MoveTexts.WithHosts(r, n => infrastructure.CoversNode(datacenterId, n) ? n : Messages.Maintenance_Hidden_Node))]
                    }
                })
            ],
            ProxmoxPrecondition = null,
            AutoTarget = !infrastructure.HasNodeIn(datacenterId)
        };
    }

    private static MigrationPlanDto MigrationStoragesPlan(MigrationPlanDto plan, AccessScope scope, string datacenterId)
    {
        if (!Restricted(scope, datacenterId))
            return plan;
        bool Mine(string storage) => CoversStorage(scope, datacenterId, storage);
        return plan with
        {
            TargetStorages = [.. plan.TargetStorages.Where(Mine)],
            Candidates =
            [
                .. plan.Candidates.Select(c =>
                {
                    IReadOnlyList<string> storages = [.. c.TargetStorages.Where(Mine)];
                    return c with
                    {
                        TargetStorages = storages, StorageChoices = [.. c.StorageChoices.Where(s => Mine(s.Storage))],
                        DefaultTargetStorage = c.DefaultTargetStorage is { } chosen && Mine(chosen) ? chosen : c.DefaultTargetStorage is null || storages.Count == 0 ? null : storages[0]
                    };
                })
            ]
        };
    }

    /// <summary>Storages that a migration names (target of the local disks, source → target map); empty: nothing is chosen, Proxmox keeps the same
    /// one.</summary>
    public static IReadOnlyList<string> MigrationStorages(MigrateRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return [.. (request.StorageMap?.Values ?? []).Append(request.TargetStorage ?? "").Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim())
            .Distinct(StringComparer.Ordinal)];
    }

    /// <summary>
    ///     PCI or USB mapping passed to a VM: without the whole datacenter for the configuration, the right on mappings ("Node maintenance",
    ///     <paramref name="mappings" />) on the VM's node, a mapping binding the VM to the hardware of that node.
    /// </summary>
    public static bool CoversMapping(AccessScope scope, AccessScope mappings, string datacenterId, string node) =>
        !Restricted(scope, datacenterId) || mappings.CoversNode(datacenterId, node);
}
