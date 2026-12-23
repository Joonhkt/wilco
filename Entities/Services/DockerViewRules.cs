using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>Container of a Docker host, with its stack (null when in no stack): a row of the Docker page.</summary>
public sealed record DockerRow(DockerHostDto Host, DockerContainerDto Container, DockerStackDto? Stack);

/// <summary>Group of the Docker page ("By host", "By stack"): key (folded state), title, host, stack, rows in the order received.</summary>
public sealed record DockerRowGroup(string Key, string Label, DockerHostDto Host, DockerStackDto? Stack, IReadOnlyList<DockerRow> Items)
{
    /// <summary>"By host" view with stacks: host title, and true for the first group of the host (which carries its row).</summary>
    public string? HostLabel { get; init; }

    public bool FirstOfHost { get; init; }

    public int Running => Items.Count(r => r.Container.IsRunning);
}

/// <summary>
///     Pure core of the Docker page: "By host" and "By stack" views, bulk actions allowed according to the state of the ticked containers, figures
///     of the CPU, RAM and Ports columns. Tested.
/// </summary>
public static class DockerViewRules
{
    /// <summary>Views of the page (?view= parameter and browser preference); absent: containers only.</summary>
    public const string ByStack = "stacks";

    public const string ByHost = "hotes";

    /// <summary>
    ///     True if the table must go back to its original sort when switching to <paramref name="view" />: in Stacks view the Image column no longer
    ///     has a sort, and its stale key (date or name A→Z, rank 0 included) would still sort the rows with no header to cancel it.
    ///     <paramref name="imageSortMode" />: rank of the current Image sort, -1 if it is not the one sorting.
    /// </summary>
    public static bool ResetsSortOnView(string view, int imageSortMode) => view == ByStack && imageSortMode >= 0;

    /// <summary>Key separator: absent from a datacenter identifier as from a stack name.</summary>
    private const char Separator = '\u001F';

    /// <summary>Key of a host: datacenter and VM (a VMID repeats from one datacenter to another).</summary>
    public static string HostKey(DockerHostDto host)
    {
        ArgumentNullException.ThrowIfNull(host);
        return $"{host.DatacenterId}{Separator}{host.VmId.ToString(CultureInfo.InvariantCulture)}";
    }

    /// <summary>
    ///     On-screen name of a host: that of its VM; two hosts with the same name (All tab) are told apart by their
    ///     datacenter ("ldap-test (Lyon Lab)"), or by the VMID if they are in the same one.
    /// </summary>
    public static string HostLabel(DockerHostDto host, IEnumerable<DockerHostDto> hosts)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(hosts);
        var key = HostKey(host);
        var twins = hosts.Where(h => HostKey(h) != key && string.Equals(h.VmName, host.VmName, StringComparison.OrdinalIgnoreCase)).ToList();
        return twins.Count == 0 ? host.VmName
            : twins.Any(t => t.DatacenterId == host.DatacenterId) ? $"{host.VmName} ({host.VmId.ToString(CultureInfo.InvariantCulture)})"
            : $"{host.VmName} ({host.DatacenterName})";
    }

    /// <summary>
    ///     End of a job that changes a Docker host, launched for it (its origin is the host page): an action, or a new stack (it
    ///     did not appear: the page read the host again at launch, before "up -d", never at the end).
    /// </summary>
    public static bool RereadsHost(JobDto job, string hostUrl)
    {
        ArgumentNullException.ThrowIfNull(job);
        // "Roll back to the previous version" and "Clean up" too: without a new reading, the stack kept its state from before the
        // rollback and its buttons (Roll back still offered, previous images already forgotten by the API) no longer worked.
        return job.IsFinished && job.Tool is ToolIds.Docker or ToolIds.NewStack or ToolIds.ComposeApply or ToolIds.StackCopy or ToolIds.DockerRevert or ToolIds.DockerClean
            && job.Origin == hostUrl;
    }

    /// <summary>
    ///     A host reading response is stale if a more recent reading of the same host has started since (new stack: the reading of the
    ///     launch, slow, must not overwrite that of the end of the job).
    /// </summary>
    public static bool IsStaleRead(int started, int latest) => started != latest;

    /// <summary>Key of a ticked container: its host and its name.</summary>
    public static string RowKey(DockerRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return $"{HostKey(row.Host)}{Separator}{row.Container.Name}";
    }

    /// <summary>One group per host, in the order of the hosts received (datacenter then name); containers keep the sort order.</summary>
    public static IReadOnlyList<DockerRowGroup> GroupByHost(IEnumerable<DockerRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var list = rows.ToList();
        var hosts = list.Select(r => r.Host).DistinctBy(HostKey).ToList();
        return [.. list.GroupBy(r => HostKey(r.Host), StringComparer.Ordinal)
            .Select(g => new DockerRowGroup(g.Key, HostLabel(g.First().Host, hosts), g.First().Host, null, [.. g]))];
    }

    /// <summary>
    ///     "By host" with stacks: one group per (host, stack), hosts in the order of <see cref="GroupByHost" />, stacks by name
    ///     (empty stacks of the host included), containers without a stack last; the first group of each host carries its row.
    /// </summary>
    public static IReadOnlyList<DockerRowGroup> GroupByHostAndStack(IEnumerable<DockerRow> rows, IEnumerable<(DockerHostDto Host, DockerStackDto Stack)> empty,
        bool followOrder = false)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(empty);
        var list = rows.ToList();
        var emptyList = empty.ToList();
        // Hosts with containers, then those that only have a found empty stack (like the view by stack).
        var hosts = list.Select(r => r.Host).Concat(emptyList.Select(e => e.Host)).DistinctBy(HostKey).ToList();
        var result = new List<DockerRowGroup>();
        foreach (var byHost in hosts.Select(h => (Key: HostKey(h), Host: h, Rows: list.Where(r => HostKey(r.Host) == HostKey(h)).ToList())))
        {
            var host = byHost.Host;
            var hostLabel = HostLabel(host, hosts);
            var stacks = byHost.Rows.GroupBy(r => r.Container.Stack ?? "", StringComparer.Ordinal)
                .Select(g => (Name: g.Key, Stack: g.First().Stack, Items: (IReadOnlyList<DockerRow>)[.. g]))
                .ToList();
            var shown = stacks.Select(g => g.Name).ToHashSet(StringComparer.Ordinal);
            stacks.AddRange(emptyList.Where(e => HostKey(e.Host) == byHost.Key && shown.Add(e.Stack.Name))
                .Select(e => (e.Stack.Name, (DockerStackDto?)e.Stack, (IReadOnlyList<DockerRow>)[])));
            var first = true;
            foreach (var g in followOrder
                         ? stacks.OrderBy(g => g.Items.Count == 0 ? 1 : 0).ThenBy(g => g.Items.Count == 0 ? 0 : g.Items.Min(r => list.IndexOf(r))).ThenBy(g => g.Name, StringComparer.CurrentCulture)
                         : stacks.OrderBy(g => g.Name.Length == 0 ? 1 : 0).ThenBy(g => g.Name, StringComparer.CurrentCulture))
            {
                result.Add(new DockerRowGroup($"{byHost.Key}{Separator}{g.Name}", g.Name.Length == 0 ? Messages.Docker_NoStack : g.Name, host, g.Stack, g.Items)
                {
                    HostLabel = hostLabel,
                    FirstOfHost = first
                });
                first = false;
            }
        }

        return result;
    }

    /// <summary>
    ///     Folds or unfolds a group. With stacks by host, the host row (<see cref="DockerRowGroup.FirstOfHost" />) carries all the stacks of that
    ///     host; the row of a stack only touches it. Updates <paramref name="collapsed" />.
    /// </summary>
    public static void ToggleGroup(IEnumerable<DockerRowGroup> groups, string key, ISet<string> collapsed)
    {
        ArgumentNullException.ThrowIfNull(groups);
        ArgumentNullException.ThrowIfNull(collapsed);
        var all = groups.ToList();
        var keys = all.FirstOrDefault(g => g.Key == key) is { FirstOfHost: true } hostLine
            ? all.Where(g => HostKey(g.Host) == HostKey(hostLine.Host)).Select(g => g.Key).ToList()
            : [key];
        // The host row follows the state of ALL its stacks: we fold as long as one is unfolded, we unfold when all are folded.
        var fold = keys.Any(k => !collapsed.Contains(k));
        foreach (var k in keys)
        {
            if (fold)
                collapsed.Add(k);
            else
                collapsed.Remove(k);
        }
    }

    /// <summary>
    ///     One group per stack of a host (two stacks with the same name on two VMs stay distinct), by stack name, "No stack" last;
    ///     title "stack · VM" when the containers come from several hosts.
    /// </summary>
    public static IReadOnlyList<DockerRowGroup> GroupByStack(IEnumerable<DockerRow> rows) => GroupByStack(rows, [], false);

    /// <summary>
    ///     Like <see cref="GroupByStack(IEnumerable{DockerRow})" />, with the stacks without container (never started, "down") as empty groups,
    ///     ordered by name with the others (the list counts as many stacks as the host page).
    /// </summary>
    public static IReadOnlyList<DockerRowGroup> GroupByStack(IEnumerable<DockerRow> rows, IEnumerable<(DockerHostDto Host, DockerStackDto Stack)> empty,
        bool followOrder = false)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(empty);
        rows = rows.ToList();
        var ordered = rows.ToList();
        var filled = rows.GroupBy(r => (Host: HostKey(r.Host), Stack: r.Container.Stack ?? ""))
            .Select(g => new StackGroup(g.Key.Host, g.Key.Stack, g.First().Host, g.First().Stack, [.. g]))
            .ToList();
        var shown = filled.Select(g => (g.HostKey, g.Name)).ToHashSet();
        var all = filled.Concat(empty.Where(e => !shown.Contains((HostKey(e.Host), e.Stack.Name)))
                .Select(e => new StackGroup(HostKey(e.Host), e.Stack.Name, e.Host, e.Stack, [])))
            .ToList();
        var shownHosts = all.Select(g => g.Host).DistinctBy(HostKey).ToList();
        var hosts = shownHosts.Count;
        // Sort of the containers by a column that does not follow the name (Image: oldest first): the stacks follow this sort, by their
        // first row; without it they stay by name and the click changes nothing as long as they are folded.
        return [.. all.OrderBy(g => followOrder ? g.Items.Count == 0 ? 1 : 0 : g.Name.Length == 0 ? 1 : 0)
            .ThenBy(g => followOrder && g.Items.Count > 0 ? g.Items.Min(r => ordered.IndexOf(r)) : 0)
            .ThenBy(g => g.Name, StringComparer.CurrentCulture)
            .ThenBy(g => g.Host.VmName, StringComparer.CurrentCulture)
            .Select(g =>
            {
                var name = g.Name.Length == 0 ? Messages.Docker_NoStack : g.Name;
                return new DockerRowGroup($"{g.HostKey}{Separator}{g.Name}", hosts > 1 ? $"{name} · {HostLabel(g.Host, shownHosts)}" : name, g.Host, g.Stack, g.Items);
            })];
    }

    private sealed record StackGroup(string HostKey, string Name, DockerHostDto Host, DockerStackDto? Stack, IReadOnlyList<DockerRow> Items);

    /// <summary>Stacks read from a host without any container: empty groups of the "Stacks" view.</summary>
    public static IEnumerable<(DockerHostDto Host, DockerStackDto Stack)> EmptyStacks(DockerHostDto host, DockerHostReadDto read)
    {
        ArgumentNullException.ThrowIfNull(read);
        return read.Stacks.Where(s => read.Containers.All(c => c.Stack != s.Name)).Select(s => (host, s));
    }

    /// <summary>Bulk action button enabled: at least one ticked container lends itself to it ("Start" greyed if all are running).</summary>
    public static bool IsAllowed(DockerAction action, IEnumerable<DockerRow> rows) => Runnable(action, rows).Count > 0;

    /// <summary>Ticked containers the action targets: those that lend themselves to it in their state (<see cref="DockerRules.IsAllowed(DockerContainerDto, DockerAction, DockerStackDto?)" />).</summary>
    public static IReadOnlyList<DockerRow> Runnable(DockerAction action, IEnumerable<DockerRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        return [.. rows.Where(r => DockerRules.IsAllowed(r.Container, action, r.Stack))];
    }

    /// <summary>"2 of them hidden" under the number of the bulk bar: ticked containers that the search or a filter hides; null otherwise.</summary>
    public static string? HiddenNote(int hidden) => hidden switch
    {
        <= 0 => null,
        1 => Messages.Docker_Bulk_HiddenOne,
        _ => string.Format(CultureInfo.CurrentCulture, Messages.Docker_Bulk_HiddenMany, hidden)
    };

    /// <summary>Line of the confirmation: how many targeted containers are hidden, and which ones; null if there are none.</summary>
    public static string? HiddenTargets(IReadOnlyList<string> names)
    {
        ArgumentNullException.ThrowIfNull(names);
        return names.Count == 0 ? null : string.Format(CultureInfo.CurrentCulture, Messages.Docker_Bulk_HiddenTargets, names.Count, ObjectList.Block(InventoryBulkRules.Names(names)));
    }

    /// <summary>Stacks of a VM to connect: all by name up to three ("outils, web"), beyond that their number ("4 stacks"); empty without a stack.</summary>
    public static string CandidateStacks(IReadOnlyList<string> projects)
    {
        ArgumentNullException.ThrowIfNull(projects);
        return projects.Count > 3
            ? string.Format(CultureInfo.CurrentCulture, Messages.Docker_Stacks_Count, projects.Count)
            : string.Join(", ", projects);
    }

    /// <summary>
    ///     "Deposit the key" after a QEMU agent reading: "Manual" by default without an agent; with an agent, the mode chosen by the person
    ///     (even during the reading) stays, otherwise "Automatic".
    /// </summary>
    public static bool ManualDeposit(bool agentReady, bool chosen, bool manual) => !agentReady || (chosen && manual);

    /// <summary>Short fingerprint of a host key ("SHA256:9f2c…a41e"), whole if already short.</summary>
    public static string ShortFingerprint(string fingerprint)
    {
        ArgumentNullException.ThrowIfNull(fingerprint);
        const string Prefix = "SHA256:";
        var body = fingerprint.StartsWith(Prefix, StringComparison.Ordinal) ? fingerprint[Prefix.Length..] : fingerprint;
        return body.Length <= 12 ? fingerprint : $"{Prefix}{body[..4]}…{body[^4..]}";
    }

    /// <summary>CPU of a container (docker stats, % of a core): "0,1 %", "104 %"; not read (stopped): "—".</summary>
    public static string Cpu(double? percent) => percent is { } value
        ? string.Create(CultureInfo.CurrentCulture, $"{(value >= 10 ? Math.Round(value) : Math.Round(value, 1)):0.#}{DisplayFormat.PercentSign}")
        : "—";

    /// <summary>RAM of a container: "12 Mo", "1,2 Go" (in English "12 MB", never "12.0 MB"); not read (stopped): "—".</summary>
    public static string Memory(long? bytes) => bytes is > 0
        ? DisplayFormat.Bytes(bytes.Value).Replace($"{CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator}0 ", " ", StringComparison.Ordinal)
        : "—";

    /// <summary>
    ///     Address of the web interface of a port published in TCP on the VM ("https://198.51.100.20:8443/"), according to the protocol observed by the API
    ///     (<see cref="DockerPortDto.Web" />); null for an internal port, UDP or without a web interface.
    /// </summary>
    public static string? PortUrl(string address, DockerPortDto port)
    {
        ArgumentNullException.ThrowIfNull(port);
        if (string.IsNullOrWhiteSpace(address) || port.HostPort is not { } hostPort || port.Protocol != "tcp" || port.Web is not ("http" or "https"))
            return null;
        var host = NetworkAddress.UrlHost(address);
        return $"{port.Web}://{host}:{hostPort.ToString(CultureInfo.InvariantCulture)}/";
    }

    /// <summary>Ports published on the VM (a host port), those with a web interface first, then by number.</summary>
    public static IReadOnlyList<DockerPortDto> Published(IEnumerable<DockerPortDto> ports) =>
        [.. ports.Where(p => p.HostPort is not null).OrderBy(p => p.Web is null ? 1 : 0).ThenBy(p => p.HostPort)];

    /// <summary>
    ///     Demo (simulated Docker, no real port to try): web interface assumed from the container port (80, 8080… as http; 443, 8443
    ///     as https); null otherwise.
    /// </summary>
    public static string? SimulatedWeb(DockerPortDto port)
    {
        ArgumentNullException.ThrowIfNull(port);
        return port.Protocol != "tcp" || port.HostPort is null ? null
            : port.ContainerPort is 443 or 8443 ? "https"
            : port.ContainerPort is 80 or 3000 or 5000 or 8000 or 8080 or 8081 or 8096 or 9000 or 9090 ? "http"
            : null;
    }
    /// <summary>Actions of the right-click menu of a container, like those of its row (command run by the page).</summary>
    public const string MenuLogs = "logs", MenuTerminal = "terminal", MenuStart = "start", MenuStop = "stop", MenuRestart = "restart", MenuUpdate = "update",
        MenuRemove = "remove";

    /// <summary>
    ///     Right-click menu of a container: logs and terminal, then start, stop, restart (colors of the
    ///     actions), update, open its stack, delete; a missing feature hides the action, an unsuitable state greys it out.
    /// </summary>
    public static ContextMenu ContainerMenu(DockerContainerDto container, DockerStackDto? stack, string? stackHref, bool canConsole, bool canPower,
        bool canConfigure, bool canTerminal = true)
    {
        ArgumentNullException.ThrowIfNull(container);
        var items = new List<ContextMenuItem>();
        if (canConsole)
        {
            items.Add(new ContextMenuItem(ContextMenuKind.Command, Messages.Docker_Menu_Logs, "bi-file-text", Command: MenuLogs));
            // Terminal (docker exec, root in the container): "VM command" in addition.
            if (canTerminal)
                items.Add(new ContextMenuItem(ContextMenuKind.Command, Messages.Docker_Menu_Terminal, "bi-terminal", Disabled: container.IsRunning ? null : Messages.Docker_Menu_Stopped,
                Command: MenuTerminal));
        }

        if (canPower)
        {
            if (items.Count > 0)
                items.Add(ContextMenuItem.Separator);
            foreach (var (action, command, icon) in new[]
                     {
                         (DockerAction.Start, MenuStart, "bi-play-fill"), (DockerAction.Stop, MenuStop, "bi-power"), (DockerAction.Restart, MenuRestart, "bi-arrow-clockwise")
                     })
            {
                items.Add(new ContextMenuItem(ContextMenuKind.Command, DockerRules.ActionLabel(action), icon,
                    Disabled: DockerRules.IsAllowed(container, action, stack) ? null : DockerRules.Refusal(container, action, stack), Command: command,
                    Tone: ActionTones.Of(action)));
            }
        }

        if (canConfigure)
        {
            if (items.Count > 0)
                items.Add(ContextMenuItem.Separator);
            items.Add(new ContextMenuItem(ContextMenuKind.Command, DockerRules.ActionLabel(DockerAction.Update), "bi-cloud-download",
                Disabled: DockerRules.IsAllowed(container, DockerAction.Update, stack) ? null : DockerRules.Refusal(container, DockerAction.Update, stack), Command: MenuUpdate,
                Tone: ActionTones.Of(DockerAction.Update)));
        }

        if (stackHref is not null && container.Stack is { } stackName)
            items.Add(new ContextMenuItem(ContextMenuKind.Link, string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Docker_Menu_OpenStack, stackName), "bi-layers", Href: stackHref));
        if (canConfigure)
        {
            items.Add(ContextMenuItem.Separator);
            items.Add(new ContextMenuItem(ContextMenuKind.Command, Messages.Docker_Menu_Remove, "bi-trash",
                Disabled: DockerRules.IsAllowed(container, DockerAction.Remove, stack) ? null : DockerRules.Refusal(container, DockerAction.Remove, stack), Command: MenuRemove,
                Tone: ActionTones.Of(DockerAction.Remove)));
        }

        return new ContextMenu(container.Name, "bi-box-seam", items);
    }

    /// <summary>Group of a real stack (even empty): the others are the "containers only", always visible.</summary>
    public static bool IsPile(DockerRowGroup group)
    {
        ArgumentNullException.ThrowIfNull(group);
        return group.Stack is not null || group.Items.Any(r => r.Container.Stack is not null);
    }

    /// <summary>
    ///     Unfolded stack: containers only always; a failed stack by default (unless the person folded it during the
    ///     session, <paramref name="foldedFailed" />); a search unfolds the stack found; otherwise the remembered choice (<paramref name="opened" />,
    ///     folded by default). A "partial" stack (voluntary stop) stays folded.
    /// </summary>
    public static bool IsOpen(DockerRowGroup group, ISet<string> opened, ISet<string> foldedFailed, bool searching, bool failed)
    {
        ArgumentNullException.ThrowIfNull(group);
        ArgumentNullException.ThrowIfNull(opened);
        ArgumentNullException.ThrowIfNull(foldedFailed);
        return !IsPile(group) || searching || (failed ? !foldedFailed.Contains(group.Key) : opened.Contains(group.Key));
    }

    /// <summary>Click on a stack: changes the remembered choice, except for a failed stack opened by default, which does not touch the remembered choice.</summary>
    public static void ToggleStack(DockerRowGroup group, ISet<string> opened, ISet<string> foldedFailed, bool searching, bool failed)
    {
        ArgumentNullException.ThrowIfNull(group);
        ArgumentNullException.ThrowIfNull(opened);
        ArgumentNullException.ThrowIfNull(foldedFailed);
        if (!IsPile(group))
            return;
        var open = IsOpen(group, opened, foldedFailed, searching, failed);
        if (failed)
        {
            if (open)
                foldedFailed.Add(group.Key);
            else
                foldedFailed.Remove(group.Key);
        }
        else if (!opened.Remove(group.Key))
            opened.Add(group.Key);
    }

    /// <summary>"Expand all" / "Collapse all": changes the remembered choice of all stacks and returns the failed stacks to their default state.</summary>
    public static void SetAllOpen(IEnumerable<DockerRowGroup> groups, bool open, ISet<string> opened, ISet<string> foldedFailed)
    {
        ArgumentNullException.ThrowIfNull(groups);
        ArgumentNullException.ThrowIfNull(opened);
        ArgumentNullException.ThrowIfNull(foldedFailed);
        foreach (var key in groups.Where(IsPile).Select(g => g.Key))
        {
            if (open)
                opened.Add(key);
            else
                opened.Remove(key);
        }
        foldedFailed.Clear();
    }

    /// <summary>
    ///     Total of a stack as a % of its host (0 to 1): RAM = bytes of the containers / RAM of the VM; CPU = summed % of a core / (100 × vCPU).
    ///     Host not read (unknown RAM or vCPU): 0.
    /// </summary>
    public static (double Cpu, double Memory) StackLoad(DockerHostDto host, IEnumerable<DockerContainerDto> containers)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(containers);
        var list = containers.ToList();
        var cpu = host.CpuCores is > 0 ? Math.Clamp(list.Sum(c => c.CpuPercent ?? 0) / (100.0 * host.CpuCores.Value), 0, 1) : 0;
        var memory = host.MemTotal > 0 ? Math.Clamp(list.Sum(c => c.MemoryBytes ?? 0) / (double)host.MemTotal, 0, 1) : 0;
        return (cpu, memory);
    }

    /// <summary>
    ///     State badge of a stack: "running" or "3 / 3 running" (everything runs), "1 / 2 running" (partly),
    ///     "stopped"; and its shade (ok, partial, off).
    /// </summary>
    public static (string Text, string Tone) StackState(int running, int total) => StackState(running, total, 0);

    /// <summary>
    ///     Badge of a stack from its containers, the worst state wins: "failed" or "1 / 3 failed" (error shade) as soon as a
    ///     container is failed (<see cref="DockerRules.IsFailed" />), even if all are running; otherwise <see cref="StackState(int, int)" />.
    /// </summary>
    public static (string Text, string Tone) StackState(IReadOnlyCollection<DockerContainerDto> containers)
    {
        ArgumentNullException.ThrowIfNull(containers);
        // Stack without container (never started, "down"): said as on the host page.
        return containers.Count == 0 ? (Messages.Docker_Stack_Empty, "off")
            : StackState(containers.Count(c => c.IsRunning), containers.Count, containers.Count(DockerRules.IsFailed));
    }

    /// <summary>
    ///     Sort key of the Image column by "version of" date: oldest first (<paramref name="newestFirst" /> false) or most recent first;
    ///     an image without a date always goes last.
    /// </summary>
    public static double ImageDateKey(DateTimeOffset? builtAt, bool newestFirst) =>
        builtAt?.UtcTicks ?? (newestFirst ? -1 : double.MaxValue);

    private static (string Text, string Tone) StackState(int running, int total, int failed) =>
        failed > 0 ? (total == 1 ? Messages.Docker_Stack_Failed : string.Format(CultureInfo.CurrentCulture, Messages.Docker_StackState_Failed, failed, total), "error")
        : total <= 0 || running <= 0 ? (Messages.Docker_StackState_Stopped, "off")
        : running >= total ? (string.Format(CultureInfo.CurrentCulture, Messages.Docker_StackState_Count, total, total), "ok")
        : (string.Format(CultureInfo.CurrentCulture, Messages.Docker_StackState_Count, running, total), "partial");
}
