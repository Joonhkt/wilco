using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     MCP server of the infrastructure: pure core, tested. Datacenter designated by the agent (identifier, name or number), inventory
///     filters, and the short text replies (one line per object, the number of the Proxmox task and of the operation to follow), read by
///     the agent and repeated to the person.
/// </summary>
public static partial class InfraMcpRules
{
    /// <summary>Maximum lines in a list by default, and maximum requested (bounds of the tool, like a field length).</summary>
    public const int DefaultLimit = 100;

    public const int MaxLimit = 500;

    /// <summary>Maximum ISOs shown in the choices of a new VM (the most recent ones).</summary>
    public const int MaxIsos = 20;

    private static CultureInfo C => CultureInfo.CurrentCulture;

    /// <summary>
    ///     Datacenter by identifier, name (case ignored), number, or address name ("lyon-lab", the one of the screen links and of the arming);
    ///     null if it is not among those of the person.
    /// </summary>
    public static DatacenterDto? FindDatacenter(IReadOnlyList<DatacenterDto> datacenters, string? text) =>
        FindDatacenter(datacenters, d => (d.Id, d.Name, d.Number), text);

    /// <summary>
    ///     Same lookup (identifier, name, number, address name) on any list of datacenters: the door of the tools and the mask of their
    ///     errors find the same one, whatever the way of naming it.
    /// </summary>
    public static T? FindDatacenter<T>(IReadOnlyList<T> datacenters, Func<T, (string Id, string Name, int Number)> key, string? text) where T : class
    {
        ArgumentNullException.ThrowIfNull(datacenters);
        ArgumentNullException.ThrowIfNull(key);
        var value = (text ?? "").Trim();
        if (value.Length == 0)
            return null;
        return datacenters.FirstOrDefault(d => string.Equals(key(d).Id, value, StringComparison.Ordinal))
               ?? datacenters.FirstOrDefault(d => string.Equals(key(d).Name, value, StringComparison.OrdinalIgnoreCase))
               ?? (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number)
                   ? datacenters.FirstOrDefault(d => key(d).Number == number)
                   : null)
               ?? (RouteNameTable.Of(datacenters.Select(d => (key(d).Id, key(d).Name))).IdOf(value) is { } id
                   ? datacenters.FirstOrDefault(d => key(d).Id == id)
                   : null);
    }

    /// <summary>A list carries a null item ("features: [null]"); a null alone stays "missing".</summary>
    public static bool HasNullItem(System.Text.Json.JsonElement value) =>
        value.ValueKind == System.Text.Json.JsonValueKind.Array && value.EnumerateArray().Any(e => e.ValueKind == System.Text.Json.JsonValueKind.Null);

    /// <summary>
    ///     Arguments of a tool call compared to its parameters (<paramref name="parameters" />, in order, and those that are required):
    ///     a missing required parameter or an unknown argument is named, with the list of parameters; null if all is well.
    /// </summary>
    /// <remarks>
    ///     A required one given as null (<paramref name="nulls" />) counts as missing; a value outside the allowed list of the schema
    ///     (<paramref name="values" />: parameter → value, <paramref name="allowed" />: parameter → list) is refused with that list, instead
    ///     of being ignored (type "vms": the whole inventory) or taken for another one (mode "securty": all updates).
    /// </remarks>
    /// <remarks>
    ///     A number outside the bounds of the schema (<paramref name="numbers" />: parameter → value, <paramref name="ranges" />: parameter →
    ///     minimum and maximum) is refused with these bounds, instead of being brought back without saying so (limit 0 → 1) or ending up as
    ///     "not found" (vmId 5).
    /// </remarks>
    public static string? ArgumentProblem(string tool, IReadOnlyList<string> parameters, IReadOnlyCollection<string> required, IEnumerable<string> given,
        IEnumerable<string>? nulls = null, IReadOnlyDictionary<string, string>? values = null,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? allowed = null, IReadOnlyDictionary<string, double>? numbers = null,
        IReadOnlyDictionary<string, (double? Min, double? Max)>? ranges = null)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        ArgumentNullException.ThrowIfNull(required);
        ArgumentNullException.ThrowIfNull(given);
        var names = given.ToList();
        var empty = (nulls ?? []).ToHashSet(StringComparer.Ordinal);
        if (names.FirstOrDefault(n => !parameters.Contains(n, StringComparer.Ordinal)) is { } unknown)
            return string.Format(C, Messages.Error_Mcp_ArgumentUnknown, tool, unknown, Parameters(parameters, required));
        if (required.FirstOrDefault(r => !names.Contains(r, StringComparer.Ordinal) || empty.Contains(r)) is { } missing)
            return string.Format(C, Messages.Error_Mcp_ArgumentMissing, tool, missing, Parameters(parameters, required));
        foreach (var (name, value) in values ?? new Dictionary<string, string>())
        {
            if (allowed is not null && allowed.TryGetValue(name, out var list) && list.Count > 0 && AllowedSpelling(list, value) is null)
                return string.Format(C, Messages.Error_Mcp_ArgumentValue, tool, name, value, string.Join(", ", list));
        }

        foreach (var (name, number) in numbers ?? new Dictionary<string, double>())
        {
            if (ranges is not null && ranges.TryGetValue(name, out var range) && (number < range.Min || number > range.Max))
                return string.Format(C, Messages.Error_Mcp_ArgumentRange, tool, name, Number(number), range.Min is { } min ? Number(min) : "—",
                    range.Max is { } max ? Number(max) : "—");
        }

        return null;
    }

    /// <summary>Value of the schema list written in another case ("start"): the one of the list ("Start"); null if none.</summary>
    public static string? AllowedSpelling(IReadOnlyList<string> list, string value) =>
        list.FirstOrDefault(v => string.Equals(v, value.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>
    ///     Description of a parameter that says nothing more than its name and that of the tool ("Node name." for node, "Rule enabled." for
    ///     enabled of edit_firewall_rule): the list of tools leaves it out. A digit, an example, a unit or a format keep it.
    /// </summary>
    public static bool DescriptionRestatesName(string tool, string parameter, string? description)
    {
        if (string.IsNullOrWhiteSpace(description) || description.Any(char.IsDigit))
            return string.IsNullOrWhiteSpace(description);
        var known = NameWords(tool).Concat(NameWords(parameter)).Append("name").ToHashSet(StringComparer.Ordinal);
        var words = DescriptionWords().Matches(description.ToLowerInvariant()).Select(m => m.Value).Where(w => !_FillerWords.Contains(w)).ToList();
        return words.Count > 0 && words.All(known.Contains) && !description.Contains(':', StringComparison.Ordinal) && !description.Contains('(', StringComparison.Ordinal);
    }

    private static readonly HashSet<string> _FillerWords = new(["the", "a", "an", "of", "to", "this", "its", "is", "for", "in", "on", "by", "with", "as"], StringComparer.Ordinal);

    private static IEnumerable<string> NameWords(string name) =>
        NameWordBreak().Replace(name.Replace('_', ' '), " ").ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);

    [GeneratedRegex("[a-z]+", RegexOptions.CultureInvariant)]
    private static partial Regex DescriptionWords();

    [GeneratedRegex("(?<=[a-z0-9])(?=[A-Z])", RegexOptions.CultureInvariant)]
    private static partial Regex NameWordBreak();

    /// <summary>Audit detail of an action refused because of its parameters: the targeted VM (and its datacenter) then the reason.</summary>
    public static string RefusalDetail(string? datacenter, int? vmId, string reason) =>
        vmId is { } id ? string.Format(C, Messages.Mcp_Refusal_OnVm, id, string.IsNullOrWhiteSpace(datacenter) ? "—" : datacenter.Trim(), reason) : reason;

    private static string Number(double value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>"datacenter, vmId, snapshot, startAfter (optional)": the parameters of a tool, the optional ones marked.</summary>
    public static string Parameters(IReadOnlyList<string> parameters, IReadOnlyCollection<string> required)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        ArgumentNullException.ThrowIfNull(required);
        return string.Join(", ", parameters.Select(p => required.Contains(p) ? p : string.Format(C, Messages.Mcp_Param_Optional, p)));
    }

    /// <summary>Requested lines, brought back between 1 and <see cref="MaxLimit" />; <see cref="DefaultLimit" /> if nothing is requested.</summary>
    public static int Limit(int? requested) => Math.Clamp(requested ?? DefaultLimit, 1, MaxLimit);

    /// <summary>
    ///     VMs of the inventory that pass the filters: node, type ("vm", "lxc"), Proxmox state (running, stopped, paused), text in the
    ///     name, the number, a tag or a known IP address (<paramref name="ips" />, like the Inventory: <see cref="InventoryIpSearch" />); several words
    ///     must all be found there ("docker 01"). Templates only if they are asked for (type "template").
    /// </summary>
    public static IReadOnlyList<GuestSummary> FilterGuests(IEnumerable<GuestSummary> guests, string? node, string? type, string? status, string? search,
        IReadOnlyDictionary<(string DatacenterId, int VmId), IReadOnlyList<string>>? ips = null, string? pool = null, string? os = null)
    {
        ArgumentNullException.ThrowIfNull(guests);
        var kind = (type ?? "").Trim().ToLowerInvariant();
        var words = GuestSearchRules.Words(search);

        bool Matches(GuestSummary g, string word) =>
            GuestSearchRules.Matches(g, word)
            || InventoryIpSearch.Match(word, IpsOf(ips, g)) is not null;

        return
        [
            .. guests
                .Where(g => string.IsNullOrWhiteSpace(node) || string.Equals(g.Node, node.Trim(), StringComparison.OrdinalIgnoreCase))
                .Where(g => kind switch
                {
                    "vm" or "qemu" => g.Type == GuestType.Qemu && !g.IsTemplate,
                    "lxc" or "ct" or "container" => g.Type == GuestType.Lxc && !g.IsTemplate,
                    "template" => g.IsTemplate,
                    _ => !g.IsTemplate
                })
                .Where(g => string.IsNullOrWhiteSpace(status) || string.Equals(g.Status, status.Trim(), StringComparison.OrdinalIgnoreCase))
                .Where(g => words.All(w => Matches(g, w)))
                .Where(g => string.IsNullOrWhiteSpace(pool) || string.Equals(g.Pool, pool.Trim(), StringComparison.OrdinalIgnoreCase))
                .Where(g => OsMatches(g, os))
                .OrderBy(g => g.DatacenterName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(g => g.VmId)
        ];
    }

    /// <summary>
    ///     describe_key tool: what the key of the call can do. Its permissions (<paramref name="scope" />, null: all those of its
    ///     person), where it acts (<paramref name="groups" />: number and name of its object groups, name null for a group that is gone; null:
    ///     everywhere), what is closed to it, then its functions with the number of objects of each (<paramref name="grants" />, already limited).
    /// </summary>
    public static string Key(string? scope, IReadOnlyList<(string Id, string? Name)>? groups, IReadOnlyCollection<AccessGrant> grants)
    {
        ArgumentNullException.ThrowIfNull(grants);
        var text = new StringBuilder();
        text.AppendLine(string.Format(C, Messages.Mcp_Key_Rights, string.IsNullOrWhiteSpace(scope) ? Messages.Mcp_Key_AllRights : scope));
        if (groups is null)
            text.AppendLine(Messages.Mcp_Key_Everywhere);
        else
        {
            text.AppendLine(string.Format(C, Messages.Mcp_Key_Groups,
                string.Join(", ", groups.Select(g => g.Name is null ? string.Format(C, Messages.Mcp_Key_GroupGone, g.Id) : g.Name))));
            text.AppendLine(Messages.Mcp_Key_Closed);
        }

        if (grants.Count == 0)
        {
            text.AppendLine(Messages.Mcp_Key_Nothing);
            return text.ToString().TrimEnd();
        }

        text.AppendLine(Messages.Mcp_Key_Functions);
        foreach (var function in grants.GroupBy(g => g.Capability, StringComparer.Ordinal).OrderBy(g => FunctionCatalog.Rank(g.Key)))
            // The function of the screen (Permissions page), like why_hidden, never "VmPower".
            text.AppendLine(string.Format(C, Messages.Mcp_Key_Function, FunctionCatalog.Find(function.Key)?.Label ?? function.Key,
                function.Any(g => g.ScopeType == ScopeType.All)
                    ? Messages.Mcp_Key_Everything
                    : Words.Format(function.Select(g => (g.ScopeType, g.ScopeId)).Distinct().Count(), Messages.Mcp_Key_Objects_One, Messages.Mcp_Key_Objects_Many)));
        return text.ToString().TrimEnd();
    }

    /// <summary>
    ///     "Given to" of each object group (get_object_group_holders tool): one line per group, those who hold it (person,
    ///     group or key, their role, the group through which); "no results" for a group given to nobody.
    /// </summary>
    public static string GroupHolders(IReadOnlyDictionary<string, IReadOnlyList<ObjectHolderDto>> given, int limit)
    {
        ArgumentNullException.ThrowIfNull(given);
        return Lines([.. given.OrderBy(g => g.Key, StringComparer.Ordinal)],
            g => Words.Labeled(g.Key, g.Value.Count == 0 ? Messages.Mcp_List_Empty : string.Join(", ", g.Value.Take(limit).Select(h => Inline(h, 1)))), limit);
    }

    /// <summary>
    ///     The first <paramref name="limit" /> lines of a list rendered among others, then "and N more" beyond: an agent knows
    ///     the list is cut; nothing if it is empty.
    /// </summary>
    public static IEnumerable<string> ShownSelect<T>(this IReadOnlyCollection<T> items, int limit, Func<T, string> line)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(line);
        foreach (var item in items.Take(limit))
            yield return line(item);
        if (items.Count > limit)
            yield return string.Format(C, Messages.Mcp_List_More, items.Count - limit);
    }

    /// <summary>Lines, then "and N more" beyond the limit; "no results" if empty.</summary>
    public static string Lines<T>(IReadOnlyCollection<T> items, Func<T, string> line, int limit)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(line);
        if (items.Count == 0)
            return Messages.Mcp_List_Empty;
        var text = new StringBuilder();
        foreach (var item in items.Take(limit))
            text.AppendLine(line(item));
        if (items.Count > limit)
            text.AppendLine(string.Format(C, Messages.Mcp_List_More, items.Count - limit));
        return text.ToString().TrimEnd();
    }

    /// <summary>
    ///     List read from the inventory, preceded by the unreachable datacenters (with the reason): without it "No results" would pass for an
    ///     empty datacenter.
    /// </summary>
    public static string WithUnreachable(string text, IEnumerable<DatacenterHealth> datacenters)
    {
        ArgumentNullException.ThrowIfNull(datacenters);
        var down = datacenters.Where(d => !d.Reachable)
            .Select(d => d.Error?.Message is { Length: > 0 } reason ? $"{d.Datacenter.Name} ({reason.TrimEnd('.')})" : d.Datacenter.Name)
            .ToList();
        return down.Count == 0 ? text : string.Format(C, Messages.Mcp_Dc_Unreachable, string.Join(", ", down)) + Environment.NewLine + text;
    }

    public static string Datacenter(DatacenterDto dc) =>
        string.Format(C, Messages.Mcp_Dc_Line, dc.Name, dc.Id, dc.Number,
            dc.Protection == DatacenterProtection.Production ? Messages.Mcp_Protection_Production : Messages.Mcp_Protection_Test);

    public static string Node(NodeSummary node) => NodeLine(node, null);

    /// <summary>
    ///     A node on one line. <paramref name="mine" />: the VMs of the node that the person sees, when they only see part of them
    ///     ("N of them yours", like the tile of the node); null when they see everything.
    /// </summary>
    public static string NodeLine(NodeSummary node, int? mine)
    {
        ArgumentNullException.ThrowIfNull(node);
        return string.Format(C, Messages.Mcp_Node_Line, node.Name, node.DatacenterName, node.Status, node.GuestCount, node.RunningGuestCount,
            Percent(node.CpuUsage), DisplayFormat.Bytes(node.MemUsed), DisplayFormat.Bytes(node.MemTotal))
        + (mine is { } own ? string.Format(C, Messages.Mcp_Node_Mine, own) : "")
        + (node.Maintenance is { Length: > 0 } maintenance ? string.Format(C, Messages.Mcp_Node_Maintenance, maintenance) : "");
    }

    /// <summary>
    ///     VMs of the node that the person sees when they only see part of them, otherwise null: same rule as the "VMs and CTs" tile of the node
    ///     (<see cref="NodePlanRules.GuestsTile" />).
    /// </summary>
    public static int? MineOf(NodeSummary node, IEnumerable<GuestSummary> visibleGuests)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(visibleGuests);
        var visible = visibleGuests.Count(g => g.DatacenterId == node.DatacenterId && g.Node == node.Name);
        return NodePlanRules.GuestsTile(node, false, visible, 0).Mine;
    }

    /// <summary>
    ///     A node on one line (<see cref="Node(NodeSummary)" />, unchanged), followed by its hardware lines: CPU, RAM, disks.
    ///     <paramref name="specs" /> null (node offline, reading failed): the line alone.
    /// </summary>
    public static string Node(NodeSummary node, NodeHardwareSpecs? specs, int? mine = null) =>
        specs is null ? NodeLine(node, mine) : string.Join(Environment.NewLine, [NodeLine(node, mine), .. NodeSpecLines(specs)]);

    /// <summary>
    ///     Hardware lines of a node: "CPU: model, 1 × 8 cores, 16 threads, 2.1 GHz nominal, 2999 MHz read", "RAM: 64 GiB, DDR5 4800 MT/s,
    ///     16 modules" (or "type — (no IPMI)"), "Disks: nvme0n1 NVMe 1.92 TB (model); sda SATA 480 GB (model)".
    ///     A part that was not read has no line; a missing value is written "—".
    /// </summary>
    public static IReadOnlyList<string> NodeSpecLines(NodeHardwareSpecs specs)
    {
        ArgumentNullException.ThrowIfNull(specs);
        List<string> lines = [];
        if (specs.Cpu is { } cpu)
        {
            lines.Add(string.Format(C, Messages.Mcp_Node_Cpu, cpu.Model ?? Dash, cpu.Sockets, cpu.Cores / Math.Max(1, cpu.Sockets), cpu.Threads,
                cpu.NominalMhz is { } nominal ? string.Create(C, $"{nominal / 1000:0.###} GHz") : Dash,
                cpu.CurrentMhz is { } current ? string.Create(C, $"{current:0} MHz") : Dash));
        }

        if (specs.Ram is { } ram)
        {
            var gib = string.Create(C, $"{ram.TotalBytes / (double)(1L << 30):0.##}");
            lines.Add(ram.Type is { Length: > 0 } type
                ? string.Format(C, Messages.Mcp_Node_Ram, gib, ram.SpeedMtPerSecond is { } speed ? string.Create(C, $"{type} {speed} MT/s") : type,
                    ram.Modules is { } modules ? Words.N(modules, Messages.Mcp_Node_Module_One, Messages.Mcp_Node_Module_Many) : Dash)
                : string.Format(C, Messages.Mcp_Node_RamNoType, gib));
            if (ram.Slots is { Count: > 0 } slots)
                lines.Add(string.Format(C, Messages.Mcp_Node_Slots, string.Join(Messages.Words_Semicolon, slots.Select(SlotSpec))));
        }

        if (specs.Disks is { Count: > 0 } disks)
            lines.Add(string.Format(C, Messages.Mcp_Node_Disks, string.Join(Messages.Words_Semicolon, disks.Select(DiskSpec))));
        return lines;
    }

    private const string Dash = "—";

    /// <summary>A memory slot: "DIMM_A1 32 GB DDR4 2933 MT/s"; empty: "DIMM_B2 empty" (no serial number).</summary>
    private static string SlotSpec(NodeRamSlot slot) => slot.Populated
        ? string.Join(" ", new[] { slot.Locator, slot.SizeBytes is > 0 ? DisplayFormat.Bytes(slot.SizeBytes.Value) : null, slot.Type, slot.SpeedMtPerSecond is > 0 ? string.Create(C, $"{slot.SpeedMtPerSecond} MT/s") : null }
            .Where(p => !string.IsNullOrWhiteSpace(p)))
        : string.Format(C, Messages.Mcp_Node_SlotEmpty, slot.Locator);

    /// <summary>"nvme0n1 NVMe 1.7 TB (model)": size in binary units, like the node page and get_node_disks.</summary>
    private static string DiskSpec(NodeDiskSpecs disk)
    {
        var text = $"{disk.Name} {disk.Kind ?? Dash} {DisplayFormat.Bytes(disk.SizeBytes)}";
        return disk.Model is { Length: > 0 } model ? $"{text} ({model})" : text;
    }

    /// <summary>Known IP addresses of a VM, without the mask ("172.22.30.77/24" → "172.22.30.77").</summary>
    public static IReadOnlyList<string> IpsOf(IReadOnlyDictionary<(string DatacenterId, int VmId), IReadOnlyList<string>>? ips, GuestSummary guest) =>
        ips is not null && ips.TryGetValue((guest.DatacenterId, guest.VmId), out var found)
            ? NetworkAddress.Bares(found)
            : [];

    /// <summary>A VM on one line, with its known IP addresses (<paramref name="ips" />).</summary>
    public static string Guest(GuestSummary guest, IReadOnlyList<string>? ips = null)
    {
        var line = string.Format(C, Messages.Mcp_Guest_Line, guest.Name, guest.VmId, Type(guest), GuestFacts.StatusLabel(guest.Status), guest.DatacenterName, guest.Node,
            guest.CpuCores, DisplayFormat.Bytes(guest.MemTotal));
        if (ips is { Count: > 0 })
            line += string.Format(C, Messages.Mcp_Guest_Ip, string.Join(", ", ips));
        if (guest.OsLabel is { Length: > 0 } os)
            line += string.Format(C, Messages.Mcp_Guest_Os, OsSupportRules.Badge(guest.OsSupport) is { } badge ? $"{os} ({badge})" : os);
        if (guest.IsTemplate)
            line += Messages.Mcp_Guest_Template;
        if (guest.HasPendingConfig)
            line += string.Format(C, Messages.Mcp_Guest_Pending, Words.N(guest.PendingConfigChanges, Messages.PendingConfig_One, Messages.PendingConfig_Many));
        if (guest.Lock is { Length: > 0 } locked)
            line += string.Format(C, Messages.Mcp_Guest_Lock, locked);
        return line;
    }

    /// <summary>
    ///     Page of a VM: state, resources, network, scheduled backup that takes it (or why none), pending config, possible
    ///     actions. <paramref name="plan" /> null: scheduled backups unreadable for the person. <paramref name="facts" />: lines
    ///     added at the end of the page (<see cref="GuestSheetLines" />).
    /// </summary>
    public static string Sheet(GuestDetailDto detail, GuestPlan? plan, string? jobsError, GuestSheetFacts? facts = null)
    {
        ArgumentNullException.ThrowIfNull(detail);
        var g = detail.Summary;
        var text = new StringBuilder();
        // Real state: Proxmox says "running" for a paused QEMU VM (QMP state), like the badge of the page.
        text.AppendLine(string.Format(C, Messages.Mcp_Sheet_Head, g.Name, g.VmId, Type(g), GuestFacts.StatusLabel(GuestFacts.EffectiveStatus(g.Status, detail.QmpStatus) ?? g.Status), g.Node,
            detail.Datacenter.Name,
            detail.Datacenter.Protection == DatacenterProtection.Production ? Messages.Mcp_Protection_Production : Messages.Mcp_Protection_Test));
        var disks = string.Join(", ", detail.Disks.Where(d => !d.IsCdrom && !d.IsUnused).Select(d => $"{d.Key} {d.Storage} {d.Size}".TrimEnd()));
        text.AppendLine(string.Format(C, Messages.Mcp_Sheet_Resources, detail.Sockets, detail.Cores, Ram(detail), disks.Length == 0 ? "—" : disks));
        var nics = string.Join(", ", detail.Networks.Select(n =>
            $"{n.Key} {n.Bridge}{(n.VlanTag is { } tag ? $" vlan {tag}" : "")}{(n.Ip is { Length: > 0 } ip ? $" {ip}" : "")}"));
        var addresses = detail.IpAddresses.Count > 0 ? string.Join(", ", detail.IpAddresses) : "—";
        text.AppendLine(string.Format(C, Messages.Mcp_Sheet_Network, nics.Length == 0 ? "—" : nics, addresses));
        if (detail.HaManaged)
            text.AppendLine(string.Format(C, Messages.Mcp_Sheet_Ha, detail.HaState ?? "—"));
        if (g.Lock is { Length: > 0 } locked)
            text.AppendLine(string.Format(C, Messages.Mcp_Sheet_Lock, locked));
        // Restricted key: the backups of the datacenter are not readable, with no reason to give: no line rather than "unreadable: —".
        if (plan is not null || !string.IsNullOrEmpty(jobsError))
            text.AppendLine(Backup(plan, jobsError));
        text.AppendLine(Pending(detail.PendingConfig));
        text.Append(string.Format(C, Messages.Mcp_Sheet_Actions,
            detail.AllowedActions.Count == 0 ? "—" : string.Join(", ", detail.AllowedActions.Select(a => a.ToString().ToLowerInvariant()))));
        // Lines added afterwards (CPU, memory, disks, tags, HA, affinity): after all the others, which do not move (a script reads them).
        if (facts is not null)
        {
            foreach (var line in GuestSheetLines.Lines(facts, detail.Disks.Where(d => !d.IsCdrom && !d.IsUnused).Select(d => d.Key)))
                text.AppendLine().Append(line);
        }

        // System and end of support, on the last line: the earlier lines never change.
        if (g.OsLabel is { Length: > 0 } os)
            text.AppendLine().Append(string.Format(C, Messages.Mcp_Sheet_Os, OsSupportRules.Badge(g.OsSupport) is { } badge ? $"{os} ({badge})" : os));
        return text.ToString();
    }

    /// <summary>
    ///     Current RAM, and that of the reboot if it is pending ("4.0 GB (8.0 GB at reboot)"): the config read already carries the pending
    ///     value, the VM runs with the old one.
    /// </summary>
    private static string Ram(GuestDetailDto detail)
    {
        var changes = detail.PendingConfig?.Changes;
        var current = PendingConfigRules.CurrentMemoryMb(changes, detail.MemoryMb);
        return PendingConfigRules.PendingMemoryMb(changes) is { } pending && pending != current
            ? string.Format(C, Messages.Mcp_Sheet_RamPending, MiB(current), MiB(pending))
            : MiB(current);

        // The same formatter as list_guests ("1.0 GB"), no longer "1024 MiB" for the same VM.
        static string MiB(long megabytes) => DisplayFormat.Bytes(megabytes * 1024L * 1024L);
    }

    private static string Backup(GuestPlan? plan, string? jobsError)
    {
        if (plan is null)
            return string.Format(C, Messages.Mcp_Sheet_BackupUnreadable, jobsError ?? "—");
        if (plan.Covering.Count > 0)
            return string.Format(C, Messages.Mcp_Sheet_BackupCovered, string.Join(Words.Semicolon, plan.Covering.Select(Job)));
        var candidates = plan.Candidates.Count == 0 ? "—" : string.Join(", ", plan.Candidates.Select(j => j.Id));
        return string.Format(C, Messages.Mcp_Sheet_BackupNone, PlanStateLabel(plan.State), candidates);
    }

    /// <summary>Reason for a VM being out of backup, said as on the screen (never the enumeration name).</summary>
    private static string PlanStateLabel(GuestPlanState state) => state switch
    {
        GuestPlanState.Stopped => GuestFacts.StatusLabel(GuestStatuses.Stopped),
        GuestPlanState.Template => Localization.Text.T("modèle"),
        GuestPlanState.Pbs => Localization.Text.T("serveur PBS"),
        GuestPlanState.TestVm => Localization.Text.T("VM de test"),
        GuestPlanState.Excluded => Localization.Text.T("exclue"),
        _ => GuestFacts.StatusLabel(GuestStatuses.Running)
    };

    private static string Pending(PendingConfigDto? pending) =>
        pending is not { Changes.Count: > 0 } changes
            ? pending is { Readable: false } ? Messages.Mcp_Sheet_PendingUnreadable : Messages.Mcp_Sheet_PendingNone
            : string.Format(C, Messages.Mcp_Sheet_Pending,
                string.Join(", ", changes.Changes.Select(c => c.Delete ? $"{c.Key} (-)" : $"{c.Key}: {c.Value ?? "—"} → {c.Pending ?? "—"}")));

    /// <summary>
    ///     Points to look at from the Health page, in the order of the report (<see cref="HealthOverview.Order{T}" />, the one of the screen: the
    ///     report already gives them sorted, production first); those of one datacenter if it is specified.
    /// </summary>
    public static string Health(HealthReportDto report, string? datacenterName, int limit, Func<string, bool>? fixable = null)
    {
        ArgumentNullException.ThrowIfNull(report);
        // Reference of each point (block, check, object) for diagnose_health_point and fix_health_point.
        var targets = new Dictionary<(string, string, string), string>();
        var pbsTargets = report.Sections.Where(s => s.Kind == HealthSectionKind.Pbs).Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var section in report.Sections)
            foreach (var point in section.Findings.Where(p => p.Check is not null))
                targets.TryAdd((section.Name, point.Check!, point.Subject ?? ""), section.Id);
        var findings = report.Findings
            .Where(f => datacenterName is null || string.Equals(f.DatacenterName, datacenterName, StringComparison.OrdinalIgnoreCase))
            .ToList();
        var head = string.Format(C, Messages.Mcp_Health_Head, findings.Count, DisplayFormat.DateTimeMinutes(report.CheckedAt));
        // What was not checked (unreachable datacenter, permissions, added since): said first, without which "0 to look at" would pass for "all is well".
        bool Asked(string name) => datacenterName is null || string.Equals(name, datacenterName, StringComparison.OrdinalIgnoreCase);
        var skipped = datacenterName is null ? report.Skipped : [.. report.Sections.Where(s => Asked(s.Name)).SelectMany(s => s.Skipped)];
        if (skipped.Count > 0)
            head += Environment.NewLine + string.Format(C, Messages.Mcp_Health_Skipped, skipped.Count,
                string.Join(Words.Semicolon, skipped.Take(5)) + (skipped.Count > 5 ? Words.Semicolon + $"+{skipped.Count - 5}" : ""));
        if (report.NotChecked.Where(t => Asked(t.Name)).Select(t => t.Name).ToList() is { Count: > 0 } pending)
            head += Environment.NewLine + string.Format(C, Messages.Mcp_Health_NotChecked, string.Join(", ", pending));
        if (findings.Count == 0)
            return head;
        return head + Environment.NewLine + Lines(findings, f => string.Format(C, Messages.Mcp_Health_Line, ValueText(f.Severity), f.DatacenterName ?? "—", f.Title,
            f.Detail is { Length: > 0 } detail ? $" : {detail}" : "",
            f.Items.Count > 0 ? $" ({string.Join(", ", f.Items.Take(5).Select(i => i.Label))}{(f.Items.Count > 5 ? ", +" + (f.Items.Count - 5) : "")})" : "")
            + HealthRef(f, targets, fixable, pbsTargets), limit);
    }

    /// <summary>A task: its label as on the Tasks page (wilco action: its title, otherwise the type in plain words).</summary>
    public static string Task(TaskDto task)
    {
        var title = TaskDisplay.Title(task) is { Length: > 0 } shown ? shown : task.JobTitle ?? task.Type;
        // The title of a wilco action already carries the VM name ("Create t8-vm"): it is not repeated.
        var target = task.TargetName ?? task.TargetId ?? task.Node;
        var label = string.IsNullOrEmpty(target) || title.Contains(target, StringComparison.Ordinal) ? title : $"{title} {target}";
        return string.Format(C, Messages.Mcp_Task_Line, DisplayFormat.DateTimeMinutes(task.StartedAt), task.DatacenterName, label,
            task.IsFinished ? task.ExitStatus ?? task.State.ToString() : Messages.Mcp_Task_Running, task.UpidText ?? task.Upid,
            task.OperationNumber is { Length: > 0 } number ? string.Format(C, Messages.Mcp_Op_Number, number) : "");
    }

    /// <summary>
    ///     Vulnerabilities of a VM (page › Software), from the most severe to the least severe: software or package, version, vulnerabilities, the
    ///     worst one, the fixing version and the package to pass to update_guest_packages; the reason if the software is not read.
    /// </summary>
    public static string GuestVulnerabilities(GuestSoftwareDto read, int limit)
    {
        ArgumentNullException.ThrowIfNull(read);
        var at = DisplayFormat.DateTimeMinutes(read.ReadAt, "—");
        // Nothing read (reading failed, not read yet): the reason, never "no vulnerability", like the Software tab.
        if (read.Error is { Length: > 0 } error && (read.ReadAt is null || read.Software.Count + read.Packages.Count == 0))
            return error;
        var notes = (read.Error is { Length: > 0 } failed ? " " + string.Format(C, Messages.Mcp_GuestVuln_Failed, failed) : "")
                    + (VulnerabilityRules.PendingNote(read) is { } pending ? " " + pending : "");
        var findings = SoftwareSheetRules.Findings(read);
        if (findings.Count == 0)
            return string.Format(C, Messages.Mcp_GuestVuln_None, read.Name, read.VmId, at) + notes;
        var text = new StringBuilder(string.Format(C, Messages.Mcp_GuestVuln_Head, read.Name, read.VmId, findings.Count, at) + notes);
        text.AppendLine().Append(Lines(findings, f =>
        {
            var flaws = f.Count == 1 ? Messages.Mcp_Vuln_OneFlaw : string.Format(C, Messages.Mcp_Vuln_Flaws, f.Count);
            var worst = f.Vulnerabilities is [{ Id: { Length: > 0 } id }, ..] ? $" · {id}" : "";
            var fix = f.Fix is { Version: { Length: > 0 } version } found
                ? string.Format(C, Messages.Mcp_GuestVuln_Fix, version, found.Package ?? (found.Packages.Count > 0 ? string.Join(", ", found.Packages) : f.Name))
                : "";
            return $"[{ValueText(f.Severity)}] {f.Name} {f.Version} : {flaws}{worst}{fix}";
        }, limit));
        return text.ToString();
    }

    /// <summary>Log of a task: state and exit code, then its last lines ("last 12 lines of 340").</summary>
    public static string TaskLog(string upid, TaskLogDto log, int limit)
    {
        ArgumentNullException.ThrowIfNull(log);
        var state = log.State == TaskState.Running ? Messages.Mcp_Task_Running : log.ExitStatus ?? log.State.ToString();
        var shown = log.Lines.Skip(Math.Max(0, log.Lines.Count - limit)).ToList();
        var text = new StringBuilder(string.Format(C, Messages.Mcp_TaskLog_Head, upid, state, shown.Count, log.Lines.Count));
        foreach (var line in shown)
            text.AppendLine().Append(line);
        return text.ToString();
    }

    /// <summary>Result of wait_task: the log like get_task_log, then, if the task is still running at the end of the wait, how to call the tool again.</summary>
    public static string TaskWait(string upid, TaskLogDto log, int limit, bool finished, int waitedSeconds) =>
        finished ? TaskLog(upid, log, limit) : TaskLog(upid, log, limit) + Environment.NewLine + string.Format(C, Messages.Mcp_TaskWait_Still, waitedSeconds);

    /// <summary>
    ///     Pending updates of a VM (like the page): number and security share, or the read failure, reboot required with its
    ///     reason, possible action or what blocks it, then Windows Update and winget; nothing is run.
    /// </summary>
    public static string GuestUpdates(GuestPackagesStateDto state)
    {
        ArgumentNullException.ThrowIfNull(state);
        var lines = new List<string>
        {
            state.PendingFailed ? Messages.Mcp_GuestUpdates_PendingFailed
            : state.Pending is not { } pending ? Messages.Mcp_GuestUpdates_PendingNever
            : string.Format(C, Messages.Mcp_GuestUpdates_Pending, pending, state.PendingSecurity ?? 0, DisplayFormat.DateTimeMinutes(state.PendingAt, "—")),
            state.RebootRequired
                ? string.Format(C, Messages.Mcp_GuestUpdates_RebootYes, state.RebootReason is { Length: > 0 } reason ? string.Format(C, Messages.Mcp_GuestUpdates_RebootReason, reason) : "")
                : Messages.Mcp_GuestUpdates_RebootNo,
            state.Blocked is { Length: > 0 } blocked ? string.Format(C, Messages.Mcp_GuestUpdates_Blocked, blocked) : Messages.Mcp_GuestUpdates_Possible
        };
        if (state.Windows && state.Updates.Count > 0)
            lines.Add(string.Format(C, Messages.Mcp_GuestUpdates_Windows, state.Updates.Count));
        if (state.Winget == true && state.WingetApps.Count > 0)
            lines.Add(string.Format(C, Messages.Mcp_GuestUpdates_Winget, state.WingetApps.Count));
        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>Audit log of a VM, the most recent first: time, person, action, result (failures and refusals included) and detail.</summary>
    public static string GuestAudit(IReadOnlyCollection<AuditEntryDto> entries, int limit) =>
        Lines(entries, e => string.Format(C, Messages.Mcp_GuestAudit_Line, DisplayFormat.DateTimeMinutes(e.Timestamp), e.UserEmail, AuditDisplay.ActionLabel(e.Action),
            AuditOutcome(e), e.Details is { Length: > 0 } details ? " · " + details : ""), limit);

    /// <summary>Result of an audit entry, as on the Audit page: "succeeded" only for what went to its end without a warning.</summary>
    private static string AuditOutcome(AuditEntryDto entry) => AuditDisplay.Status(entry) switch
    {
        AuditEntryStatus.Ok => Messages.Mcp_GuestAudit_Ok,
        AuditEntryStatus.Error => Messages.Mcp_GuestAudit_Failed,
        var status => AuditDisplay.StatusLabel(status)
    };

    /// <summary>Backup report: figures, late VMs, and VMs in no scheduled backup of a datacenter read entirely.</summary>
    public static string Backups(BackupsReportDto report, string? datacenterId, IReadOnlyList<GuestSummary>? uncovered, int limit)
    {
        ArgumentNullException.ThrowIfNull(report);
        var text = new StringBuilder(string.Format(C, Messages.Mcp_Backups_Head, report.Guests, report.Protected, report.Late, report.Uncovered,
            report.RunsOk, report.RunsTotal));
        if (datacenterId is not null)
            text.Append(' ').Append(Messages.Mcp_Backups_AllDatacenters);
        var late = report.LateGuests.Where(g => datacenterId is null || g.DatacenterId == datacenterId).ToList();
        if (late.Count > 0)
        {
            text.AppendLine().Append(Lines(late, g => string.Format(C, Messages.Mcp_Backups_Late, g.Name, g.VmId, g.DatacenterName,
                DisplayFormat.DateTimeMinutes(g.LastBackup, "—"), g.Job ?? "—"), limit));
        }

        // To check: neither protected nor late (shared storage without a proven owner), counted and named apart.
        var toCheck = report.UncertainOwner.Where(g => datacenterId is null || g.DatacenterId == datacenterId).ToList();
        if (toCheck.Count > 0)
        {
            text.AppendLine().Append(string.Format(C, Messages.Mcp_Backups_ToCheck, toCheck.Count,
                string.Join(", ", toCheck.Take(limit).Select(g => $"{g.Name} ({g.VmId}) · {g.DatacenterName}"))));
        }

        if (uncovered is not null)
        {
            text.AppendLine().Append(string.Format(C, Messages.Mcp_Backups_Uncovered, uncovered.Count,
                uncovered.Count == 0 ? "—" : string.Join(", ", uncovered.Take(limit).Select(g => $"{g.Name} ({g.VmId})"))));
        }

        if (report.Unreadable.Count > 0)
            text.AppendLine().Append(string.Format(C, Messages.Mcp_Backups_Unreadable, string.Join(", ", report.Unreadable)));
        return text.ToString();
    }

    /// <summary>Vulnerabilities report: software at risk (the most severe first), VMs not read.</summary>
    public static string Vulnerabilities(VulnerabilityReportDto report, int limit)
    {
        ArgumentNullException.ThrowIfNull(report);
        var text = new StringBuilder(string.Format(C, Messages.Mcp_Vuln_Head, report.Read, report.Running,
            DisplayFormat.DateTimeMinutes(report.ReadAt, "—")));
        var risky = report.Software.Where(s => s.Risk != SoftwareRisk.None).OrderByDescending(s => s.Risk).ThenByDescending(s => s.Count).ToList();
        if (risky.Count > 0)
        {
            text.AppendLine().Append(Lines(risky, s => string.Format(C, Messages.Mcp_Vuln_Software, ValueText(s.Risk), s.Name, s.Version, VulnerabilityCounts(s),
                string.Join(", ", s.Guests.Take(5).Select(GuestRef)) + (s.Guests.Count > 5 ? $", +{s.Guests.Count - 5}" : ""),
                s.Worst is { } worst ? $" · {worst.Id}" : "", s.Advice is { Length: > 0 } advice ? $" · {advice}" : ""), limit));
        }

        if (report.Unread.Count > 0)
        {
            text.AppendLine().Append(string.Format(C, Messages.Mcp_Vuln_Unread, report.Unread.Count,
                string.Join(", ", report.Unread.Take(limit).Select(u => $"{GuestRef(u.Guest)} : {u.Reason}"))
                + (report.Unread.Count > limit ? $", +{report.Unread.Count - limit}" : "")));
        }

        return text.ToString();
    }

    /// <summary>"4 VM · 977 vulnerabilities": the affected VMs first (an end of support alone has no vulnerability: "2 VM").</summary>
    private static string VulnerabilityCounts(VulnerableSoftwareDto software)
    {
        var vms = software.Guests.Count == 1 ? Messages.Mcp_Vuln_OneVm : string.Format(C, Messages.Mcp_Vuln_Vms, software.Guests.Count);
        return software.Count switch
        {
            0 => vms,
            1 => $"{vms} · {Messages.Mcp_Vuln_OneFlaw}",
            _ => $"{vms} · {string.Format(C, Messages.Mcp_Vuln_Flaws, software.Count)}"
        };
    }

    /// <summary>VM named with its datacenter ("monitoring (Paris DC1, 105)"): two datacenters can have the same number.</summary>
    private static string GuestRef(GuestRefDto guest) =>
        // Node (negative internal number): "node" instead of the number.
        string.Format(C, Messages.Mcp_Vuln_GuestRef, guest.Name,
            string.Join(", ", new[] { guest.DatacenterName, HostSoftwareRules.IsNode(guest.VmId) ? Messages.Mcp_Vuln_Node : guest.VmId.ToString(C) }
                .Where(p => !string.IsNullOrEmpty(p))));

    public static string Snapshot(SnapshotDto snapshot) =>
        string.Format(C, Messages.Mcp_Snapshot_Line, snapshot.Name, DisplayFormat.DateTimeMinutes(snapshot.Created, "—"),
            snapshot.IncludesRam ? Messages.Mcp_Snapshot_Ram : "", snapshot.Description is { Length: > 0 } d ? $" · {d.Trim()}" : "");

    public static string GuestBackups(GuestBackupsDto backups, int limit)
    {
        ArgumentNullException.ThrowIfNull(backups);
        var head = string.Format(C, Messages.Mcp_GuestBackups_Head, string.Join(", ", backups.Storages.Select(s => s.Storage)),
            backups.DefaultStorage ?? "—", backups.DefaultMode.ToString().ToLowerInvariant());
        return head + Environment.NewLine + Lines(backups.Backups.OrderByDescending(b => b.Created).ToList(), b => string.Format(C,
            Messages.Mcp_GuestBackups_Line, b.VolId, DisplayFormat.DateTimeMinutes(b.Created), DisplayFormat.Bytes(b.Size),
            b.Protected ? Messages.Mcp_GuestBackups_Protected : ""), limit);
    }

    /// <summary>Dynamic RAM of a VM for get_guest_balloon: as text: state spelled out, sizes in MB/GB, one fact per label.</summary>
    public static string BalloonText(GuestBalloonDto balloon)
    {
        ArgumentNullException.ThrowIfNull(balloon);
        const long Mb = 1024 * 1024;
        return LectFacts(
            LectFact(Messages.Mcp_Balloon_State, ValueLabel(typeof(BalloonState), balloon.State.ToString()) ?? Humanized(balloon.State.ToString())),
            LectFact(Messages.Mcp_Balloon_Memory, DisplayFormat.Bytes(balloon.MemoryMb * Mb)),
            LectFact(Messages.Mcp_Balloon_Minimum, balloon.MinimumMb is { } minimum ? DisplayFormat.Bytes(minimum * Mb) : null),
            LectFact(Messages.Mcp_Balloon_Proposed, DisplayFormat.Bytes(balloon.ProposedMb * Mb)),
            LectFact(Messages.Mcp_Balloon_Reclaimable, DisplayFormat.Bytes(balloon.ReclaimableBytes)),
            LectFact(Messages.Mcp_Balloon_Actual, balloon.ActualMb is { } actual ? DisplayFormat.Bytes(actual * Mb) : null),
            LectFact(Messages.Mcp_Balloon_ReadDelay, balloon.ReadDelaySeconds.ToString(C) + " s"));
    }

    public static string Job(BackupJobDto job) =>
        string.Format(C, Messages.Mcp_Job_Line, job.Id, job.Comment is { Length: > 0 } comment ? $" « {comment} »" : "",
            job.Enabled ? Messages.Mcp_Job_Enabled : Messages.Mcp_Job_Disabled, job.Schedule ?? "—", job.Storage ?? "—", job.Selection switch
            {
                BackupSelection.All => job.Excluded.Count > 0 ? string.Format(C, Messages.Mcp_Job_AllExcept, string.Join(", ", job.Excluded)) : Messages.Mcp_Job_All,
                BackupSelection.Pool => string.Format(C, Messages.Mcp_Job_Pool, job.Pool ?? "—"),
                _ => string.Join(", ", job.VmIds)
            });

    /// <summary>Choices of a new VM: VNets (last number suggested), bridges, nodes, storages, ready templates, ISO, bounds.</summary>
    public static string NewVmOptions(NewVmOptionsDto options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var d = options.Defaults;
        var text = new StringBuilder();
        text.AppendLine(string.Format(C, Messages.Mcp_NewVm_Vnets, Join(options.Vnets.Select(v =>
            $"{v.Name} ({v.Prefix}.x/{v.PrefixLength}{(v.SuggestedOctet is { } octet ? string.Format(C, Messages.Mcp_NewVm_Octet, octet) : "")}{(v.SuggestedVmId is { } id ? $", vmId {id}" : "")})"))));
        text.AppendLine(string.Format(C, Messages.Mcp_NewVm_Bridges, Join(options.Bridges.Select(b => $"{b.Name}@{b.Node}"))));
        text.AppendLine(string.Format(C, Messages.Mcp_NewVm_Nodes, Join(options.Nodes.Select(n =>
            $"{n.Name}{(n.Online ? "" : Messages.Mcp_NewVm_NodeOffline)}{(n.Maintenance is { Length: > 0 } m ? $" ({m})" : "")}{(n.Recommended ? " *" : "")}"))));
        text.AppendLine(string.Format(C, Messages.Mcp_NewVm_Storages, Join(options.Storages.Select(s =>
            $"{s.Storage}@{s.Node} ({DisplayFormat.Bytes(Math.Max(0, s.Total - s.Used))})"))));
        text.AppendLine(string.Format(C, Messages.Mcp_NewVm_Templates, Join(options.Templates.Where(t => t.Ready && !t.Superseded).Select(t =>
            $"{t.VmId} {t.Name}{(t.Windows ? " (Windows)" : "")}"))));
        text.AppendLine(string.Format(C, Messages.Mcp_NewVm_Isos, Join(Isos(options))));
        if (options.ContainerTemplates.Count + options.Appliances.Count > 0)
        {
            text.AppendLine(string.Format(C, Messages.Mcp_NewVm_CtStorages, Join(options.ContainerStorages.Select(s => $"{s.Storage}@{s.Node} ({DisplayFormat.Bytes(Math.Max(0, s.Total - s.Used))})"))));
            text.AppendLine(string.Format(C, Messages.Mcp_NewVm_CtTemplates, Join(options.ContainerTemplates.Select(t => $"{t.VolId}@{t.Node}"))));
            text.AppendLine(string.Format(C, Messages.Mcp_NewVm_CtAppliances, Join(options.Appliances.Select(a => $"{a.Template} ({a.Headline})")),
                Join(options.TemplateStorages.Select(s => $"{s.Storage}@{s.Node}"))));
        }

        text.Append(string.Format(C, Messages.Mcp_NewVm_Limits, d.CoresMin, d.CoresMax, d.MemoryGbMin, d.MemoryGbMax, d.DiskGbMin, d.DiskGbMax,
            d.Cores, d.MemoryGb, d.DiskGb));
        return text.ToString();
    }

    /// <summary>
    ///     ISOs of the choices of a new VM, once each (a local storage lists it on every node), the most recent first, with their
    ///     nodes when they are not on all of them (create_vm looks for it on the chosen node).
    /// </summary>
    private static IEnumerable<string> Isos(NewVmOptionsDto options)
    {
        var nodes = options.Nodes.Count;
        return options.Isos
            .GroupBy(i => i.VolId, StringComparer.Ordinal)
            .OrderByDescending(g => g.Max(i => i.CTime))
            .Take(MaxIsos)
            .Select(g =>
            {
                var on = g.Select(i => i.Node).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
                return nodes > 0 && on.Count >= nodes ? g.Key : $"{g.Key} ({string.Join(", ", on)})";
            });
    }

    /// <summary>Action started: what it does, the Proxmox task to follow, the number of the operation, or what it is waiting for.</summary>
    public static string Operation(string what, OperationResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.Job is { } job)
            return Job(what, job) + (result.Waiting is { Length: > 0 } waiting ? " " + waiting : "");
        var text = string.Format(C, Messages.Mcp_Op_Started, what);
        if ((result.Upid ?? result.Task?.Upid) is { Length: > 0 } upid)
            text += string.Format(C, Messages.Mcp_Op_Task, upid);
        if ((result.OperationNumber ?? result.Task?.OperationNumber) is { Length: > 0 } number)
            text += string.Format(C, Messages.Mcp_Op_Number, number);
        // What the screen shows as a toast (reservation, otherwise success returned by the API): never lost for the MCP caller.
        if ((result.Warning ?? result.Done) is { Length: > 0 } said)
            text += " " + said;
        return text;
    }

    /// <summary>Job started: what it does, its steps, its number; it is followed in the tasks.</summary>
    public static string Job(string what, JobDto job)
    {
        ArgumentNullException.ThrowIfNull(job);
        // Job made of subtasks (deletion, move): its steps come in turn, its subtasks are known from the start.
        var text = string.Format(C, Messages.Mcp_Op_Job, what, job.Title, job.Steps.Count > 0 ? job.Steps.Count : job.Phases.Count);
        if (job.OperationNumber is { Length: > 0 } number)
            text += string.Format(C, Messages.Mcp_Op_Number, number);
        return text;
    }

    /// <summary>
    ///     Nothing is done: arming is requested (or already pending) for each production datacenter; the link to have the person click,
    ///     the deadline of the request, then call the tool again.
    /// </summary>
    public static string ArmingNeeded(IReadOnlyList<(TokenArmingRequestDto Request, string Link)> requests, TimeSpan offset)
    {
        ArgumentNullException.ThrowIfNull(requests);
        var text = new StringBuilder(Messages.Mcp_Arming_Head);
        foreach (var (request, link) in requests)
        {
            text.AppendLine().Append(string.Format(C, Messages.Mcp_Arming_Line, request.TargetName ?? request.DatacenterName, request.Summary, link, request.Id,
                request.ExpiresAt.ToOffset(offset).ToString("t", C), request.Minutes));
        }

        return text.ToString();
    }

    /// <summary>Is the name copied by the person that of the VM, or its number? Same rule as on the screen (<see cref="ConfirmNameRules" />).</summary>
    public static bool Confirms(string guestName, int vmId, string? typed) => ConfirmNameRules.MatchesGuest(typed, guestName, vmId);

    private static string Type(GuestSummary guest) => GuestKindLabel.Of(guest.Type);

    private static string Percent(double ratio) => DisplayFormat.WholePercent(ratio);

    private static string Join(IEnumerable<string> items) => string.Join(", ", items) is { Length: > 0 } joined ? joined : "—";
}
