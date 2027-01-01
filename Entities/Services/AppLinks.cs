namespace Entities.Services;

/// <summary>
///     Links to the application pages (links to the Proxmox interface are in <see cref="WebLinks" />): shared by
///     Health (API side) and the screens that lead to the same page (reports, node list).
/// </summary>
public static class AppLinks
{
    /// <summary>Recycle bin, filtered on an object type (<c>TrashKinds</c>): "/trash?type=wall"; without a type, the whole bin.</summary>
    public static string Trash(string? kind = null) => string.IsNullOrEmpty(kind) ? "/trash" : $"/trash?type={Uri.EscapeDataString(kind)}";

    /// <summary>List of datacenters (Datacenters page).</summary>
    public const string Datacenters = "/datacenters";

    /// <summary>Page of a datacenter ("/datacenters/{dc}").</summary>
    public static string Datacenter(string datacenterId) => $"{Datacenters}/{Dc(datacenterId)}";

    /// <summary>
    ///     Datacenter in an address ("/datacenters/labo", "?dc=labo"): its address name, otherwise its identifier, already escaped; the
    ///     pages that read "?dc=" accept both.
    /// </summary>
    public static string Dc(string datacenterId) => Uri.EscapeDataString(RouteNames.Datacenter(datacenterId));

    /// <summary>"Failures only" filter of the Tasks tab of a page ("?tab=tasks&amp;state=error").</summary>
    public const string FailedState = "error";

    /// <summary>Proxmox tasks in error (Tasks page): link of the Dashboard failure counters.</summary>
    public const string FailedTasks = "/tasks?tab=proxmox&state=" + FailedState;

    /// <summary>Reports › Availability: link of the "Availability 30 d" tiles on node, datacenter and PBS pages.</summary>
    public const string Availability = "/reports/availability";

    /// <summary>Reports › Load and capacity ("/reports/load").</summary>
    public const string LoadReport = "/reports/load";

    /// <summary>Tasks page, "My actions" tab: "My tasks" title of the expanded banner.</summary>
    public const string MyActions = "/tasks?tab=mine";

    /// <summary>
    ///     Datacenter page opened on a tab ("?tab=…", overview without a tab), tasks filtered on failures if
    ///     needed: the address follows the tab (back button, shareable link).
    /// </summary>
    public static string Datacenter(string datacenterId, string? tab, bool failedOnly = false) =>
        Datacenter(datacenterId) + (tab is null ? "" : $"?tab={Uri.EscapeDataString(tab)}" + (failedOnly ? $"&state={FailedState}" : ""));

    /// <summary>
    ///     Backups tab of a datacenter page, with this scheduled backup in view ("?tab=backups&amp;job=…", "View in the
    ///     datacenter" from a VM page).
    /// </summary>
    public static string BackupJob(string datacenterId, string jobId) => $"{Datacenter(datacenterId, "backups")}&job={Uri.EscapeDataString(jobId)}";

    /// <summary>Ceph tab of a datacenter page ("?tab=ceph"): a single entry point; the old subpage redirects to it.</summary>
    public const string CephTab = "ceph";

    /// <summary>SDN tab of a datacenter page ("?tab=sdn").</summary>
    public const string SdnTab = "sdn";

    /// <summary>Ceph of a datacenter: the Ceph tab of its page ("/datacenters/{dc}?tab=ceph").</summary>
    public static string Ceph(string datacenterId) => Datacenter(datacenterId, CephTab);

    /// <summary>Form of a datacenter or a PBS that tests the connection on arrival: it shows the certificate presented, to accept it.</summary>
    public static string AcceptCertificate(string endpointId) => $"/infrastructure?edit={Uri.EscapeDataString(endpointId)}&test=1";

    /// <summary>Ceph page action opened on arrival: the pause flags window.</summary>
    public const string CephPauseAction = "pause";

    /// <summary>Ceph page action opened on arrival: the PG tab (repair, verify) with the consistency check.</summary>
    public const string CephPgAction = "pg";

    /// <summary>Ceph page action opened on arrival: the OSD tab.</summary>
    public const string CephOsdsAction = "osd";

    /// <summary>Ceph page action opened on arrival: the Pools tab (create, edit, quota).</summary>
    public const string CephPoolsAction = "pools";

    /// <summary>Ceph page action opened on arrival: "Make room" (followed by ":node" to open on a node's monitor).</summary>
    public const string CephCleanupAction = "cleanup";

    /// <summary>Ceph page of a datacenter, "Make room" open (Health "Clean up", Tools › Ceph, Ceph menu of a node: its monitor first).</summary>
    public static string CephCleanup(string datacenterId, string? node = null) =>
        CephAction(datacenterId, node is null ? CephCleanupAction : $"{CephCleanupAction}:{node}");

    /// <summary>Ceph tab of a datacenter, an action opened on arrival ("?tab=ceph&amp;action=pause"): Tools › Ceph tiles, Ceph menu of a node.</summary>
    public static string CephAction(string datacenterId, string action) => $"{Ceph(datacenterId)}&action={Uri.EscapeDataString(action)}";

    /// <summary>SDN of a datacenter: the SDN tab of its page ("/datacenters/{dc}?tab=sdn").</summary>
    public static string Sdn(string datacenterId) => Datacenter(datacenterId, SdnTab);

    /// <summary>
    ///     "/ceph" address: the Ceph page of the only datacenter that has Ceph, otherwise null (none or several: the page lists them).
    /// </summary>
    public static string? CephHome(IEnumerable<string> datacentersWithCeph)
    {
        var ids = datacentersWithCeph.Distinct(StringComparer.Ordinal).Take(2).ToList();
        return ids.Count == 1 ? Ceph(ids[0]) : null;
    }

    /// <summary>Page of a node ("/datacenters/{dc}/nodes/{node}"), on the chosen tab (Summary by default).</summary>
    public static string Node(string datacenterId, string node, string? tab = null) =>
        $"{Datacenter(datacenterId)}/nodes/{Uri.EscapeDataString(node)}" + (tab is null ? "" : $"?tab={Uri.EscapeDataString(tab)}");

    /// <summary>Filtered log ("Who changed what?"): an action and a datacenter, each optional.</summary>
    public static string Audit(string? datacenterId = null, string? action = null)
    {
        var query = new List<string>();
        if (!string.IsNullOrEmpty(action))
            query.Add($"action={Uri.EscapeDataString(action)}");
        if (!string.IsNullOrEmpty(datacenterId))
            query.Add($"dc={Dc(datacenterId)}");
        return query.Count == 0 ? "/audit" : "/audit?" + string.Join('&', query);
    }

    /// <summary>Log of a single target ("/audit?target=api-token:12").</summary>
    public static string AuditTarget(string target) => "/audit?target=" + Uri.EscapeDataString(target);

    /// <summary>Tools › Backup scheduler, on one datacenter (tab) or on all.</summary>
    public static string BackupPlanner(string? datacenterId = null) =>
        "/tools/backup-planner" + (string.IsNullOrEmpty(datacenterId) ? "" : $"?dc={Dc(datacenterId)}");

    /// <summary>Scheduler, history of a single backup (⋯ menu of the datacenter page).</summary>
    public static string BackupPlannerHistory(string datacenterId, string jobId) =>
        $"/tools/backup-planner?dc={Dc(datacenterId)}&view=history&job={Uri.EscapeDataString(jobId)}";

    /// <summary>
    ///     Page of a run (mail link): a scheduled run by its backup and its planned time (Unix seconds), an unscheduled
    ///     run by the UPID of one of its tasks.
    /// </summary>
    public static string BackupRun(string datacenterId, string? jobId, DateTimeOffset scheduledAt, string? upid = null) =>
        $"/tools/backup-planner/run?dc={Dc(datacenterId)}" + (string.IsNullOrEmpty(jobId)
            ? $"&upid={Uri.EscapeDataString(upid ?? "")}"
            : $"&job={Uri.EscapeDataString(jobId)}&at={scheduledAt.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture)}");

    /// <summary>"Remove a node" page (Tools › Danger zone), datacenter and node selected if given.</summary>
    public static string RemoveNode(string? datacenterId, string? node = null) =>
        "/tools/remove-node" + (string.IsNullOrEmpty(datacenterId) ? "" : $"?dc={Dc(datacenterId)}"
                                                                          + (string.IsNullOrEmpty(node) ? "" : $"&node={Uri.EscapeDataString(node)}"));

    /// <summary>
    ///     Dedicated "Free the RAM" page: the same content as the window, with the datacenter, the chosen nodes ("?node=a,b") and the threshold
    ///     in GB ("?seuil=") of the window that opens it.
    /// </summary>
    public static string RamReclaim(string? datacenterId, IEnumerable<string>? nodes = null, int? thresholdGb = null)
    {
        var query = new List<string>();
        if (!string.IsNullOrEmpty(datacenterId))
            query.Add($"dc={Dc(datacenterId)}");
        var picked = (nodes ?? []).Where(n => !string.IsNullOrEmpty(n)).Select(Uri.EscapeDataString).ToList();
        if (picked.Count > 0)
            query.Add("node=" + string.Join(',', picked));
        if (thresholdGb is { } gb)
            query.Add("seuil=" + gb.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return "/tools/ram-reclaim" + (query.Count == 0 ? "" : "?" + string.Join('&', query));
    }

    /// <summary>"Action scheduler" page (Tools › Schedule): sequence of actions scheduled on a selection.</summary>
    public const string ActionPlanner = "/tools/action-planner";

    /// <summary>Firewall profiles (Tools › Bulk VMs).</summary>
    public const string FirewallProfiles = "/tools/firewall-profiles";

    /// <summary>"Guest agent" tool (Tools › Bulk VMs): the VMs without a responding QEMU agent.</summary>
    public const string GuestAgent = "/tools/agent-invite";

    /// <summary>
    ///     New action schedule, prefilled (from the Inventory: datacenter and ticked VMs; from the calendar: "?day=2026-10-27&amp;heure=14:30")
    ///     if they are given.
    /// </summary>
    public static string ActionPlannerNew(string? datacenterId = null, IEnumerable<int>? vmIds = null, DateOnly? day = null, TimeOnly? time = null)
    {
        var query = new List<string>();
        if (!string.IsNullOrEmpty(datacenterId))
        {
            query.Add($"dc={Dc(datacenterId)}");
            if (vmIds is not null)
                query.Add("vms=" + string.Join(',', vmIds.Select(v => v.ToString(System.Globalization.CultureInfo.InvariantCulture))));
        }

        if (day is { } d)
        {
            query.Add("day=" + d.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
            if (time is { } t)
                query.Add("hour=" + t.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture));
        }

        return ActionPlanner + "/new" + (query.Count == 0 ? "" : "?" + string.Join('&', query));
    }

    /// <summary>Edit an action schedule.</summary>
    /// <summary>Tasks › Operations filtered on a tool ("Operation history" of a tool); without a tool, all operations.</summary>
    public static string JobsOfTool(string? toolId) =>
        string.IsNullOrEmpty(toolId) ? "/tasks?tab=jobs" : $"/tasks?tab=jobs&tool={Uri.EscapeDataString(toolId)}";

    public static string ActionPlannerEdit(int id) => $"{ActionPlanner}/{id.ToString(System.Globalization.CultureInfo.InvariantCulture)}";

    /// <summary>Inventory sorting through the address: the VMs that used the most CPU (vCPU) over the peak period.</summary>
    public const string SortCpu = "cpu";

    /// <summary>Inventory sorting through the address: the VMs that used the most RAM (bytes) over the peak period.</summary>
    public const string SortRam = "ram";

    /// <summary>Inventory filtered on a datacenter.</summary>
    public static string Inventory(string datacenterId) => $"/inventory?dc={Dc(datacenterId)}";

    /// <summary>Inventory of a datacenter limited to one type ("42 VMs · 6 LXC" on its page): <see cref="InventoryTypes" /> (?type=vm).</summary>
    public static string Inventory(string datacenterId, InventoryType type) =>
        $"{Inventory(datacenterId)}&type={InventoryTypes.Order.First(o => o.Type == type).Key}";

    /// <summary>Inventory limited to the VMs of a node (bulk actions), sorted if needed (<see cref="SortCpu" />, <see cref="SortRam" />).</summary>
    public static string NodeInventory(string datacenterId, string node, string? sort = null) =>
        $"{Inventory(datacenterId)}&node={Uri.EscapeDataString(node)}" + (sort is null ? "" : $"&sort={Uri.EscapeDataString(sort)}");

    /// <summary>Inventory of a datacenter filtered on a tag (tags of a VM page, clickable like the Client badge).</summary>
    public static string TagInventory(string datacenterId, string tag) => $"{Inventory(datacenterId)}&tag={Uri.EscapeDataString(tag)}";

    /// <summary>A tool of the Tools page on a datacenter, and its choice (node, storage) if it has one: "/tools?dc=…&amp;tool=…&amp;choice=…".</summary>
    public static string Tool(string datacenterId, string toolId, string? choice = null) =>
        $"/tools?dc={Uri.EscapeDataString(datacenterId)}&tool={Uri.EscapeDataString(toolId)}" + (choice is null ? "" : $"&choice={Uri.EscapeDataString(choice)}");

    /// <summary>Page of a VM or container ("/datacenters/{dc}/vms/{vmid}"), on the chosen tab (Summary by default).</summary>
    /// <summary>Stats page of a node, opened on a metric and a period.</summary>
    public static string NodeStats(string datacenterId, string node, string? metric = null, string? timeframe = null, bool solo = false) =>
        StatsRules.Link($"{Datacenter(datacenterId)}/nodes/{Uri.EscapeDataString(node)}", metric, timeframe, solo);

    /// <summary>Stats page of a datacenter: one curve per node, on a metric and a period.</summary>
    public static string ClusterStats(string datacenterId, string? metric = null, string? timeframe = null, bool solo = false) =>
        StatsRules.Link(Datacenter(datacenterId), metric, timeframe, solo);

    /// <summary>Stats page of a VM, opened on a metric and a period.</summary>
    public static string GuestStats(string datacenterId, int vmId, string? metric = null, string? timeframe = null, bool solo = false) =>
        StatsRules.Link($"{Datacenter(datacenterId)}/vms/{vmId.ToString(System.Globalization.CultureInfo.InvariantCulture)}", metric, timeframe, solo);

    public static string Guest(string datacenterId, int vmId, string? tab = null) =>
        $"{Datacenter(datacenterId)}/vms/{vmId.ToString(System.Globalization.CultureInfo.InvariantCulture)}"
        + (tab is null ? "" : $"?tab={Uri.EscapeDataString(tab)}");

    /// <summary>Software tab of a VM page, on the sheet of this software ("?tab=software&amp;flaw=nginx").</summary>
    public static string GuestFlaw(string datacenterId, int vmId, string software) => $"{Guest(datacenterId, vmId, "software")}&flaw={Uri.EscapeDataString(software)}";

    /// <summary>Tab name from a "?tab=" address of the datacenter page: "storage" and "stockage" (like the node) lead to "storages"; the others as is.</summary>
    public static string? DatacenterTab(string? tab) =>
        tab?.Trim().ToLowerInvariant() is "storage" or "stockage" or "stockages" ? "storages" : tab;

    /// <summary>Health, on one datacenter ("/health?dc=…") or on all.</summary>
    public static string Health(string? datacenterId = null) =>
        "/health" + (string.IsNullOrEmpty(datacenterId) ? "" : $"?dc={Dc(datacenterId)}");

    /// <summary>Reports › Network of a datacenter ("/reports/network?dc=…"), VLANs included: link of the VLAN tile on its page.</summary>
    public static string Network(string datacenterId) => $"/reports/network?dc={Dc(datacenterId)}";

    /// <summary>DR report of a datacenter ("/reports/pra?dc=…").</summary>
    public static string Pra(string datacenterId) => $"/reports/pra?dc={Dc(datacenterId)}";

    /// <summary>Reports › Services › Reading of a datacenter ("/reports/services?view=reading&amp;dc=…"): link of the "execution blocked" row of a VM.</summary>
    public static string ServicesReading(string datacenterId) => $"/reports/services?view=reading&dc={Dc(datacenterId)}";

    /// <summary>
    ///     Mandates of a key in My account ("/account?key=12#jetons"); <paramref name="renew" />: "Give a mandate" reopened, filled in like
    ///     this mandate (reminder "ends in 3 days"); <paramref name="gesture" />: filled in with this action (request from an automation).
    /// </summary>
    public static string ApiTokenMandate(long tokenId, long? renew = null, string? gesture = null) =>
        "/account?key=" + tokenId.ToString(System.Globalization.CultureInfo.InvariantCulture)
                        + (renew is { } id ? "&renew=" + id.ToString(System.Globalization.CultureInfo.InvariantCulture) : "")
                        + (string.IsNullOrEmpty(gesture) ? "" : "&gesture=" + Uri.EscapeDataString(gesture)) + "#jetons";

    /// <summary>Page of a token's arming request ("/arming/{dc}/{number}", link in the notification).</summary>
    public static string ArmingRequest(string datacenterId, long id) =>
        $"/arming/{Dc(datacenterId)}/{id.ToString(System.Globalization.CultureInfo.InvariantCulture)}";

    /// <summary>Page of a key's arming request on a PBS server ("/arming/pbs/{id}/{number}").</summary>
    public static string PbsArmingRequest(string serverId, long id) =>
        $"/arming/pbs/{Uri.EscapeDataString(serverId)}/{id.ToString(System.Globalization.CultureInfo.InvariantCulture)}";

    /// <summary>Page of a key's arming request on a client ("/arming/clients/{code}/{number}").</summary>
    public static string ClientArmingRequest(string code, long id) =>
        $"/arming/clients/{Uri.EscapeDataString(code)}/{id.ToString(System.Globalization.CultureInfo.InvariantCulture)}";

    /// <summary>Page of a PBS server ("/pbs/{id}"), opened on a datastore if one is given.</summary>
    public static string Pbs(string serverId, string? datastore = null) =>
        $"/pbs/{Uri.EscapeDataString(RouteNames.Pbs(serverId))}" + (string.IsNullOrEmpty(datastore) ? "" : $"?store={Uri.EscapeDataString(datastore)}");

    /// <summary>
    ///     Content of a PBS datastore filtered on the group of a VM ("vm/5000" and its namespace), link from the Backups tab of the VM
    ///     page.
    /// </summary>
    public static string PbsGroup(string serverId, string datastore, string group, string? ns) =>
        $"{Pbs(serverId, datastore)}&tab=content&q={Uri.EscapeDataString($"{group} {ns}".Trim())}";

    /// <summary>
    ///     Landing page of a space (<see cref="Entities.Constants.Spaces" />): the Lab or Clients dashboard, otherwise the home page
    ///     (Infrastructure, or no space).
    /// </summary>
    public static string SpaceHome(string? space) => space switch
    {
        Constants.Spaces.Labo => "/lab",
        Constants.Spaces.Clients => Clients,
        _ => "/"
    };

    /// <summary>Dashboard of the Clients space.</summary>
    public const string Clients = "/clients";

    /// <summary>Client alerts: oldest first, each leading to its client's page.</summary>
    public const string ClientsAlerts = "/clients/alerts";

    /// <summary>Client registry (administration of the Clients space).</summary>
    public const string ClientsRegistry = "/clients/registry";

    /// <summary>Catalog of client operations (administration of the Clients space).</summary>
    public const string ClientsCatalog = "/clients/catalog";

    /// <summary>Deployment wizard for a new client.</summary>
    public const string ClientsDeploy = "/clients/new";

    /// <summary>"Compose an environment": the client, its number and the VLANs of its zones, the plan, then the network deployed by OpenTofu.</summary>
    public const string ClientCompose = "/clients/compose";

    /// <summary>Address parameter of the Lab's "New environment" that carries a note ("Reproduce in the Lab").</summary>
    public const string LaboNoteParameter = "note";

    /// <summary>Address parameter of the Lab's "New environment" that carries the version to reuse (that of the reproduced client).</summary>
    public const string LaboVersionParameter = "version";

    /// <summary>Page of a client ("/clients/{code}"), on the chosen tab (the summary by default).</summary>
    public static string Client(string code, string? tab = null) =>
        $"{Clients}/{Uri.EscapeDataString(code)}" + (tab is null ? "" : $"?tab={Uri.EscapeDataString(tab)}");

    /// <summary>Registry, Partners tab ("/clients/partners").</summary>
    public const string PartnersRegistry = "/clients/partners";

    /// <summary>Page of a partner ("/clients/partners/{code}").</summary>
    public static string Partner(string code) => $"{Clients}/partners/{Uri.EscapeDataString(code)}";

    /// <summary>New VM opened on the datacenter inventory ("/inventory?dc=…&amp;new=1"), with a template preselected ("&amp;template=9001").</summary>
    public static string NewVm(string datacenterId, int? template = null) =>
        Inventory(datacenterId) + "&new=1"
        + (template is { } id ? "&template=" + id.ToString(System.Globalization.CultureInfo.InvariantCulture) : "");

    /// <summary>Console of a VM, in its own window: "/vm-console/{dc}/{number}" ("Open the console" link of a ready-to-use VM).</summary>
    public static string Console(string datacenterId, int vmId) =>
        $"/vm-console/{Uri.EscapeDataString(datacenterId)}/{vmId.ToString(System.Globalization.CultureInfo.InvariantCulture)}";

    /// <summary>Console of a client's VM (Support), in its own window: "/client-console/{code}/{number}".</summary>
    public static string ClientConsole(string code, int vmId) =>
        $"/client-console/{Uri.EscapeDataString(code)}/{vmId.ToString(System.Globalization.CultureInfo.InvariantCulture)}";

    /// <summary>The Lab's "New environment", with a note displayed at the top ("Reproduction for …") and the version to reuse.</summary>
    public static string LaboNew(string? note = null, string? version = null)
    {
        var query = new[]
            {
                string.IsNullOrWhiteSpace(note) ? null : $"{LaboNoteParameter}={Uri.EscapeDataString(note.Trim())}",
                string.IsNullOrWhiteSpace(version) ? null : $"{LaboVersionParameter}={Uri.EscapeDataString(version.Trim())}"
            }
            .Where(p => p is not null).ToList();
        return "/lab/new" + (query.Count == 0 ? "" : "?" + string.Join("&", query));
    }
}
