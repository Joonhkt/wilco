using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     What a key changes in the application around a production (connection of a datacenter or a PBS, maintenance key, default team keys, jobs,
///     schedules, notifications) needs a person: the tool returns the link and nothing changes; called over the API, the same action is refused.
/// </summary>
public sealed partial class InfraMcpIntegrationTests
{
    [Test]
    public async Task ApplicationWrites_WhenAKeyTouchesAProductionDatacenter_ShouldAskThePersonFirst()
    {
        await using var mcp = await ConnectAsync(_Token);
        var dc = (await (await _Client.PostAsJsonAsync("/api/datacenters", ApiFactory.FakeDatacenter() with { Name = "DC approuve" }, ApiFactory.Json))
            .Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json))!.Data!;

        var renamed = await TextAsync(mcp, "update_datacenter", new() { ["datacenter"] = dc.Id, ["description"] = "sans accord" });
        var connection = await TextAsync(mcp, "update_datacenter", new() { ["datacenter"] = dc.Id, ["tokenSecret"] = ApiFactory.FakeSecret });
        var connectionRequest = await PendingAsync(dc.Id);
        var deleted = await TextAsync(mcp, "delete_datacenter", new() { ["datacenter"] = dc.Id, ["confirmName"] = dc.Name });
        var deleteRequest = await PendingAsync(dc.Id);
        var still = await _Client.GetAsync($"/api/datacenters/{dc.Id}");
        await DecideAsync(dc.Id, deleteRequest.Id);
        var after = await TextAsync(mcp, "delete_datacenter", new() { ["datacenter"] = dc.Id, ["confirmName"] = dc.Name });
        var gone = await _Client.GetAsync($"/api/datacenters/{dc.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(renamed, Does.Not.StartWith("Rien n'est fait"), "nom, description, couleur : sans accord");
            Assert.That(connection, Does.StartWith("Rien n'est fait"));
            Assert.That(connectionRequest.VmNames, Does.StartWith(dc.Name).And.Not.Contain(ApiFactory.FakeSecret));
            Assert.That(deleted, Does.StartWith("Rien n'est fait"));
            Assert.That(deleteRequest.VmNames, Is.EqualTo(dc.Name));
            Assert.That(still.IsSuccessStatusCode, Is.True, "rien n'est retiré avant l'accord");
            Assert.That(after, Does.Contain(dc.Name).And.Not.StartWith("Rien n'est fait"), "après l'accord");
            Assert.That(gone.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        });
    }

    [Test]
    public async Task ApplicationWrites_WhenAKeyTouchesAProductionPbs_ShouldAskThePersonFirst()
    {
        await using var mcp = await ConnectAsync(_Token);
        var pbs = await PbsAsync("PBS approuve", DatacenterProtection.Production);

        var connection = await TextAsync(mcp, "update_pbs", new() { ["id"] = pbs.Id, ["tokenSecret"] = ApiFactory.FakeSecret });
        var deleted = await TextAsync(mcp, "delete_pbs", new() { ["id"] = pbs.Id, ["confirmName"] = pbs.Name });
        var request = await PendingAsync(pbs.Id);
        var still = await _Client.GetAsync($"/api/pbs/{pbs.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(connection, Does.StartWith("Rien n'est fait"));
            Assert.That(deleted, Does.StartWith("Rien n'est fait"));
            Assert.That(request is { TargetKind: TokenArmingTarget.Pbs, VmNames: "PBS approuve" }, Is.True);
            Assert.That(still.IsSuccessStatusCode, Is.True);
        });
        (await _Client.DeleteAsync($"/api/pbs/{pbs.Id}")).EnsureSuccessStatusCode();
    }

    [Test]
    public async Task ApplicationWrites_WhenAKeyTouchesTheSharedSshKeys_ShouldAskThePersonFirst()
    {
        await using var mcp = await ConnectAsync(_Token);
        await _Client.PostAsync("/api/node-ssh/key", null);
        var fingerprint = (await _Client.GetDataAsync<NodeSshStatusDto>("/api/node-ssh")).Fingerprint!;
        const string line = "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIDIxMjM0NTY3ODkwMTIzNDU2Nzg5MDEyMzQ1Njc4OTAx equipe-accord";

        var asked = await TextAsync(mcp, "delete_node_ssh_key", new() { ["confirmName"] = fingerprint });
        var kept = await _Client.GetDataAsync<NodeSshStatusDto>("/api/node-ssh");
        var addedByDefault = await TextAsync(mcp, "add_cloud_init_key", new() { ["line"] = line });
        var addedOnly = await TextAsync(mcp, "add_cloud_init_key", new() { ["line"] = line, ["isDefault"] = false });
        var key = (await _Client.GetDataAsync<IReadOnlyList<CloudInitTeamKeyDto>>("/api/cloudinit/keys")).Single(k => k.Name == "equipe-accord");
        var ticked = await TextAsync(mcp, "set_cloud_init_key_default", new() { ["id"] = key.Id, ["value"] = true });
        var after = (await _Client.GetDataAsync<IReadOnlyList<CloudInitTeamKeyDto>>("/api/cloudinit/keys")).Single(k => k.Name == "equipe-accord");
        var byApi = await BearerClient().PutAsync($"/api/cloudinit/keys/{key.Id}/default?value=true", null);
        var deletedByApi = await BearerClient().DeleteAsync("/api/node-ssh/key");

        Assert.Multiple(() =>
        {
            Assert.That(asked, Does.StartWith("Rien n'est fait"));
            Assert.That(kept.HasKey, Is.True);
            Assert.That(addedByDefault, Does.StartWith("Rien n'est fait"), "une clé cochée d'avance entre dans chaque nouvelle VM");
            Assert.That(addedOnly, Does.Not.StartWith("Rien n'est fait"));
            Assert.That(ticked, Does.StartWith("Rien n'est fait"));
            Assert.That(after.Default, Is.False);
            Assert.That(byApi.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(deletedByApi.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        });
        (await _Client.DeleteAsync($"/api/cloudinit/keys/{key.Id}")).EnsureSuccessStatusCode();
        (await _Client.DeleteAsync("/api/node-ssh/key")).EnsureSuccessStatusCode();
    }

    [Test]
    public async Task ApplicationWrites_WhenAKeyTouchesAProductionJobScheduleOrSilence_ShouldAskThePersonFirst()
    {
        await using var mcp = await ConnectAsync(_Token);
        var vm = (await GuestsAsync("running"))[^1];
        var record = await _Factory.Services.GetRequiredService<IInventoryService>().GetDatacenterAsync(_Production.Id, CancellationToken.None);
        var hold = new TaskCompletionSource();
        JobDto job;
        using (_Factory.Services.GetRequiredService<IArmingService>().EnterToolGrant(AppUser.System.ArmingId, record, DateTimeOffset.UtcNow.AddMinutes(5)))
        {
            job = await _Factory.Services.GetRequiredService<IJobRunner>().StartAsync("mcp-accord", "Job de prod", record, AppUser.System,
                [new JobStep("tenue", async _ => { await hold.Task; return (string?)null; }), new JobStep("suite", _ => Task.FromResult<string?>(null))], 1);
        }

        var schedule = $$$"""{"name":"Nuit accord","vmIds":[{{{vm.VmId}}}],"steps":[{"kind":"Reboot"}],"when":{"repeat":"Daily","time":"05:00:00"}}""";
        var planned = int.Parse(ScheduleId().Match(await TextAsync(mcp, "create_planner", On(_Test, ("schedule", schedule)))).Groups[1].Value, CultureInfo.InvariantCulture);
        await using (var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync())
        {
            await db.ActionSchedules.Where(s => s.Id == planned).ExecuteUpdateAsync(s => s.SetProperty(x => x.DatacenterId, _Production.Id)
                .SetProperty(x => x.Protection, DatacenterProtection.Production));
            db.ScheduledMaintenances.Add(new ScheduledMaintenanceRow
            {
                DatacenterId = _Production.Id, Node = vm.Node, Title = "accord", RequestJson = "{}", RunAt = DateTimeOffset.UtcNow.AddDays(1), CreatedAt = DateTimeOffset.UtcNow,
                Protection = DatacenterProtection.Production, UserId = "u", UserEmail = "u@example.com", UserRolesJson = "[]", AccessJson = "{}"
            });
            await db.SaveChangesAsync();
        }

        var maintenance = await (await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync()).ScheduledMaintenances
            .Where(m => m.Title == "accord").Select(m => m.Id).SingleAsync();
        using var api = BearerClient();
        var answers = new Dictionary<string, string>
        {
            ["cancel_job"] = await TextAsync(mcp, "cancel_job", new() { ["id"] = job.Id }),
            ["pause_planner"] = await TextAsync(mcp, "pause_planner", new() { ["id"] = planned }),
            ["resume_planner"] = await TextAsync(mcp, "resume_planner", new() { ["id"] = planned }),
            ["delete_planner"] = await TextAsync(mcp, "delete_planner", new() { ["id"] = planned, ["confirmName"] = "Nuit accord" }),
            ["cancel_maintenance_schedule"] = await TextAsync(mcp, "cancel_maintenance_schedule", new() { ["id"] = maintenance }),
            ["set_notification_silence"] = await TextAsync(mcp, "set_notification_silence", On(_Production, ("choice", "OneHour")))
        };
        var statuses = new[]
        {
            (await api.PostAsync($"/api/jobs/{job.Id}/cancel", null)).StatusCode,
            (await api.PostAsync($"/api/action-planner/{planned}/resume", null)).StatusCode,
            (await api.DeleteAsync($"/api/action-planner/{planned}")).StatusCode,
            (await api.DeleteAsync($"/api/maintenance/scheduled/{maintenance}")).StatusCode,
            (await api.PutAsJsonAsync($"/api/datacenters/{_Production.Id}/notifications-silence", new NotificationSilenceRequest { Choice = NotificationSilenceChoice.OneHour },
                ApiFactory.Json)).StatusCode,
            (await api.DeleteAsync($"/api/datacenters/{_Production.Id}")).StatusCode
        };
        var running = await _Factory.Services.GetRequiredService<IJobRunner>().GetAsync(job.Id, CancellationToken.None);
        var schedules = await _Factory.Services.GetRequiredService<IActionPlannerService>().GetAsync(planned, CancellationToken.None);
        var silence = await _Client.GetDataAsync<NotificationSilenceDto>($"/api/datacenters/{_Production.Id}/notifications-silence");
        hold.SetResult();

        Assert.Multiple(() =>
        {
            Assert.That(answers.Where(a => !a.Value.StartsWith("Rien n'est fait", StringComparison.Ordinal)).Select(a => a.Key), Is.EqualTo(new[] { "pause_planner" }),
                string.Join("\n", answers.Values));
            Assert.That(statuses, Is.All.EqualTo(HttpStatusCode.Forbidden), string.Join(", ", statuses));
            Assert.That(running!.CancelRequested, Is.False);
            Assert.That(schedules.Active, Is.False);
            Assert.That(silence.Until, Is.Null);
        });
        // The person signed in does it as before.
        (await _Client.DeleteAsync($"/api/action-planner/{planned}")).EnsureSuccessStatusCode();
        (await _Client.DeleteAsync($"/api/maintenance/scheduled/{maintenance}")).EnsureSuccessStatusCode();
    }

    [Test]
    public async Task ForgetDockerHost_WhenAKeyDoesItOnProduction_ShouldAskThePersonFirst()
    {
        await using var mcp = await ConnectAsync(_Token);
        var vm = (await GuestsAsync("running"))[^1];

        var asked = await mcp.CallToolAsync("forget_docker_host", On(_Production, ("vmId", vm.VmId), ("confirmName", vm.Name)));
        var byApi = await BearerClient().DeleteAsync($"/api/datacenters/{_Production.Id}/guests/{vm.VmId}/docker");

        Assert.Multiple(() =>
        {
            Assert.That(Text(asked), Does.StartWith("Rien n'est fait").And.Contain($"/arming/{_Production.Id}/"));
            Assert.That(byApi.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        });
    }

    [Test]
    public async Task AiConversations_WhenTheKeyIsLimitedToAGroup_ShouldShowOnlyThoseAboutItsVms()
    {
        var vms = await GuestsAsync(null);
        var (inside, outside) = (vms[0], vms[1]);
        var group = await _Client.PostDataAsync<ObjectGroupDto>("/api/rights/objects/groups", new ObjectGroupUpsertRequest
        {
            Name = "conversations",
            Members = [new ObjectGroupMemberDto { Type = ObjectMemberType.Vm, Id = AccessRules.VmScopeId(_Test.Id, inside.VmId), Label = inside.Name }]
        });
        var limited = (await _Client.PostDataAsync<ApiTokenCreatedDto>("/api/me/tokens",
            new ApiTokenCreateRequest { Name = "groupe", Days = 7, Scope = ApiTokenScopes.WriteAll, Perimeter = [group.Id] })).Token;
        string owner;
        await using (var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync())
            owner = await db.ApiTokens.Where(t => t.Name == "groupe").Select(t => t.OwnerId).SingleAsync();
        var mine = await ConversationAsync(owner, "Sujet du groupe", _Test.Id, inside.VmId);
        var other = await ConversationAsync(owner, "Sujet ailleurs", _Test.Id, outside.VmId);
        var general = await ConversationAsync(owner, "Sujet sans VM", null, null);

        await using var mcp = await ConnectAsync(limited);
        await using var full = await ConnectAsync(_Token);
        var listed = await TextAsync(mcp, "list_ai_conversations", []);
        var read = await mcp.CallToolAsync("get_ai_conversation", new Dictionary<string, object?> { ["id"] = mine });
        var refused = await mcp.CallToolAsync("get_ai_conversation", new Dictionary<string, object?> { ["id"] = other });
        var refusedGeneral = await mcp.CallToolAsync("get_ai_conversation", new Dictionary<string, object?> { ["id"] = general });
        using var api = BearerClient(limited);
        var byApi = await api.GetAsync($"/api/ai/conversations/{other}");
        var deletedByApi = await api.DeleteAsync($"/api/ai/conversations/{other}");
        var everything = await TextAsync(full, "list_ai_conversations", []);

        Assert.Multiple(() =>
        {
            Assert.That(listed, Does.Contain("Sujet du groupe").And.Not.Contain("Sujet ailleurs").And.Not.Contain("Sujet sans VM"));
            Assert.That(read.IsError, Is.Not.True);
            Assert.That(refused.IsError, Is.True);
            Assert.That(refusedGeneral.IsError, Is.True);
            Assert.That(byApi.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(deletedByApi.StatusCode, Is.Not.EqualTo(HttpStatusCode.OK));
            Assert.That(everything, Does.Contain("Sujet ailleurs").And.Contain("Sujet sans VM"), "clé sans groupe : toutes");
        });
    }

    private async Task<long> ConversationAsync(string owner, string subject, string? datacenterId, int? vmId)
    {
        await using var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
        var row = new AiConversationRow
        {
            OwnerId = owner, CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow, Subject = subject, Sent = "Vérification", Actions = "",
            Rounds = "[{\"text\":\"Réponse.\",\"solutions\":[]}]", TargetDatacenterId = datacenterId, TargetVmId = vmId
        };
        db.AiConversations.Add(row);
        await db.SaveChangesAsync();
        return row.Id;
    }

    /// <summary>The API called with a key (the full one by default).</summary>
    private HttpClient BearerClient(string? token = null)
    {
        var client = _Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token ?? _Token);
        return client;
    }
}
