namespace Wilco.Api.Tests.Integration;

/// <summary>MCP reads of VMs and CTs, against the fake Proxmox: a short text like the API, never an unexpected error.</summary>
public sealed partial class InfraMcpIntegrationTests
{
    [Test]
    public async Task LectVmReads_WhenTheTokenReads_ShouldAnswerShortLinesLikeTheApi()
    {
        await using var mcp = await ConnectAsync(_Token);
        var vm = (await GuestsAsync("running")).First();
        var dc = new Dictionary<string, object?> { ["datacenter"] = _Test.Id };
        var node = new Dictionary<string, object?> { ["datacenter"] = _Test.Id, ["node"] = vm.Node };
        var guest = new Dictionary<string, object?> { ["datacenter"] = _Test.Id, ["vmId"] = vm.VmId };
        var guests = new Dictionary<string, object?> { ["datacenter"] = _Test.Id, ["vmIds"] = new[] { vm.VmId } };

        var answers = new Dictionary<string, string>();
        foreach (var (tool, args) in new (string, Dictionary<string, object?>)[]
                 {
                     ("get_bulk_snapshot_last_plan", guests), ("get_bulk_migration_targets", guests), ("get_node_ram_reduction", node), ("get_node_io_load", node),
                     ("get_cpu_bulk_context", dc), ("list_deleted_guests", dc), ("get_docker_overview", []), ("search_docker_containers", []), ("get_guest_services", guest),
                     ("get_guest_defender", guest), ("get_guest_addresses", guest), ("get_guest_file_systems", guest), ("get_guest_rrd", guest),
                     ("get_guest_startup", guest), ("get_guest_cpu_type", guest), ("get_guest_io_limits", guest), ("get_guest_pool_tags_options", guest),
                     ("get_guest_iso_choices", guest), ("get_guest_clone_options", guest), ("get_guest_firewall", guest), ("get_guest_firewall_log", guest),
                     ("get_guest_migration_plan", guest), ("get_guest_disk_storages", guest), ("get_guest_lock", guest), ("list_guest_pve_tasks", guest),
                     ("get_guest_network_choices", guest), ("get_guest_ha_groups", guest)
                 })
            answers[tool] = await TextAsync(mcp, tool, args);
        // A VMID still alive has "nothing to clean up": the same error answer as the API, read without failing.
        var remains = await mcp.CallToolAsync("get_guest_remains", guest);
        // Without a VNet or access to the catalog, the check and the helper scripts answer with the reason, like the API.
        var check = await mcp.CallToolAsync("check_new_vm", dc);
        var scripts = await mcp.CallToolAsync("get_new_vm_helper_scripts", dc);

        Assert.Multiple(() =>
        {
            Assert.That(answers["get_bulk_migration_targets"], Does.Contain(vm.Node));
            Assert.That(answers["get_guest_rrd"], Is.Not.Empty);
            Assert.That(Text(remains), Does.Contain(vm.VmId.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            Assert.That(Text(check) + Text(scripts), Is.Not.Empty.And.Not.Contain("An error occurred"));
            Assert.That(answers.Values, Has.All.Not.Contain("An error occurred"));
        });
    }

    [Test]
    public async Task LectVmTools_WhenTheTokenOwnerLacksTheRoleOfTheAction_ShouldNotListThem()
    {
        await using var reader = await ConnectAsync(_ReaderToken);

        var read = (await reader.ListToolsAsync()).Select(t => t.Name).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(read, Does.Contain("get_guest_addresses").And.Contain("get_docker_overview"));
            Assert.That(read, Does.Not.Contain("get_guest_clone_options"), "création de VM : rôle de création");
            Assert.That(read, Does.Not.Contain("get_guest_iso_choices"), "configuration : rôle de configuration des VM");
        });
    }
}
