using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>Level of a token right on a domain: view, or view and edit.</summary>
public enum ApiTokenLevel
{
    Read,
    Write
}

/// <summary>
///     Pure core of the rights of an API token. A token carries either "all the person's rights" (older tokens, no
///     scope), or a list of rights: <c>*:r</c> (read everything), <c>*:w</c> (write everything), <c>domaine:r</c> or <c>domaine:w</c>, and
///     <c>tool.&lt;id&gt;:w</c> for a single tool. Each API controller belongs to a domain; each action, to a level (read for
///     a GET or an action without side effects, write otherwise). The functions a right opens come from the (domain, level) → functions table,
///     built by the API from the actions. The token never has more than the person: its effective rights are the intersection of the two.
/// </summary>
public static class ApiTokenScopes
{
    public const string ReadAll = "*:r";
    public const string WriteAll = "*:w";
    public const string Tools = "tools";
    public const string ToolPrefix = "tool.";

    /// <summary>Personal pages (my account, bell, theme): read always, write only with "Write everything".</summary>
    public const string Self = "self";

    /// <summary>Arming of a datacenter: read always, request allowed as soon as the token writes somewhere.</summary>
    public const string Arming = "arming";

    /// <summary>
    ///     Free commands in a VM or container (MCP tool run_guest_command): write only, and only if this domain
    ///     is ticked on purpose. Neither "Write everything" nor an older token ("All my rights") opens it; a session without a token
    ///     (browser) is not judged by token rights, only by its roles.
    /// </summary>
    public const string Commands = "commands";

    /// <summary>The only right that opens <see cref="Commands" />.</summary>
    public const string CommandsGrant = Commands + ":w";

    /// <summary>
    ///     Applications (MCP tools list_app_templates, install_app_template): "Run" an application template, ticked on purpose like
    ///     <see cref="Commands" />, never opened by "Write everything" nor by an older token; separate from free commands.
    /// </summary>
    public const string Apps = "apps";

    public const string AppsGrant = Apps + ":w";

    /// <summary>Domain that opens only when ticked on purpose, write only (free commands, applications).</summary>
    public static bool IsExplicit(string? domain) => domain is Commands or Apps;

    /// <summary>Domains that can be granted, in the order of the "Advanced" screen.</summary>
    public static IReadOnlyList<string> Domains { get; } =
    [
        "nodes", "datacenters", "tasks", "vms", "docker", "updates", "backups", Tools, "planners", "settings", "labo", "clients", "audit",
        "integrations", "pilotage", "rights", "metrics", Commands, Apps
    ];

    /// <summary>Label of a domain, the one from the token rights screen ("vms" → "Inventory: VMs and LXC"); the identifier if it is unknown.</summary>
    public static string DomainLabel(string id) => id switch
    {
        "nodes" => Messages.ApiTokenScope_Domain_Nodes,
        "datacenters" => Messages.ApiTokenScope_Domain_Datacenters,
        "tasks" => Messages.ApiTokenScope_Domain_Tasks,
        "vms" => Messages.ApiTokenScope_Domain_Vms,
        "docker" => Messages.ApiTokenScope_Domain_Docker,
        "updates" => Messages.ApiTokenScope_Domain_Updates,
        "commands" => Messages.ApiTokenScope_Domain_Commands,
        "apps" => Messages.ApiTokenScope_Domain_Apps,
        "backups" => Messages.ApiTokenScope_Domain_Backups,
        "tools" => Messages.ApiTokenScope_Domain_Tools,
        "planners" => Messages.ApiTokenScope_Domain_Planners,
        "settings" => Messages.ApiTokenScope_Domain_Settings,
        "labo" => Messages.ApiTokenScope_Domain_Labo,
        "clients" => Messages.ApiTokenScope_Domain_Clients,
        "audit" => Messages.ApiTokenScope_Domain_Audit,
        "integrations" => Messages.ApiTokenScope_Domain_Integrations,
        "pilotage" => Messages.ApiTokenScope_Domain_Pilotage,
        "rights" => Messages.ApiTokenScope_Domain_Rights,
        "metrics" => Messages.ApiTokenScope_Domain_Metrics,
        _ => id
    };

    /// <summary>Catalog tools, grantable one by one (write: preview and apply).</summary>
    public static IReadOnlyList<string> ToolList { get; } =
    [
        ToolIds.Maintenance, ToolIds.Evacuate, ToolIds.ReturnGuests, ToolIds.Rebalance, ToolIds.QemuRefresh, ToolIds.DiskMove, ToolIds.Onboot, ToolIds.Ha, ToolIds.OsType,
        ToolIds.CloudInit, ToolIds.CephSetup, ToolIds.CpuGovernor, ToolIds.SubscriptionNag
    ];

    /// <summary>Mapping table: controller (name without "Controller") → domain. A missing controller is refused to any restricted token.</summary>
    private static readonly Dictionary<string, string> _Controllers = Build(new Dictionary<string, string[]>
    {
        ["nodes"] =
        [
            "Nodes", "NodeHardware", "NodeNetworkEdit", "NodeDevices", "NodeJoin", "NodeOnboarding", "NodeRemoval", "NodeSettings", "NodeSsh", "NodeSshScripts", "NodeTuning", "NetworkAlignment",
            "ClusterNodeOps", "ClusterPower", "CorosyncLinks", "HostBackup", "Maintenance", "HelperScript", "Logs"
        ],
        ["datacenters"] =
        [
            "Datacenters", "HostRights", "ClusterConfig", "Pools", "Replication", "Identities", "PbsIdentities", "ClusterFirewall", "FirewallProfiles", "Network", "NetworkAccess", "Sdn", "Ceph", "CephSetup", "CephManage", "CephCrushRules", "StorageAdd", "StorageEdit", "StoragePurge", "Connectivity",
            "Isos", "CloudTemplates", "ReadyTemplates", "CloudModels", "CloudModelsLatest", "CloudInitKeys", "Services", "Availability", "LoadReport", "LoadCapacityPlan", "Dashboard",
            "Dashboards", "Walls", "WallDisplay", "LiveWindow", "ReverseProxies", "ReverseProxyConfig", "ReverseProxySites", "ReverseProxyAccount", "ReverseProxyReadAccount", "ReverseProxyPlace", "WebLinks", "Links", "Health", "HealthGestures", "Certificates", "EtatWilco", "Prefetch", "ProxmoxAlerts"
        ],
        ["tasks"] = ["Tasks", "Operations"],
        ["vms"] = ["Guests", "BulkGuests", "NewVm", "GuestRemains", "DeletedGuests", "GuestServices", "GuestSoftware", "GuestBackupVolumes", "Relocations", "CloudInit", "CpuBulk", "RamReclaim"],
        ["docker"] = ["Docker", "DockerHost", "DockerPlace"],
        ["updates"] = ["GuestPackages", "GuestDefender"],
        [Apps] = ["AppTemplates"], // list and run; managing templates is refused to every key
        [Commands] = ["GuestCommand", "DockerCommand", "GuestErrors", "AiCommand"], // "Run" a command suggested by the AI: commands:w
        ["backups"] = ["Pbs", "PbsPlace", "PbsMute", "PbsRestore", "BackupRestore", "BackupFiles", "BackupStorages", "DatacenterBackups"],
        [Tools] = ["Tools"],
        ["planners"] = ["ActionPlanner", "BackupPlanner", "MaintenanceSchedules", "Reports", "ReportHistory", "ReportMail", "Jobs", "JobActions"],
        ["settings"] = ["Settings", "PublicAddress", "Connecteurs", "LinkedModules", "ModulePlaceLinks", "ConfigurationTransfer", "AuditChain", "CoffreSecours", "NotificationRules", "NotificationSilence", "LogAlerts", "Trash"], // export and import: separate function, under Settings
        ["labo"] = ["Labo", "LaboAdmin", "LaboExtensionRequests"],
        ["clients"] = ["Clients", "ClientActions", "ClientChecks", "ClientOperations", "ClientsCatalog", "ClientsDeploy", "ClientsNetwork", "ClientsRegistry", "Partners", "AppPackages"],
        ["audit"] = ["Audit"],
        ["integrations"] = ["Integrations", "Connectors", "Sondes", "Webhooks", "Vulnerabilities", "Ai", "AiKey", "Loki", "AiMailTemplate", "AiLoadAdvice", "PrometheusKey", "PrometheusCollect", "Grafana", "PortailAnnuaire", "ConnexionEntra"],
        ["pilotage"] = ["Pilotage", "PilotageSettings"],
        ["rights"] = ["Rights", "ApiTokensAdmin", "AccountsRead", "ConnexionRights", "ObjectGroups", "ClientDirectoryGroups", "ClientPortalAccount", "SignInMethods", "ViewAs"],
        // /metrics page: a separate right, for the Prometheus token.
        ["metrics"] = ["Metrics"],
        [Self] =
        [
            "Account", "Passkeys", "SignedChanges", "ApiTokens", "ApiTokenMandates", "MySshKeys", "Bell", "Brand", "Themes", "ThemeCatalog", "PublicSettings", "Me", "Notifications", "LocalAuth",
            "Sso", "FirstLaunch", "WebCertificate", "WebConfiguration", "Enrolement", "ModuleEnrolment"
        ],
        [Arming] = ["TokenArming", "PbsArmingRequests", "ClientArmingRequests"]
    });

    /// <summary>Functions that no action carries but that a domain opens ("View as" goes through a header).</summary>
    public static IReadOnlyDictionary<(string Domain, ApiTokenLevel Level), string[]> ExtraFunctions { get; } =
        new Dictionary<(string, ApiTokenLevel), string[]>
        {
            [("rights", ApiTokenLevel.Read)] = [Constants.Capabilities.ViewAs],
            // Metrics: the page is reserved for admins ("Audit log"), its content is limited to what the key sees of the infrastructure.
            [("metrics", ApiTokenLevel.Read)] = [Constants.Capabilities.Infrastructure],
            [("clients", ApiTokenLevel.Write)] = [Constants.Capabilities.ClientsUpdate]
        };

    private static Dictionary<string, string> Build(Dictionary<string, string[]> byDomain) =>
        byDomain.SelectMany(p => p.Value.Select(c => (Controller: c, Domain: p.Key))).ToDictionary(x => x.Controller, x => x.Domain, StringComparer.Ordinal);

    /// <summary>Domain of a controller (name with or without "Controller"); null if it is not in the table.</summary>
    public static string? DomainOfController(string controller)
    {
        var name = controller.EndsWith("Controller", StringComparison.Ordinal) ? controller[..^"Controller".Length] : controller;
        return _Controllers.GetValueOrDefault(name) ?? Modules.ModuleCatalog.ApiControllerDomain(name);
    }

    /// <summary>Rights of a token read from the database: null for an older token ("All my rights").</summary>
    public static IReadOnlyList<string>? Parse(string? scope) =>
        string.IsNullOrWhiteSpace(scope) ? null : [.. scope.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    /// <summary>Droit reconnu ?</summary>
    public static bool IsValidGrant(string grant)
    {
        if (grant is ReadAll or WriteAll)
            return true;
        var cut = grant.LastIndexOf(':');
        if (cut <= 0)
            return false;
        var (target, level) = (grant[..cut], grant[(cut + 1)..]);
        if (target.StartsWith(ToolPrefix, StringComparison.Ordinal))
            return level == "w" && ToolList.Contains(target[ToolPrefix.Length..], StringComparer.Ordinal);
        return (level == "w" || (level == "r" && !IsExplicit(target))) && Domains.Contains(target, StringComparer.Ordinal);
    }

    /// <summary>
    ///     Rights normalized for the database: null if one is unknown or if there are none; writing a domain includes reading it; "Write
    ///     everything" and "Read everything" absorb the rest.
    /// </summary>
    public static string? Normalize(IEnumerable<string>? grants)
    {
        var list = grants?.Select(g => g.Trim()).Where(g => g.Length > 0).Distinct(StringComparer.Ordinal).ToList() ?? [];
        if (list.Count == 0 || !list.All(IsValidGrant))
            return null;
        if (list.Contains(WriteAll))
            return string.Join(',', new[] { WriteAll, CommandsGrant, AppsGrant }.Where(g => g == WriteAll || list.Contains(g)));
        // Writing a domain also opens reading it (Allows): only the write is kept.
        var set = new SortedSet<string>(list.Where(g => !(g.EndsWith(":r", StringComparison.Ordinal) && list.Contains(g[..^1] + "w"))), StringComparer.Ordinal);
        if (set.Contains(ReadAll))
            set.RemoveWhere(g => g.EndsWith(":r", StringComparison.Ordinal) && g != ReadAll);
        return string.Join(',', set);
    }

    /// <summary>
    ///     Reading inside a VM or container (Logs): without a token, yes; through a token, only if it carries <see cref="CommandsGrant" />, like
    ///     "Latest errors" and docker logs.
    /// </summary>
    public static bool OpensCommands(bool tokenRequest, IReadOnlyCollection<string>? grants) => !tokenRequest || Allows(grants, Commands, ApiTokenLevel.Write);

    /// <summary>Does the token open this domain at this level? For tools, <paramref name="tool" /> targets one tool (null: any).</summary>
    public static bool Allows(IReadOnlyCollection<string>? grants, string domain, ApiTokenLevel level, string? tool = null)
    {
        // Free commands: the right ticked on purpose, never inferred from a wider right nor from the absence of a restriction.
        if (IsExplicit(domain))
            return level == ApiTokenLevel.Write && grants is not null && grants.Contains(domain + ":w");
        if (grants is null || grants.Contains(WriteAll))
            return true;
        var read = level == ApiTokenLevel.Read;
        switch (domain)
        {
            case Self:
                return read;
            case Arming:
                return read || grants.Any(g => g.EndsWith(":w", StringComparison.Ordinal));
        }
        if (domain == Tools && tool is not null)
            return grants.Contains($"{Tools}:w") || grants.Contains($"{ToolPrefix}{tool}:w");
        if (read && grants.Contains(ReadAll))
            return true;
        if (grants.Contains($"{domain}:w") || (read && grants.Contains($"{domain}:r")))
            return true;
        return domain == Tools && !read && grants.Any(g => g.StartsWith(ToolPrefix, StringComparison.Ordinal));
    }

    /// <summary>
    ///     Functions the token opens (before the intersection with the person's), implications included: null for an older token
    ///     (all). Reading never opens a function that modifies; that stays reserved for write rights.
    /// </summary>
    public static IReadOnlySet<string>? AllowedFunctions(IReadOnlyCollection<string>? grants,
        IReadOnlyDictionary<(string Domain, ApiTokenLevel Level), IReadOnlySet<string>> table)
    {
        if (grants is null || grants.Contains(WriteAll))
            return null;
        var functions = table.Where(p => Allows(grants, p.Key.Domain, p.Key.Level))
            .SelectMany(p => p.Key.Level == ApiTokenLevel.Write ? p.Value : p.Value.Where(f => !Writes(f)));
        return FunctionCatalog.Expand(functions).Where(f => !Writes(f) || WriteAllowed(grants, table, f)).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>Token rights the person does not have (none of the functions they open): refused at creation, "lost" afterwards.</summary>
    public static IReadOnlyList<string> Beyond(IReadOnlyCollection<string>? grants, IReadOnlySet<string> personFunctions,
        IReadOnlyDictionary<(string Domain, ApiTokenLevel Level), IReadOnlySet<string>> table) =>
        grants is null ? [] : [.. grants.Where(g => g is not (ReadAll or WriteAll) && !Grantable(g, personFunctions, table))];

    /// <summary>Rights the person can give (boxes not grayed out): <c>domaine:r</c>, <c>domaine:w</c>, <c>tool.&lt;id&gt;:w</c>.</summary>
    public static IReadOnlyList<string> Available(IReadOnlySet<string> personFunctions,
        IReadOnlyDictionary<(string Domain, ApiTokenLevel Level), IReadOnlySet<string>> table) =>
    [
        .. Domains.SelectMany(d => new[] { $"{d}:r", $"{d}:w" }).Concat(ToolList.Select(t => $"{ToolPrefix}{t}:w"))
            .Where(g => Grantable(g, personFunctions, table))
    ];

    private static bool Grantable(string grant, IReadOnlySet<string> personFunctions,
        IReadOnlyDictionary<(string Domain, ApiTokenLevel Level), IReadOnlySet<string>> table)
    {
        var cut = grant.LastIndexOf(':');
        var target = grant[..cut];
        var level = grant[(cut + 1)..] == "w" ? ApiTokenLevel.Write : ApiTokenLevel.Read;
        var domain = target.StartsWith(ToolPrefix, StringComparison.Ordinal) ? Tools : target;
        var functions = table.GetValueOrDefault((domain, level)) ?? new HashSet<string>();
        return functions.Where(f => level == ApiTokenLevel.Write || !Writes(f)).Any(personFunctions.Contains);
    }

    private static bool WriteAllowed(IReadOnlyCollection<string> grants, IReadOnlyDictionary<(string Domain, ApiTokenLevel Level), IReadOnlySet<string>> table,
        string function) =>
        table.Where(p => p.Key.Level == ApiTokenLevel.Write && Allows(grants, p.Key.Domain, ApiTokenLevel.Write))
            .SelectMany(p => FunctionCatalog.Expand(p.Value)).Contains(function, StringComparer.Ordinal);

    private static bool Writes(string function) => FunctionCatalog.All.FirstOrDefault(f => f.Id == function)?.Writes ?? false;
}
