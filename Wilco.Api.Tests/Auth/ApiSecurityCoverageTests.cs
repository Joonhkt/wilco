using System.Reflection;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Mcp;
using Wilco.Api.Mcp.Tools;

namespace Wilco.Api.Tests.Auth;

/// <summary>
///     Security pass: every action of every controller, walked through reflection, requires a signed-in person (never an
///     anonymous endpoint), a role when it is not open to everyone, roles that exist, a "strict" or "bulk" rate for a write,
///     and the scope check when its route targets a datacenter or a VM with a function that is granted per datacenter, pool or VM.
///     Complements <see cref="FunctionCoverageTests" /> (catalog function attached to each action).
/// </summary>
[TestFixture]
public sealed partial class ApiSecurityCoverageTests
{
    /// <summary>POSTs that only compute a plan or a preview (no effect): "standard" rate accepted.</summary>
    private static readonly string[] _ReadOnlyPosts =
    [
        "ClientOperationsController.PlanAsync",
        "NodeJoinController.PreviewAsync"
    ];

    private static IReadOnlyList<(Type Controller, MethodInfo Action)> Actions() =>
    [
        .. typeof(Program).Assembly.GetTypes()
            .Where(t => typeof(ControllerBase).IsAssignableFrom(t) && !t.IsAbstract)
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Where(m => m.GetCustomAttributes<HttpMethodAttribute>().Any())
                .Select(m => (t, m)))
    ];

    private static string Name((Type Controller, MethodInfo Action) a) => $"{a.Controller.Name}.{a.Action.Name}";

    private static IEnumerable<AuthorizeAttribute> Gates(Type controller, MethodInfo action) =>
        controller.GetCustomAttributes<AuthorizeAttribute>(true).Concat(action.GetCustomAttributes<AuthorizeAttribute>(true));

    private static bool IsOpen(Type controller, MethodInfo action) =>
        action.GetCustomAttribute<AnyAuthenticatedAttribute>() is not null || controller.GetCustomAttribute<AnyAuthenticatedAttribute>() is not null;

    private static FunctionAttribute? FunctionOf(Type controller, MethodInfo action) =>
        action.GetCustomAttribute<FunctionAttribute>() ?? controller.GetCustomAttribute<FunctionAttribute>();

    private static string Template(Type controller, MethodInfo action)
    {
        var own = action.GetCustomAttributes<HttpMethodAttribute>().FirstOrDefault()?.Template ?? "";
        return own.StartsWith("~/", StringComparison.Ordinal) || own.StartsWith('/')
            ? own
            : string.Join("/", controller.GetCustomAttribute<RouteAttribute>()?.Template, own);
    }

    private static bool Writes(MethodInfo action) =>
        action.GetCustomAttributes<HttpMethodAttribute>().Any(h => h.HttpMethods.Any(m => m is not ("GET" or "HEAD")));

    [Test]
    public void EveryAction_WhenReflected_ShouldRequireAnAuthenticatedPerson()
    {
        var anonymous = Actions()
            .Where(a => !Gates(a.Controller, a.Action).Any()
                        || a.Controller.GetCustomAttributes<AllowAnonymousAttribute>(true).Any()
                        || a.Action.GetCustomAttributes<AllowAnonymousAttribute>(true).Any())
            .Select(Name)
            .ToList();

        Assert.That(anonymous, Is.Empty, "actions sans [Authorize] ou avec [AllowAnonymous] : l'API n'a pas de politique par défaut");
    }

    [Test]
    public void EveryAction_WhenNotOpenToEveryone_ShouldRequireARole()
    {
        var roleless = Actions()
            .Where(a => !IsOpen(a.Controller, a.Action) && !Gates(a.Controller, a.Action).Any(g => !string.IsNullOrWhiteSpace(g.Roles)))
            .Select(Name)
            .ToList();

        Assert.That(roleless, Is.Empty, "actions réservées sans aucun ensemble de rôles : toute personne connectée y passerait");
    }

    [Test]
    public void EveryRoleOfEveryGate_ShouldBeAKnownRole()
    {
        var known = FunctionCatalog.All.Select(f => UserRoles.Of(f.Id)).Concat(UserRoles.Legacy).Append(UserRoles.WilcoWeb)
            .ToHashSet(StringComparer.Ordinal);
        var unknown = Actions()
            .SelectMany(a => Gates(a.Controller, a.Action)
                .SelectMany(g => (g.Roles ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                .Where(r => !known.Contains(r))
                .Select(r => $"{Name(a)} : {r}"))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        Assert.That(unknown, Is.Empty, "rôle inconnu (faute de frappe) : personne ne l'a, l'action serait fermée ou ouverte par erreur");
    }

    [Test]
    public void TechnicalWebRole_ShouldOnlyOpenTheLocalPasswordCheck()
    {
        // The interface's role has neither rights nor scope (WilcoClaimsTransformation leaves it as is): it must only open the
        // check of a local password, the trace of each local sign-in and the date of a sign-out (it only closes sessions), then sign-in through an OpenID provider or through
        // the directory: sign-in page buttons, start and return of a provider, directory password;
        // finally first launch: whether the database is empty, values suggested first, log code, "Finish", then the state of the
        // HTTPS certificate the interface serves (health endpoint); and the two relayed calls of a connector's "enroler"
        // command, judged on the single-use enrollment token then the pickup ticket; the same two of a module.
        var opened = Actions()
            .Where(a => Gates(a.Controller, a.Action).Any(g => (g.Roles ?? "").Split(',').Contains(UserRoles.WilcoWeb)))
            .Select(Name)
            .ToList();

        Assert.That(opened, Is.EquivalentTo(new[]
        {
            "LocalAuthController.VerifyAsync", "LocalAuthController.RecordAsync", "LocalAuthController.SignOutAsync", "SsoController.OptionsAsync", "SsoController.StartAsync",
            "SsoController.CompleteAsync", "SsoController.DirectoryLoginAsync", "FirstLaunchController.GetAsync",
            "FirstLaunchController.DefaultsAsync", "FirstLaunchController.VerifyAsync", "FirstLaunchController.TestSignInAsync", "FirstLaunchController.CompleteAsync",
            "WebCertificateController.PutAsync", "WebCertificateController.DeleteAsync", "WebConfigurationController.Get", "EnrolementController.Submit", "EnrolementController.Collect",
            "ModuleEnrolmentController.SubmitAsync", "ModuleEnrolmentController.CollectAsync",
            "WallDisplayController.GetAsync"
        }));
    }

    [Test]
    public void ActionsAllowedWithoutAudit_ShouldOnlyDisarmRevokeOrSignInAndOut()
    {
        // While the audit cannot be written, every other write is refused (AuditWritableFilter): nothing is added here without a decision.
        var allowed = Actions().Where(a => a.Action.GetCustomAttribute<AllowedWithoutAuditAttribute>() is not null).Select(Name).ToList();

        Assert.That(allowed, Is.EquivalentTo(new[]
        {
            "DatacentersController.DisarmAsync", "PbsController.DisarmAsync", "ClientsController.DisarmAsync", "LaboController.DisarmAsync",
            "ApiTokensController.RevokeAsync", "ApiTokensAdminController.RevokeAsync", "ApiTokenMandatesController.WithdrawAsync",
            "PrometheusCollectController.DeleteAsync", "PasskeysController.RemoveAsync", "PasskeysController.RemoveForAsync",
            "WallsController.RevokeLinkAsync", "RightsController.RevokeAsync", "ViewAsController.StopAsync",
            "LocalAuthController.SignOutAsync", "LocalAuthController.VerifyAsync", "LocalAuthController.RecordAsync",
            "SsoController.StartAsync", "SsoController.CompleteAsync", "SsoController.DirectoryLoginAsync"
        }));
    }

    [Test]
    public void EveryWrite_ShouldBeRateLimitedStrictOrBulk()
    {
        var loose = Actions()
            .Where(a => Writes(a.Action) && a.Action.GetCustomAttribute<ReadOnlyActionAttribute>() is null && !_ReadOnlyPosts.Contains(Name(a)))
            .Where(a => a.Action.GetCustomAttribute<DisableRateLimitingAttribute>() is not null
                        || (a.Action.GetCustomAttribute<EnableRateLimitingAttribute>() ?? a.Controller.GetCustomAttribute<EnableRateLimitingAttribute>())
                        ?.PolicyName is not ("strict" or "bulk"))
            .Select(Name)
            .ToList();

        Assert.That(loose, Is.Empty, "écritures sans [EnableRateLimiting(\"strict\")] ni \"bulk\"");
    }

    [Test]
    public void DatacenterRoutes_WithAScopedFunction_ShouldCheckTheScope()
    {
        // A function that is granted on a datacenter, a pool or a VM, on a route that carries the datacenter: the role alone would let a
        // user limited to datacenter 1 act on datacenter 2 by changing the identifier.
        var missing = new List<string>();
        foreach (var (controller, action) in Actions())
        {
            if (FunctionOf(controller, action) is not { Check: FunctionCheck.Role } function
                || FunctionCatalog.Find(function.Function) is not { } entry
                || entry.Scopes.All(s => s is ScopeType.All or ScopeType.Labo))
            {
                continue;
            }

            var template = Template(controller, action);
            if (template.Contains("{datacenterId", StringComparison.Ordinal))
                missing.Add($"{controller.Name}.{action.Name} : {function.Function} sur {template}");
        }

        Assert.That(missing, Is.Empty);
    }

    [Test]
    public void GuestRoutes_ShouldCheckTheGuestOrTheWholeDatacenter()
    {
        // Route targeting a VM of a datacenter: the function on that VM, on the whole datacenter, or on "all"; never "somewhere
        // in the datacenter" (a right on another VM would open this one).
        var loose = Actions()
            .Where(a => Template(a.Controller, a.Action) is var t && t.Contains("{datacenterId", StringComparison.Ordinal)
                                                                  && t.Contains("{vmId", StringComparison.Ordinal))
            .Where(a => FunctionOf(a.Controller, a.Action)?.Check is not (FunctionCheck.Guest or FunctionCheck.Datacenter or FunctionCheck.Everything))
            .Select(a => $"{Name(a)} : {FunctionOf(a.Controller, a.Action)?.Check}")
            .ToList();

        Assert.That(loose, Is.Empty);
    }
    // ------------------------------------------------------------------ MCP server of the infrastructure

    /// <summary>
    ///     Actions without a catalog function (or open to any signed-in person) that an MCP tool may reuse as they are:
    ///     the tool does no more than the API, which only requires these roles.
    /// </summary>
    private static readonly HashSet<string> _McpRoleOnlyActions = new(StringComparer.Ordinal)
    {
        "ConnectivityController.GetAsync",
        "GuestServicesController.Get",
        "GuestServicesController.RefreshAsync",
        "GuestSoftwareController.GetVulnerabilitiesAsync",
        "PbsMuteController.ReadAsync",
        "MySshKeysController.ListAsync",
        "MySshKeysController.AddAsync",
        "MySshKeysController.DeleteAsync",
        // A key reads its own mandates (the controller only requires sign-in, writing is closed to it).
        "ApiTokenMandatesController.ListAsync"
    };

    /// <summary>
    ///     Tools that reuse an action whose body partly refuses a token (<c>IsTokenRequest(</c>), with what they do so as not to
    ///     bypass it: the gate only reads the attributes, not that code.
    /// </summary>
    private static readonly Dictionary<string, string> _McpCodeRefusals = new(StringComparer.Ordinal)
    {
        // The API refuses a key the encrypted secrets and the full database; the tool offers neither (export without secrets only).
        ["export_configuration_transfer"] = "secrets et base jamais demandés : l'outil exporte toujours sans secret, comme l'API l'ouvre à une clé",
    };

    private static IReadOnlyList<(MethodInfo Tool, McpServerToolAttribute Info)> InfraTools() =>
    [
        .. McpToolClasses.Infra
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            .Select(m => (m, m.GetCustomAttribute<McpServerToolAttribute>()!))
            .Where(x => x.Item2 is not null)
    ];

    [Test]
    public void EveryInfraMcpTool_ShouldMirrorAnApiActionWithItsRolesAndFunction()
    {
        // An infrastructure MCP tool never does more than the person at the screen: it reuses the checks of an API action.
        var actions = Actions().ToDictionary(a => (a.Controller, a.Action.Name), a => a);
        var missing = InfraTools()
            .Where(t => t.Tool.GetCustomAttribute<McpMirrorAttribute>() is not { } mirror
                        || !actions.TryGetValue((mirror.Controller, mirror.Action), out var action)
                        || ((!Gates(action.Controller, action.Action).Any(g => !string.IsNullOrWhiteSpace(g.Roles))
                             || FunctionOf(action.Controller, action.Action) is null)
                            && !_McpRoleOnlyActions.Contains(Name(action))))
            .Select(t => t.Info.Name)
            .ToList();

        Assert.That(InfraTools(), Has.Count.GreaterThan(20));
        Assert.That(missing, Is.Empty, "outils sans [McpMirror] vers une action avec rôles et fonction");
    }

    [Test]
    public void EveryInfraMcpTool_ShouldReadLikeAGetOrWriteLikeAStrictOrBulkAction()
    {
        // Read (ReadOnly): a GET action; write: an action that modifies, at the "strict" or "bulk" rate (carried over by the tool).
        var wrong = InfraTools()
            .Select(t => (t.Info, Mirror: t.Tool.GetCustomAttribute<McpMirrorAttribute>()!))
            .Where(t => t.Info.ReadOnly
                ? Writes(t.Mirror.Method) && t.Mirror.Method.GetCustomAttribute<ReadOnlyActionAttribute>() is null
                                          && !_ReadOnlyPosts.Contains($"{t.Mirror.Controller.Name}.{t.Mirror.Action}")
                : !Writes(t.Mirror.Method) || t.Mirror.RateLimit is not ("strict" or "bulk") || t.Mirror.NotByToken)
            .Select(t => t.Info.Name)
            .ToList();

        Assert.That(wrong, Is.Empty);
    }

    [Test]
    public void EveryDestructiveInfraMcpTool_ShouldAskForTheTypedName()
    {
        // Delete, restore over, roll back to a snapshot, delete a snapshot: the name retyped by the person (confirmName).
        string[] typed =
        [
            "delete_guest", "restore_guest", "rollback_snapshot", "delete_snapshot",
            // The exact name of the object (HA rule, job, ISO, pool, replication, proxy, VMID of a deleted VM).
            "delete_cluster_ha", "delete_cluster_backup_job", "delete_iso", "delete_pool", "delete_replication", "delete_reverse_proxy_config",
            "delete_guest_packages_snapshots", "cancel_guest_packages_auto_delete", "remove_guest_remains_ha", "undo_ready_template",
            // Disk, network card, model, conversion, firewall rule, HA, original of a move.
            "remove_guest_disk", "remove_guest_network", "convert_guest_to_template", "convert_guest_container", "delete_guest_firewall_rule",
            "remove_guest_ha", "delete_relocation_kept",
            // Node of a CPU target, datacenter of a capacity reference, number of a log alert.
            "remove_load_capacity_plan_target", "remove_load_capacity_plan_reference", "delete_log_alert",
            // Lab environment or snapshot, access line, template, model, recycle bin item, webhook.
            "reset_lab", "restore_lab_snapshot", "delete_lab_snapshot", "remove_lab_admin_template_access", "remove_lab_admin_template", "delete_lab_admin_model",
            "erase_trash", "delete_webhook",
            // Storage removed or purged (its identifier), OSD removed (osd.N), orphan OSD disk wiped (its name).
            "remove_storage", "purge_storage", "remove_ceph_osd", "wipe_ceph_orphan"
,
            // First name of the site removed from a reverse proxy.
            "remove_proxy_site",
            // AI key removed ("Claude"), collection token revoked ("Prometheus").
            "delete_ai_key", "delete_prometheus_collect",
            // Name of the PBS, job, remote, group, formatted disk; VM name (file replaced, backup deleted).
            "delete_pbs", "power_pbs", "run_pbs_groups", "run_pbs_snapshot", "delete_pbs_job", "delete_pbs_remote", "create_pbs_datastore",
            "restore_backup_file", "delete_guest_backup_volumes",
            "remove_storage", "purge_storage", "remove_ceph_osd", "wipe_ceph_orphan",
            // Rule (name of the datacenter, node, group or VNet), list, address, alias, group, access of a firewall or of UniFi.
            "delete_firewall_rule", "delete_firewall_ip_set", "delete_firewall_ip_set_entry", "delete_firewall_alias", "delete_firewall_node_rule",
            "delete_firewall_group", "delete_firewall_group_rule", "delete_firewall_vnet_rule", "delete_network_access_firewall", "delete_network_access_unifi",
            // The on-screen text (VM name or "… N VM") for each one's last snapshot; the name of a schedule.
            "bulk_guests_snapshot_rollback_job", "bulk_guests_snapshot_rollback_delete_job", "bulk_guests_snapshot_delete_job", "delete_planner",
            // Name of the cluster (corosync link), appliance, tunnel, interface, zone, VNet, datacenter.
            "edit_corosync_link", "remove_corosync_link", "delete_network_device", "delete_network_tunnel", "delete_node_network", "delete_sdn_zone",
            "delete_sdn_vnet", "rollback_sdn",
            // Name of the node (host copy put down, forced stop or restart through its management card), of the datacenter (full shutdown).
            "restore_host_backup", "power_node_hardware_off", "power_node_hardware_cycle", "shutdown_cluster_power",
            // Name of the removed node, fingerprint of the deleted SSH key, name of a team key.
            "remove_node_removal", "delete_node_ssh_key", "delete_cloud_init_key",
            // Host VM forgotten, stack or container deleted (its name, or the count of a bulk action), stack brought back, datacenter removed.
            "forget_docker_host", "change_docker_host", "bulk_docker_host_change", "revert_docker_host", "delete_datacenter",
            // Client code (destruction, abandoned deployment), client name (deleted page), partner code.
            "destroy_client_operation", "abandon_client_deploy", "delete_client_registry", "delete_partner",
            // Name of the datacenter (node upgrade), of the VM (Debian upgrade), of a schedule (run right away).
            "start_node_major_upgrade", "start_guest_dist_upgrade", "run_planner_now",
        ];
        var missing = InfraTools()
            .Where(t => typed.Contains(t.Info.Name) && !t.Tool.GetParameters().Any(p => p.Name == "confirmName"))
            .Select(t => t.Info.Name)
            .ToList();

        Assert.That(missing, Is.Empty);
    }
    /// <summary>
    ///     Token rights tried: former token (null), none, each domain read then write, everything, commands, a single tool from
    ///     Tools (alone or with read everything).
    /// </summary>
    private static IReadOnlyList<IReadOnlyList<string>?> GrantMatrix() =>
    [
        null, [], [ApiTokenScopes.ReadAll], [ApiTokenScopes.WriteAll], [ApiTokenScopes.CommandsGrant], ["tool.onboot:w"], [ApiTokenScopes.ReadAll, "tool.ha:w"],
        .. ApiTokenScopes.Domains.SelectMany(d => new IReadOnlyList<string>?[] { [$"{d}:r"], [$"{d}:w"] })
    ];

    /// <summary>API refusal to a token call: the <see cref="NotByTokenAttribute" /> filters run for real, controller then action.</summary>
    private static string? ApiTokenRefusal(Type controller, MethodInfo action)
    {
        var http = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity([], PersonalTokenAuthenticationHandler.SchemeName)) };
        var descriptor = new ControllerActionDescriptor { ControllerTypeInfo = controller.GetTypeInfo(), MethodInfo = action };
        var context = new ActionExecutingContext(new ActionContext(http, new RouteData(), descriptor), [], new Dictionary<string, object?>(), null!);
        foreach (var filter in controller.GetCustomAttributes<NotByTokenAttribute>(true).Concat(action.GetCustomAttributes<NotByTokenAttribute>(true)))
        {
            try
            {
                filter.OnActionExecuting(context);
            }
            catch (ApiException ex)
            {
                return ex.Message;
            }
        }

        return null;
    }

    [Test]
    public void McpMirror_WhenComparedToTheApiTokenRules_ShouldRefuseExactlyWhatTheApiRefuses()
    {
        // Every API action reused by a tool: the token refusal (attribute of the action or of its controller, "writes only"
        // included) and its message are those of the API; then each tool, for each set of rights, is refused and hidden just as the API refuses.
        var differences = new List<string>();
        foreach (var action in Actions().GroupBy(Name).Where(g => g.Count() == 1).Select(g => g.Single()))
        {
            var api = ApiTokenRefusal(action.Controller, action.Action);
            var mcp = new McpMirrorAttribute(action.Controller, action.Action.Name).TokenRefusal?.Refusal;
            if (mcp != api)
                differences.Add($"{Name(action)} : MCP « {mcp ?? "ouvert"} », API « {api ?? "ouvert"} »");
        }

        string[] roles =
        [
            .. Actions().SelectMany(a => Gates(a.Controller, a.Action))
                .SelectMany(g => (g.Roles ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).Distinct(StringComparer.Ordinal)
        ];
        foreach (var (tool, info) in InfraTools())
        {
            var mirror = tool.GetCustomAttribute<McpMirrorAttribute>()!;
            var closed = ApiTokenRefusal(mirror.Controller, mirror.Method) is not null;
            foreach (var grants in GrantMatrix())
            {
                // Route that names its tool (preview of a tool): the API judges the given tool, at write level; open if the key opens at least one.
                var allowed = mirror.Method.GetCustomAttributes<HttpMethodAttribute>(true).Any(h => h.Template?.Contains("{tool}", StringComparison.Ordinal) == true)
                    ? ApiTokenScopes.Allows(grants, ApiTokenScopes.Tools, ApiTokenLevel.Write)
                    : ApiTokenScopeMap.AllowsAction(grants, mirror.Controller, mirror.Method, null);
                var api = !closed && allowed;
                var mcp = !mirror.NotByToken && allowed;
                if (mcp != api || McpToolVisibility.Visible(info.Name!, roles, grants) != api)
                    differences.Add($"{info.Name} [{(grants is null ? "jeton d'avant" : string.Join(" ", grants))}] : API {api}, MCP {mcp}");
            }
        }

        Assert.That(differences, Is.Empty);
    }

    [Test]
    public void McpTools_WhenTheirActionRefusesTokensInCode_ShouldBeListedWithTheirReason()
    {
        // Token refusal written in the action body (export with secrets or database, Prometheus collection token): the gate does not see
        // it; the tool that reuses such an action is reviewed and noted here with what it does so as not to bypass it.
        var sources = Directory.GetFiles(Path.Combine(RepositoryRoot(), "Wilco.Api", "Controllers"), "*.cs", SearchOption.AllDirectories)
            .Select(File.ReadAllText).ToList();
        var inCode = Actions().Where(a => ActionBody(sources, a.Controller, a.Action.Name).Contains("IsTokenRequest(", StringComparison.Ordinal))
            .Select(Name).ToHashSet(StringComparer.Ordinal);
        var mirrored = InfraTools().Select(t => (Name: t.Info.Name!, Mirror: t.Tool.GetCustomAttribute<McpMirrorAttribute>()!))
            .Where(t => inCode.Contains($"{t.Mirror.Controller.Name}.{t.Mirror.Action}"))
            .Select(t => t.Name).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(inCode, Is.SupersetOf(new[] { "ConfigurationTransferController.ExportAsync", "PrometheusCollectController.CreateAsync" }));
            Assert.That(mirrored.Where(t => !_McpCodeRefusals.ContainsKey(t)), Is.Empty, "outil à relire puis à noter avec sa raison");
            Assert.That(_McpCodeRefusals.Keys.Except(mirrored), Is.Empty, "ligne devenue inutile");
        });
    }

    [GeneratedRegex(@"^    (\[|///|public |private |internal |protected )|^}", RegexOptions.Multiline)]
    private static partial Regex NextMember();

    /// <summary>Body of an action in the sources: from its declaration, looked up in its class, to the next member.</summary>
    private static string ActionBody(IEnumerable<string> sources, Type controller, string action)
    {
        foreach (var source in sources)
        {
            var type = Regex.Match(source, $@"\bclass {controller.Name}\b");
            if (!type.Success)
                continue;
            var start = Regex.Match(source[type.Index..], $@"^    public [^\n]* {action}\(", RegexOptions.Multiline);
            if (!start.Success)
                return "";
            var rest = source[(type.Index + start.Index + start.Length)..];
            var end = NextMember().Match(rest);
            return end.Success ? rest[..end.Index] : rest;
        }

        return "";
    }
    // ------------------------------------------------------------------ Base of the MCP tools

    /// <summary>
    ///     Write tools that act without anyone's approval, by controller: they only write in wilco, its vault or a declared service. Listed one
    ///     by one: a new tool, even on one of these controllers, is armed or added here on purpose.
    /// </summary>
    private static readonly Dictionary<string, string[]> _McpWilcoOnlyTools = new(StringComparer.Ordinal)
    {
        ["SondesController"] = ["create_probe", "update_probe", "delete_probe", "set_probe_paused", "set_probe_vm_paused", "set_probe_alerts", "write_probe_config", "migrate_probe"],
        // Reverse proxies declared in Integrations and web links: nothing to Proxmox.
        ["ReverseProxyConfigController"] = ["add_reverse_proxy_config", "update_reverse_proxy_config", "delete_reverse_proxy_config", "read_reverse_proxy"],
        ["WebLinksController"] = ["generate_web_link"],
        // Capacity plan, log alerts and report email: database only.
        ["LoadCapacityPlanController"] =
        [
            "save_load_capacity_plan_target", "remove_load_capacity_plan_target", "save_load_capacity_plan_reference", "remove_load_capacity_plan_reference"
        ],
        ["LogAlertsController"] = ["preview_log_alert", "create_log_alert", "update_log_alert", "delete_log_alert"],
        ["ReportMailController"] = ["save_report_mail", "preview_report_mail", "values_report_mail", "test_report_mail"],
        // Notification rules, end of a mute (muting itself is armed), recycle bin, webhooks: database only.
        ["NotificationRulesController"] = ["save_notification_rule"],
        ["NotificationSilenceController"] = ["clear_notification_silence"],
        ["TrashController"] = ["restore_trash", "erase_trash", "empty_trash"],
        ["WebhooksController"] = ["add_webhook", "update_webhook", "delete_webhook", "test_webhook_new", "test_webhook"],
        // Access to firewalls and UniFi controllers of the Network report: in the database, read-only towards them.
        ["NetworkAccessController"] =
        [
            "add_network_access_firewall", "update_network_access_firewall", "delete_network_access_firewall", "read_network_access_firewall",
            "add_network_access_unifi", "update_network_access_unifi", "delete_network_access_unifi", "read_network_access_unifi"
        ],
        // Appliances, tunnels and VLAN names of the Network report: database only.
        ["NetworkController"] =
        [
            "add_network_device", "update_network_device", "delete_network_device", "add_network_tunnel", "update_network_tunnel", "delete_network_tunnel",
            "save_network_vlan"
        ],
        // AI key, configuration export and check, Grafana, integrations, Loki, settings, Prometheus collection:
        // to the database, the vault or those services only, nothing to Proxmox.
        ["AiKeyController"] = ["set_ai_key", "delete_ai_key"],
        ["ConfigurationTransferController"] = ["export_configuration_transfer", "verify_configuration_transfer", "load_configuration_transfer_demo"],
        ["GrafanaController"] = ["set_grafana_token", "push_grafana"],
        ["IntegrationsController"] = ["save_integration", "test_integration"],
        ["LokiController"] = ["set_loki_secret"],
        ["PilotageSettingsController"] = ["set_pilotage_setting", "reset_pilotage_setting"],
        ["SettingsController"] = ["set_setting", "reset_setting"],
        ["PrometheusCollectController"] = ["delete_prometheus_collect"],
        // Operations catalog (template read from Semaphore) and registry partners: database only.
        ["ClientsCatalogController"] = ["create_client_catalog", "import_client_catalog", "update_client_catalog"],
        ["PartnersController"] = ["create_partner", "update_partner", "attach_partner", "detach_partner", "delete_partner", "set_partner_servers"],
        // Application packages (Settings › Clients): archive downloaded by Semaphore and checksum in the database, nothing to Proxmox.
        ["AppPackagesController"] = ["add_app_package", "verify_app_package"],
        // Lab: the lab service itself refuses an unarmed production datacenter (lab profiles do not have general arming, and arming by
        // token is closed), with no arming in the tool, as on screen.
        ["LaboController"] =
        [
            "reset_lab", "promote_lab", "create_lab_snapshot", "restore_lab_snapshot", "delete_lab_snapshot", "request_lab_extension", "skip_lab_shutdown",
            "set_lab_options", "set_lab_note"
        ],
        ["LaboAdminController"] =
        [
            "save_lab_admin_settings", "add_lab_admin_template_access", "remove_lab_admin_template_access", "remove_lab_admin_template", "create_lab_admin_model",
            "update_lab_admin_model", "delete_lab_admin_model", "save_lab_admin_quotas"
        ],
        ["LaboExtensionRequestsController"] = ["grant_lab_extension", "refuse_lab_extension"],
    };

    /// <summary>Write tools of a controller that talks to Proxmox, without arming, with their reason.</summary>
    private static readonly Dictionary<string, string> _McpUnarmedWrites = new(StringComparer.Ordinal)
    {
        ["docker_logs"] = "docker logs sur l'hôte Docker, rien n'est changé ; audité comme une console, droit « commandes » du jeton",
        // The screen action writes nothing to Proxmox.
        ["audit_certificate_wilco"] = "ligne d'audit de l'import du certificat de l'interface, rien vers Proxmox",
        ["review_ready_template"] = "revue d'un modèle prêt à l'emploi : contrôles calculés, rien n'est créé",
        ["cancel_guest_packages_auto_delete"] = "suppression prévue d'un snapshot annulée en base : le snapshot reste, rien vers Proxmox",
        // "Keep 7 more days" only changes the reminder date, nothing to Proxmox; the screen does not ask for arming.
        ["keep_relocation"] = "date du rappel de l'originale gardée seulement, rien vers Proxmox, sans armement à l'écran",
        // Database only, or refused over MCP.
        ["save_pbs_mute_card"] = "carte de gestion du PBS déclarée en base et au coffre, rien vers le PBS",
        ["ignore_health"] = "décision de la Santé en base, rien vers Proxmox",
        ["reactivate_health"] = "fin d'une décision de la Santé en base, rien vers Proxmox",
        ["ignore_report_pra_risk"] = "risque connu du PRA en base, rien vers Proxmox",
        ["mute_vulnerability"] = "sourdine d'une faille en base, rien vers Proxmox",
        ["unmute_vulnerability"] = "sourdine levée en base, rien vers Proxmox",
        ["start_health_root_totp"] = "refusé par MCP après les contrôles : le secret de la 2FA de root ne passe jamais par un agent",
        ["apply_health_root_totp"] = "refusé par MCP après les contrôles : le secret de la 2FA de root ne passe jamais par un agent",
        // "Test an account" reads the directory and Graph, nothing is changed or sent to Proxmox; "strict" rate like the API.
        ["preview_sign_in_rights"] = "aperçu de ce qu'obtiendrait un compte, rien n'est changé, rien vers Proxmox",
        // List of SMB shares (read through the read-only client), generated key never handed to an agent.
        ["cifs_storage_shares"] = "partages d'un serveur SMB lus depuis un nœud (client en lecture) : rien n'est changé, POST pour le mot de passe",
        ["add_storage_with_key"] = "refusé par MCP après les contrôles : la clé générée par Proxmox ne se montre qu'une fois et ne passe jamais par un agent"
,
        // PBS server declared or tested in wilco only; purge preview computed, nothing written.
        ["create_pbs"] = "serveur PBS enregistré dans wilco après une lecture de test, rien n'est écrit sur le PBS ; sans armement à l'écran",
        ["test_pbs"] = "connexion lue (version, datastores), rien n'est écrit",
        ["preview_pbs_prune_job"] = "aperçu d'un job de purge calculé, rien n'est écrit sur le PBS",
        // A created profile is only written to the database (no. 71, datacenter 0); it goes to Proxmox when applied, armed.
        ["create_firewall_profile"] = "profil enregistré en base seulement, rien vers Proxmox avant son application",
        // The bulk CPU preview only computes; apply_cpu_bulk itself is armed.
        ["preview_cpu_bulk"] = "aperçu calculé du CPU en masse, rien n'est changé ; sans armement à l'écran",
        // Pausing a schedule happens in the database, with no on-screen arming: nothing runs any more.
        ["pause_planner"] = "programmation mise en pause en base, rien vers Proxmox, sans armement à l'écran",
        // Database only, or reading of the management card; the service does not require arming.
        ["dismiss_maintenance_return"] = "retour des VM évacuées ignoré en base, rien vers Proxmox, sans armement dans le service",
        ["save_node_hardware_card"] = "carte de gestion enregistrée en base et au coffre, rien vers l'hôte ni Proxmox",
        ["test_node_hardware_card"] = "carte de gestion lue sans rien enregistrer ni changer",
        // The maintenance SSH key and its fingerprints live in wilco; the test runs "check" (read-only).
        ["create_node_ssh_key"] = "clé créée dans wilco (la privée n'en sort jamais), rien vers un nœud ; sans armement à l'écran",
        ["forget_node_ssh_host"] = "empreinte retenue oubliée dans wilco, rien vers le nœud ; sans armement à l'écran",
        ["test_node_ssh"] = "commande « check » du script, lecture seule (empreinte retenue la première fois) ; sans armement à l'écran",
        // Key and connection of a Docker host, compose read at an address: no on-screen arming (the service does not arm).
        ["key_docker"] = "clé Docker de wilco créée en base, rien vers Proxmox ni vers une VM",
        ["save_docker_host"] = "connexion enregistrée en base après un essai en lecture (docker version), sans armement à l'écran",
        ["try_docker_host"] = "essai en lecture (docker version, piles, empreinte), rien n'est gardé",
        ["test_docker_host"] = "essai en lecture de la connexion enregistrée, empreinte retenue la première fois",
        ["compose_docker_host_url"] = "compose.yaml lu à une adresse http(s), rien n'est écrit",
        // Datacenter declared, colored or tested in wilco only; token rights read; address tested.
        ["create_datacenter"] = "datacenter enregistré dans wilco après une lecture de test, rien n'est écrit dans Proxmox ; sans armement à l'écran",
        ["set_datacenter_color"] = "couleur en base, rien vers Proxmox",
        ["test_datacenter"] = "connexion lue (version, nœuds), rien n'est écrit",
        ["start_datacenter_token_rights"] = "droits du jeton lus (lecteur du datacenter), rien n'est écrit",
        ["test_public_address"] = "adresse appelée depuis le serveur, rien n'est changé",
        // Registry and deployment wizard in the database and in Semaphore; the service does not require arming (neither does the screen).
        ["abandon_client_deploy"] = "environnement Semaphore et fiche retirés ; pool déjà dans Proxmox : refusé ; sans armement dans le service",
        ["import_client_registry"] = "fiches créées en base depuis les pools lus, rien n'est écrit dans Proxmox",
        ["import_client_registry_semaphore"] = "fiches créées en base depuis les environnements Semaphore lus",
        ["create_client_registry"] = "fiche créée en base, pool seulement lu dans Proxmox",
        ["update_client_registry"] = "fiche modifiée en base, nom et version repris dans l'environnement Semaphore",
        ["set_client_registry_active"] = "client activé ou désactivé en base",
        ["create_client_registry_semaphore_environment"] = "environnement Semaphore rattaché ou créé, rien vers Proxmox",
    };

    private static IReadOnlyList<McpServerTool> ServedTools()
    {
        using var provider = new ServiceCollection().AddLogging().AddLaboMcp().BuildServiceProvider();
        return [.. provider.GetServices<McpServerTool>()];
    }

    [Test]
    public void EveryMcpToolDescription_ShouldStayUnder200CharactersWithoutTheProductName()
    {
        // An agent reads all the descriptions at each session: short, in English, the answer in the person's language:
        // 200 characters at most for all of them (the common arming sentence aside), never the product name (configurable) nor the host's.
        var product = new Regex("wilco", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
        var tools = ServedTools().Select(t => t.ProtocolTool).ToList();
        var tooLong = tools.Where(t => (t.Description ?? "").Replace(InfraMcpGestures.Arming, "", StringComparison.Ordinal).Length > 200)
            .Select(t => $"{t.Name} ({t.Description!.Length})").ToList();
        var named = tools.Where(t => product.IsMatch(t.Title + " " + t.Description)).Select(t => t.Name).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(tooLong, Is.Empty);
            Assert.That(named, Is.Empty);
        });
    }

    [Test]
    public void McpSecretArguments_WhenAToolTakesASecret_ShouldSayNeverLogged()
    {
        // A secret argument (password, token, key) is neither logged nor returned: its description tells the agent.
        var secret = new Regex("password|secret|token|passphrase|privateKey|apiKey", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
        var silent = McpToolClasses.All
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            .Where(m => m.GetCustomAttribute<McpServerToolAttribute>() is not null)
            .SelectMany(m => m.GetParameters().Where(p => p.ParameterType != typeof(CancellationToken) && secret.IsMatch(p.Name ?? ""))
                .Select(p => (Tool: m.GetCustomAttribute<McpServerToolAttribute>()!.Name, Parameter: p)))
            .Where(x => x.Parameter.GetCustomAttribute<System.ComponentModel.DescriptionAttribute>()?.Description
                .Contains("Never logged", StringComparison.OrdinalIgnoreCase) != true)
            .Select(x => $"{x.Tool}.{x.Parameter.Name}").ToList();

        Assert.That(silent, Is.Empty);
    }

    [Test]
    public void EveryWritingMcpTool_ShouldRunArmedOrBeListed()
    {
        // A tool that writes goes through gate.RunArmedAsync (arming link in production), itself or via a method that calls it; otherwise
        // it is listed: acting without anyone's approval is a choice, never an oversight. A call is that of the class itself, of one it inherits or
        // of the shared steps: several classes have a "RunAsync" or a "WriteAsync", only some of which ask for the approval.
        var files = Directory.GetFiles(Path.Combine(RepositoryRoot(), "Wilco.Api", "Mcp"), "*.cs", SearchOption.AllDirectories).Select(File.ReadAllText).ToList();
        var bodies = files.SelectMany(MethodBodies).ToList();
        var parents = typeof(InfraMcpGate).Assembly.GetTypes().Where(t => t.IsClass).GroupBy(t => t.Name, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().BaseType?.Name, StringComparer.Ordinal);
        var armed = new HashSet<(string Class, string Name)>();
        while (bodies.Where(b => !armed.Contains((b.Class, b.Name)) && (b.Body.Contains("RunArmedAsync(", StringComparison.Ordinal) || armed.Any(h => Calls(b.Class, b.Body, h))))
               .Select(b => (b.Class, b.Name)).ToList() is { Count: > 0 } more)
            armed.UnionWith(more);

        var writes = InfraTools().Where(t => !t.Info.ReadOnly).Select(t => (Name: t.Info.Name!, t.Tool, Mirror: t.Tool.GetCustomAttribute<McpMirrorAttribute>()!)).ToList();
        var unarmed = writes
            .Where(t => !armed.Contains((t.Tool.DeclaringType!.Name, t.Tool.Name)))
            .Select(t => (t.Name, Controller: t.Mirror.Controller.Name)).ToList();
        var listed = _McpWilcoOnlyTools.SelectMany(c => c.Value.Select(name => (Name: name, Controller: c.Key))).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(armed.Select(a => a.Name), Does.Contain("StartGuestAsync").And.Contain("CreateVmAsync"), "lecture des sources");
            Assert.That(unarmed.Except(listed).Where(t => !_McpUnarmedWrites.ContainsKey(t.Name)), Is.Empty,
                "outil d'écriture sans RunArmedAsync : l'armer, ou le noter avec sa raison");
            Assert.That(listed.Except(unarmed).Select(t => t.Name).Concat(_McpUnarmedWrites.Keys.Except(unarmed.Select(t => t.Name))), Is.Empty,
                "ligne devenue inutile, ou outil armé depuis");
        });

        bool Calls(string caller, string body, (string Class, string Name) helper)
        {
            if (!body.Contains(helper.Name + "(", StringComparison.Ordinal))
                return false;
            var own = helper.Class == nameof(SensitiveMcpSteps);
            for (var type = caller; type is not null && !own; type = parents.GetValueOrDefault(type))
                own = type == helper.Class;
            return (own && Regex.IsMatch(body, $@"(?<![\w.]){helper.Name}\(", RegexOptions.None, TimeSpan.FromSeconds(1)))
                   || body.Contains($"{helper.Class}.{helper.Name}(", StringComparison.Ordinal);
        }
    }

    /// <summary>
    ///     Methods of a source file: class, name and body (from the declaration to the next member), without the calls on a Docker host that name no
    ///     action to approve.
    /// </summary>
    private static IEnumerable<(string Class, string Name, string Body)> MethodBodies(string source)
    {
        source = source.Replace("OnHostAsync(datacenter, vmId, null,", "", StringComparison.Ordinal);
        var classes = ClassStart().Matches(source);
        var starts = MethodStart().Matches(source);
        for (var i = 0; i < starts.Count; i++)
        {
            var from = starts[i].Index + starts[i].Length;
            var rest = source[from..];
            var end = NextMember().Match(rest);
            yield return (classes.LastOrDefault(c => c.Index < starts[i].Index)?.Groups[1].Value ?? "", starts[i].Groups[1].Value, end.Success ? rest[..end.Index] : rest);
        }
    }

    [GeneratedRegex(@"^    (?:public|private|internal|protected)[^\n=]*?\b(\w+)(?:<[^>\n]*>)?\(", RegexOptions.Multiline)]
    private static partial Regex MethodStart();

    [GeneratedRegex(@"^(?:\w+ )*class (\w+)", RegexOptions.Multiline)]
    private static partial Regex ClassStart();

    [Test]
    public void ToolsList_WhenEveryToolIsVisible_ShouldStayUnderTheBudget()
    {
        // Full list of tools as served (trimmed, McpToolCompaction) and read by the agent on opening.
        var tools = ServedTools().Select(t => McpToolCompaction.Compact(t.ProtocolTool)).ToList();
        var size = Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(tools, McpJsonUtilities.DefaultOptions));
        TestContext.Out.WriteLine($"tools/list : {tools.Count} outils, {size / 1024} Kio");

        Assert.That(size, Is.InRange(1, 640 * 1024));
    }
}
