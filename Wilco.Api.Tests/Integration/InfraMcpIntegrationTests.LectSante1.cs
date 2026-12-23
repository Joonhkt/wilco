namespace Wilco.Api.Tests.Integration;

/// <summary>MCP reads of health, audit, load and steering, against the fake Proxmox: a short text like the API, never an error.</summary>
public sealed partial class InfraMcpIntegrationTests
{
    [Test]
    public async Task Sante1Reads_WhenTheTokenReads_ShouldAnswerShortLinesLikeTheApi()
    {
        await using var mcp = await ConnectAsync(_Token);
        var vm = (await GuestsAsync("running")).First();
        var dc = new Dictionary<string, object?> { ["datacenter"] = _Test.Id };

        var answers = new Dictionary<string, string>();
        foreach (var (tool, args) in new (string, Dictionary<string, object?>)[]
                 {
                     ("get_audit", new() { ["limit"] = 5 }), ("get_audit_datacenters", []), ("get_audit_summary", []), ("export_audit", new() { ["limit"] = 5 }),
                     ("get_health_status", []), ("get_health_history", []), ("get_health_decisions", []), ("refresh_health", new() { ["limit"] = 5 }),
                     ("refresh_health_target", new() { ["target"] = _Test.Id, ["limit"] = 5 }), ("get_health_migrations", dc),
                     ("get_health_replication_plan", new() { ["datacenter"] = _Test.Id, ["vmIds"] = new[] { vm.VmId } }),
                     ("get_load_report", new() { ["datacenter"] = _Test.Id, ["timeframe"] = "day", ["limit"] = 5 }), ("get_load_report_eta", []), ("get_load_report_progress", []),
                     ("get_load_report_raw", new() { ["datacenter"] = _Test.Id, ["timeframe"] = "day" }), ("get_pilotage", new() { ["limit"] = 5 }),
                     ("get_report_history_runs", new() { ["kind"] = "Backups" }), ("get_report_history_vulnerabilities", [])
                 })
            answers[tool] = await TextAsync(mcp, tool, args);

        Assert.Multiple(() =>
        {
            Assert.That(answers["get_load_report"], Does.Contain(_Test.Name));
            Assert.That(answers.Values, Has.All.Not.Contain("An error occurred"));
        });
    }

    [Test]
    public async Task ExportAudit_WhenTheTokenReads_ShouldLeaveAnAuditLineLikeTheApiExport()
    {
        await using var mcp = await ConnectAsync(_Token);

        var csv = await TextAsync(mcp, "export_audit", new() { ["limit"] = 5 });
        var after = await TextAsync(mcp, "get_audit", new() { ["limit"] = 20 });

        Assert.Multiple(() =>
        {
            Assert.That(csv, Does.Contain(";"));
            Assert.That(after, Is.Not.Empty.And.Not.Contain("An error occurred"));
        });
    }

    [Test]
    public async Task Sante1Tools_WhenTheTokenOwnerLacksTheRoleOfTheAction_ShouldNotListThem()
    {
        await using var reader = await ConnectAsync(_ReaderToken);
        await using var full = await ConnectAsync(_Token);

        var read = (await reader.ListToolsAsync()).Select(t => t.Name).ToList();
        var all = (await full.ListToolsAsync()).Select(t => t.Name).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(all, Does.Contain("get_audit").And.Contain("get_load_report").And.Contain("get_pilotage").And.Contain("get_health_migrations"));
            Assert.That(read, Does.Not.Contain("get_health_migrations"), "relancer une migration : rôle de migration des VM");
        });
    }
}
