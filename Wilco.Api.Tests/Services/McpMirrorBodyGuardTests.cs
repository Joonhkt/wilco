using System.Reflection;
using System.Text.RegularExpressions;
using ModelContextProtocol.Server;
using Wilco.Api.Mcp;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     The MCP gate only replays the attributes of the reused action: an action whose body still checks something (client, VM,
///     scope) must see its tool redo it by hand. Any new action of this kind must be added here after verification.
/// </summary>
[TestFixture]
public sealed partial class McpMirrorBodyGuardTests
{
    private static readonly string[] _BodyChecks = ["CanRead", "AllowedAsync", "EnsureOnGuestAsync", "scope.SplitAsync", "access.Required()", "resources.Ensure",
        // PBS scope (namespaces, jobs, datastores) and refusal of a node member: reduced or refused in the body of the action.
        "PbsService.Within", "PbsService.Linkable", "await NamespaceAsync(", "MemberRefusalAsync"];

    /// <summary>Tools that replay by hand the check made in the body of their action.</summary>
    private static readonly HashSet<string> _ReplayedByHand = new(StringComparer.Ordinal)
    {
        "list_probes",
        // Resources of its object groups (storage, network, ISO, mapping) checked again by the tool (IResourceScope).
        "restore_guest", "add_guest_disk", "add_guest_network", "clone_guest", "set_guest_cdrom", "add_guest_cloud_init_drive", "update_guest_network",
        "add_guest_mount_point", "convert_guest_container", "add_guest_device", "move_guest_disk",
        // Bridge and VLAN of each requested card checked again by the tool (set_guest_resources sends none).
        "set_guest_network", "set_guest_resources",
        // The check is redone VM by VM in the tool, or the tool never sends the option that requires it.
        "create_snapshot",
        "create_snapshots",
        "delete_guest",
        "migrate_guest",
        "relocate_guest",
        "update_guest_packages",
        // The scope of the checked VMs is redone by IInfraScope.SplitAsync in the tool, like the action.
        "get_bulk_snapshot_last_plan",
        "get_bulk_migration_targets",
        "get_guest_packages_plan",
        "get_guest_packages_job",
        // The "VM migration" function is checked VM by VM by the tool (it refuses as soon as one VM is refused, the API leaves out the refused ones).
        "get_relocation_plan",
        "check_relocation",
        // The monitors' state redoes by hand the client read (body of the action: CanReadAsync), like list_probes.
        "get_probe_status",
        // The VMs of the job (kept snapshots) or of the planned deletion are checked one by one by the tool (CheckAsync on each VM);
        // the tool refuses as soon as one VM is outside the rights, where the API leaves it out.
        "delete_guest_packages_snapshots",
        "cancel_guest_packages_auto_delete",
        // Extra rights on the VM (moving a disk, deleting a snapshot) checked by the gate with the action that carries them.
        "migrate_guest_and_move_disks",
        "move_guest_disks",
        // The scope of the checked VMs is redone by IInfraScope.SplitAsync in the tool (function by function), like AllowedAsync.
        "get_guests_delete_plan", "get_guests_protected", "get_guests_bulk_migration_plan", "bulk_guests_power_job", "bulk_guests_ha_job",
        "bulk_guests_snapshot_rollback_job", "bulk_guests_snapshot_rollback_delete_job", "bulk_guests_snapshot_delete_job", "bulk_guests_protection_job",
        "bulk_guests_agent_job", "bulk_guests_migrate",
        // Latest MCP tools: the three functions of the action (configuration, snapshots, life cycle) are checked on the VM by the tool, like
        // AllowedAsync.
        "start_guest_dist_upgrade",
        // PBS scope of the person (IPbsScope): namespaces, jobs and datastores reduced, out-of-scope namespace refused, like the action.
        "get_pbs_overview", "get_pbs_content", "get_pbs_snapshots",
        // Refusal of a node member when other VMs run on it, replayed before arming; the read does not return the screen's reason.
        "apply_node_network", "get_node_network",
    };

    /// <summary>
    ///     Writes of a node still checked on the whole datacenter (more closed than the API, never more open): hardware card,
    ///     host backup, maintenance.
    /// </summary>
    private static readonly string[] _NodeCheckedOnTheWholeDatacenter =
        ["save_node_hardware_card", "test_node_hardware_card", "backup_host_backup", "start_maintenance", "schedule_maintenance"];

    [GeneratedRegex(@"^    (\[|///|public |private |internal |protected )", RegexOptions.Multiline)]
    private static partial Regex MemberStart();

    [Test]
    public void Mirrors_WhenTheActionBodyChecksMore_ShouldBeReplayedByHandInTheTool()
    {
        var sources = Directory.GetFiles(Path.Combine(RepositoryRoot(), "Wilco.Api", "Controllers"), "*.cs", SearchOption.AllDirectories)
            .Select(File.ReadAllText).ToList();
        var missing = new List<string>();
        foreach (var method in typeof(McpMirrorAttribute).Assembly.GetTypes().SelectMany(t => t.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)))
        {
            if (method.GetCustomAttribute<McpMirrorAttribute>() is not { } mirror || method.GetCustomAttribute<McpServerToolAttribute>()?.Name is not { } tool)
                continue;
            var body = Body(sources, mirror.Controller.Name, mirror.Action);
            if (_BodyChecks.Any(c => body.Contains(c, StringComparison.Ordinal)) && !_ReplayedByHand.Contains(tool))
                missing.Add($"{tool} ({mirror.Controller.Name}.{mirror.Action})");
        }

        Assert.That(missing, Is.Empty, "outil à relire puis à ajouter à la liste des vérifications rejouées");
    }

    // An action checked on the node (node member of an object group); the tool passes the node to its read, otherwise the
    // member node is refused as "whole datacenter" where the API accepts it.
    [Test]
    public void Mirrors_WhenTheActionChecksTheNode_ShouldPassTheNodeToTheRead()
    {
        var sources = Directory.GetFiles(Path.Combine(RepositoryRoot(), "Wilco.Api", "Mcp"), "*.cs", SearchOption.AllDirectories).Select(File.ReadAllText).ToList();
        var missing = new List<string>();
        foreach (var method in typeof(McpMirrorAttribute).Assembly.GetTypes().SelectMany(t => t.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)))
        {
            if (method.GetCustomAttribute<McpMirrorAttribute>() is not { } mirror || method.GetCustomAttribute<McpServerToolAttribute>()?.Name is not { } tool
                || mirror.Controller.GetMethods().FirstOrDefault(m => m.Name == mirror.Action)?.GetCustomAttribute<Wilco.Api.Auth.FunctionAttribute>() is not { Check: Wilco.Api.Auth.FunctionCheck.Node, OsdRoute: null })
                continue;
            var body = sources.Select(s => Regex.Match(s, $@"Task<string> {method.Name}\((.*?)(\[McpServerTool|\n    private |\z)", RegexOptions.Singleline))
                .FirstOrDefault(m => m.Success)?.Groups[1].Value ?? "";
            if (body.Contains("ReadDatacenterAsync(", StringComparison.Ordinal) && !body.Contains("ct, node", StringComparison.Ordinal)
                // Writes: tool check (CheckedAsync, ToolsDatacenterAsync) without the node; NodeStepAsync always passes it.
                || body.Contains("CheckedAsync(", StringComparison.Ordinal) && !body.Contains("ct, node.Trim())", StringComparison.Ordinal)
                || body.Contains("ToolsDatacenterAsync(", StringComparison.Ordinal) && !body.Contains("node: ", StringComparison.Ordinal))
                missing.Add(tool);
        }

        Assert.That(missing.Except(_NodeCheckedOnTheWholeDatacenter), Is.Empty, "outil dont le contrôle ne reçoit pas le nœud");
        Assert.That(_NodeCheckedOnTheWholeDatacenter.Except(missing), Is.Empty, "ligne devenue inutile");
    }

    private static string Body(IEnumerable<string> sources, string controller, string action)
    {
        foreach (var source in sources.Where(s => s.Contains("class " + controller, StringComparison.Ordinal)))
        {
            var start = Regex.Match(source, $@"^    public [^\n]* {action}\(", RegexOptions.Multiline);
            if (!start.Success)
                continue;
            var rest = source[(start.Index + start.Length)..];
            var end = MemberStart().Match(rest);
            return end.Success ? rest[..end.Index] : rest;
        }

        return "";
    }
}
