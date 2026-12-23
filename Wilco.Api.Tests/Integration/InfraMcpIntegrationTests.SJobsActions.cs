using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Models;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     MCP tools of the action scheduler and of job steps. On a test datacenter the tool acts (or returns the service's refusal,
///     like the API); in production creating a schedule or retrying a step returns the arming link; without the right, or on an unknown job,
///     refusal audited; deleting a schedule without its retyped name is refused before any call.
/// </summary>
public sealed partial class InfraMcpIntegrationTests
{
    [Test]
    public async Task ActionPlannerWrites_WhenAllowedOrNot_ShouldActOrRefuseAndAudit()
    {
        await using var mcp = await ConnectAsync(_Token);
        await using var reader = await ConnectAsync(_ReaderToken);
        var vm = (await GuestsAsync(null))[^1];
        string Schedule(string name) => $$$"""{"name":"{{{name}}}","vmIds":[{{{vm.VmId}}}],"steps":[{"kind":"Reboot"}],"when":{"repeat":"Daily","time":"03:00:00"}}""";

        var created = await TextAsync(mcp, "create_planner", new() { ["datacenter"] = _Test.Id, ["schedule"] = Schedule("Nuit MCP") });
        var id = int.Parse(ScheduleId().Match(created).Groups[1].Value, CultureInfo.InvariantCulture);
        var updated = await TextAsync(mcp, "update_planner", new() { ["id"] = id, ["schedule"] = Schedule("Nuit MCP 2") });
        var paused = await TextAsync(mcp, "pause_planner", new() { ["id"] = id });
        var resumed = await TextAsync(mcp, "resume_planner", new() { ["id"] = id });
        var asked = await TextAsync(mcp, "create_planner", new() { ["datacenter"] = _Production.Id, ["schedule"] = Schedule("Nuit prod") });
        var request = await PendingAsync(_Production.Id);
        var refused = await reader.CallToolAsync("create_planner", new Dictionary<string, object?> { ["datacenter"] = _Test.Id, ["schedule"] = Schedule("Lecteur") });
        await RefuseAsync(_Production.Id, request.Id);
        var unknown = await mcp.CallToolAsync("pause_planner", new Dictionary<string, object?> { ["id"] = 999999 });

        var audit = await AuditAsync();
        Assert.Multiple(() =>
        {
            Assert.That(created, Does.StartWith("Programmation « Nuit MCP » créée"));
            Assert.That(updated, Does.StartWith("Programmation « Nuit MCP 2 » modifiée"));
            Assert.That(paused, Does.Contain("en pause"));
            Assert.That(resumed, Does.Contain("reprise"));
            Assert.That(audit.Any(a => a.Action == AuditActions.ActionScheduleUpdate && a.DatacenterId == _Test.Id), Is.True, "audité comme l'écran");
            Assert.That(asked, Does.StartWith("Rien n'est fait").And.Contain($"/arming/{_Production.Id}/{request.Id}"), "créer en production demande l'armement");
            Assert.That(request.Gestures, Is.EqualTo(global::Entities.Services.TokenArmingRules.PlannerCreate));
            Assert.That(refused.IsError, Is.True);
            Assert.That(unknown.IsError, Is.True);
            Assert.That(audit.Count(a => a.Action == AuditActions.AccessDenied && a.EntityId is "MCP create_planner" or "MCP pause_planner"), Is.GreaterThanOrEqualTo(2),
                "refus et programmation inconnue tracés");
        });
    }

    [Test]
    public async Task CallTool_WhenAMemberOrAListItemIsNull_ShouldRefuseTheParameterAndTraceIt()
    {
        // A null member or element ended in "Erreur inattendue", without a trace.
        await using var mcp = await ConnectAsync(_Token);
        var vm = (await GuestsAsync(null))[^1];

        var schedule = await mcp.CallToolAsync("create_planner", new Dictionary<string, object?> { ["datacenter"] = _Test.Id, ["schedule"] = """{"name":null}""" });
        var item = await mcp.CallToolAsync("update_guest_container_options",
            new Dictionary<string, object?> { ["datacenter"] = _Test.Id, ["vmId"] = vm.VmId, ["features"] = new string?[] { null } });

        var audit = await AuditAsync();
        Assert.Multiple(() =>
        {
            Assert.That(schedule.IsError, Is.True);
            Assert.That(Text(schedule), Does.StartWith("Programmation illisible"));
            Assert.That(item.IsError, Is.True);
            Assert.That(Text(item), Does.Contain("update_guest_container_options").And.Not.Contain("Erreur inattendue"));
            Assert.That(audit.Any(a => a.Action == AuditActions.ParameterRefused && a.EntityId == "MCP create_planner"), Is.True, "programmation illisible tracée");
            Assert.That(audit.Any(a => a.Action == AuditActions.ParameterRefused && a.EntityId == "MCP update_guest_container_options"), Is.True, "élément null tracé");
        });
    }

    [Test]
    public async Task ActionPlannerDestructive_WhenConfirmNameIsWrongOrMissing_ShouldRefuseBeforeAnyCall()
    {
        await using var mcp = await ConnectAsync(_Token);
        var vm = (await GuestsAsync(null))[^1];
        var schedule = $$$"""{"name":"A garder","vmIds":[{{{vm.VmId}}}],"steps":[{"kind":"Reboot"}],"when":{"repeat":"Daily","time":"04:00:00"}}""";
        var created = await TextAsync(mcp, "create_planner", new() { ["datacenter"] = _Test.Id, ["schedule"] = schedule });
        var id = int.Parse(ScheduleId().Match(created).Groups[1].Value, CultureInfo.InvariantCulture);

        var wrong = await mcp.CallToolAsync("delete_planner", new Dictionary<string, object?> { ["id"] = id, ["confirmName"] = "pas-elle" });
        var missing = await mcp.CallToolAsync("delete_planner", new Dictionary<string, object?> { ["id"] = id });
        var kept = await _Factory.Services.GetRequiredService<IActionPlannerService>().GetAsync(id, CancellationToken.None);
        var deleted = await TextAsync(mcp, "delete_planner", new() { ["id"] = id, ["confirmName"] = "a garder" });

        Assert.Multiple(() =>
        {
            Assert.That(wrong.IsError, Is.True);
            Assert.That(Text(wrong), Does.Contain("Non confirmé").And.Contain("A garder"));
            Assert.That(missing.IsError, Is.True);
            Assert.That(Text(missing), Does.Contain("confirmName"));
            Assert.That(kept.Name, Is.EqualTo("A garder"), "la programmation reste");
            Assert.That(deleted, Does.Contain("supprimée"), "le nom recopié (casse ignorée) supprime");
        });
    }

    [Test]
    public async Task JobActionsWrites_WhenTestDatacenterProductionOrNoRight_ShouldActAskTheLinkOrRefuseAndAudit()
    {
        await using var mcp = await ConnectAsync(_Token);
        await using var reader = await ConnectAsync(_ReaderToken);
        var runner = _Factory.Services.GetRequiredService<IJobRunner>();
        var inventory = _Factory.Services.GetRequiredService<IInventoryService>();
        async Task<JobDto> FailedAsync(string datacenterId)
        {
            var record = await inventory.GetDatacenterAsync(datacenterId, CancellationToken.None);
            // Production: the job is started under an approval for the duration of the launch, as by an armed tool.
            using var armed = _Factory.Services.GetRequiredService<IArmingService>().EnterToolGrant(AppUser.System.ArmingId, record, DateTimeOffset.UtcNow.AddMinutes(5));
            var job = await runner.StartAsync("mcp-jobs", "Job raté", record, AppUser.System,
                [new JobStep("raté", _ => throw new InvalidOperationException("raté"))], 1);
            Assert.That(await UntilAsync(async () => (await runner.GetAsync(job.Id, CancellationToken.None))?.IsFinished == true), Is.True);
            return (await runner.GetAsync(job.Id, CancellationToken.None))!;
        }

        var test = await FailedAsync(_Test.Id);
        var production = await FailedAsync(_Production.Id);
        Dictionary<string, object?> Step(JobDto job) => new() { ["id"] = job.Id, ["index"] = job.Steps[0].Index };

        // Test datacenter: the tool goes up to the service, which refuses like the API (step with no lost task: nothing to retry).
        var acted = await mcp.CallToolAsync("retry_job_step", Step(test));
        var asked = await TextAsync(mcp, "retry_job_step", Step(production));
        var request = await PendingAsync(_Production.Id);
        var refused = await reader.CallToolAsync("retry_job_step", Step(test));
        await RefuseAsync(_Production.Id, request.Id);
        var unknown = await mcp.CallToolAsync("continue_job", new Dictionary<string, object?> { ["id"] = "job-inconnu" });

        var audit = await AuditAsync();
        Assert.Multiple(() =>
        {
            Assert.That(Text(acted), Does.Contain(global::Entities.Resources.Messages.Jobs_Retry_NotPossible));
            Assert.That(asked, Does.StartWith("Rien n'est fait").And.Contain($"/arming/{_Production.Id}/{request.Id}"), "job d'un autre en production : l'armement");
            Assert.That(request.Gestures, Is.EqualTo(global::Entities.Services.TokenArmingRules.JobRetryStep));
            Assert.That(refused.IsError, Is.True);
            Assert.That(Text(refused), Does.Contain("Droit manquant"));
            Assert.That(unknown.IsError, Is.True);
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP retry_job_step"), Is.True, "refus audité");
            Assert.That(audit.Any(a => a.Action is AuditActions.AccessDenied or AuditActions.ParameterRefused && a.EntityId == "MCP continue_job"), Is.True, "job inconnu tracé");
        });
    }

    [GeneratedRegex(@"\(id (\d+)\)")]
    private static partial Regex ScheduleId();
}
