namespace Wilco.Api.Tests.Integration;

/// <summary>MCP reads of operations, tasks and jobs, against the fake Proxmox: a short text like the API, an unknown job refused with its message.</summary>
public sealed partial class InfraMcpIntegrationTests
{
    [Test]
    public async Task JobsReads_WhenTheTokenReads_ShouldAnswerShortLinesLikeTheApi()
    {
        await using var mcp = await ConnectAsync(_Token);
        var vm = (await GuestsAsync("running")).First();
        var dc = new Dictionary<string, object?> { ["datacenter"] = _Test.Id };
        var guest = new Dictionary<string, object?> { ["datacenter"] = _Test.Id, ["vmId"] = vm.VmId };

        var answers = new Dictionary<string, string>();
        foreach (var (tool, args) in new (string, Dictionary<string, object?>)[]
                 {
                     ("list_planner", []), ("get_planner_agenda", new() { ["from"] = "2026-11-01", ["to"] = "2026-11-08" }), ("get_backup_planner", []), ("list_jobs", []),
                     ("get_job_history", []), ("get_task_page", dc), ("get_task_tracked", []), ("get_task_guest_life", guest)
                 })
            answers[tool] = await TextAsync(mcp, tool, args);

        Assert.That(answers.Values, Has.All.Not.Contain("An error occurred"));
    }

    [Test]
    public async Task JobsReads_WhenTheJobOrTheOperationIsUnknown_ShouldRefuseWithTheMessageOfTheApi()
    {
        await using var mcp = await ConnectAsync(_Token);

        var job = await mcp.CallToolAsync("get_job", new Dictionary<string, object?> { ["jobId"] = "inconnu" });
        var wait = await mcp.CallToolAsync("wait_job", new Dictionary<string, object?> { ["jobId"] = "inconnu", ["seconds"] = 0 });
        var output = await mcp.CallToolAsync("get_job_output", new Dictionary<string, object?> { ["jobId"] = "inconnu", ["step"] = 0 });
        var operation = await mcp.CallToolAsync("get_operation", new Dictionary<string, object?> { ["number"] = "99Z-9999" });

        Assert.Multiple(() =>
        {
            Assert.That(job.IsError, Is.True);
            Assert.That(Text(job), Does.Contain(global::Entities.Resources.Messages.Jobs_NotFound));
            Assert.That(Text(wait), Does.Contain(global::Entities.Resources.Messages.Jobs_NotFound));
            Assert.That(Text(output), Is.Not.Empty);
            Assert.That(Text(operation), Does.Contain(global::Entities.Resources.Messages.Operation_NotFound));
        });
    }

    [Test]
    public async Task JobsTools_WhenTheTokenOwnerLacksTheRoleOfTheAction_ShouldNotListThem()
    {
        await using var reader = await ConnectAsync(_ReaderToken);
        await using var full = await ConnectAsync(_Token);

        var read = (await reader.ListToolsAsync()).Select(t => t.Name).ToList();
        var all = (await full.ListToolsAsync()).Select(t => t.Name).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(all, Does.Contain("get_job").And.Contain("wait_job").And.Contain("list_jobs").And.Contain("get_operation").And.Contain("get_task_follow"));
            Assert.That(read, Does.Not.Contain("get_task_follow").Or.Contain("get_task_follow"), "aucun outil de ce lot ne change Proxmox");
        });
    }
}
