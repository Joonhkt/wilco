using System.Globalization;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Services;
using Entities.Resources;
using Entities.Settings;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Qualification R18 (V14A breakage): cluster without Ceph (seed 2, 5 nodes), a node already offline BEFORE the plan, maintenance of
///     another node, container without a card stopped on "Retry" after the window without marker. The maintenance gate (ConfirmShownAsync)
///     records the offline nodes: the node down since the plan is skipped, the unchanged container shuts down without "not proven" or an "empty
///     node" question. Control: no offline node. Node lost after the plan: QualifR17MaintenanceIntegrationTests (still refused).
/// </summary>
[TestFixture]
public sealed class QualifR18MaintenanceIntegrationTests
{
    [TestCase(false)]
    [TestCase(true)]
    public async Task HarmlessStop_WhenAnotherNodeWasOfflineBeforeThePlan_ShouldStopTheUnchangedCtOnRetry(bool offlineFromPlan)
    {
        await using var factory = new ApiFactory();
        await factory.InitializeFakePveAsync(o => o with { CephFlags = [], CephRecovery = TimeSpan.Zero, NodeCount = 5, Seed = 2 });
        await using var api = factory.WithClock(new ScalableTimeProvider { Speed = 5 });
        using var client = api.CreateClient();
        using var pve = factory.CreateFakePveClient();
        (await client.PutAsJsonAsync($"/api/settings/{MaintenanceSettings.PollSeconds.Key}", new SettingUpdateRequest { Value = "1" }, ApiFactory.Json)).Dispose();
        (await client.PutAsJsonAsync($"/api/settings/{OperationsSettings.IdentityNoMarkerSeconds.Key}", new SettingUpdateRequest { Value = "10" }, ApiFactory.Json)).Dispose();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);
        Task<DashboardDto> DashAsync() => client.GetDataAsync<DashboardDto>($"/api/dashboard?datacenterId={dc.Id}");

        var dash = await DashAsync();
        var chosen = dash.Guests.First(g => g is { IsRunning: true, Type: GuestType.Lxc });
        var node = chosen.Node;
        var other = dash.Guests.Select(g => g.Node).Concat(dash.Nodes.Select(n => n.Name)).Distinct().Last(n => n != node);
        var vmId = chosen.VmId.ToString(CultureInfo.InvariantCulture);
        using (var put = new FormUrlEncodedContent(new Dictionary<string, string> { ["delete"] = "net0" }))
            (await pve.PutAsync($"api2/json/nodes/{node}/lxc/{vmId}/config", put)).EnsureSuccessStatusCode();
        if (offlineFromPlan)
        {
            // Failure of the day before: node down and seen offline by wilco before the plan.
            factory.FakePveState.PowerOff(other);
            for (var i = 0; i < 60 && (await DashAsync()).Nodes.Any(n => n.Name == other && n.Online); i++)
                await Task.Delay(500);
            Assert.That((await DashAsync()).Nodes.Any(n => n.Name == other && n.Online), Is.False, $"{other} vu hors ligne avant le plan");
        }

        factory.FakePveState.FailPower(chosen.VmId, shutdowns: 2, stops: 1);
        var started = (await (await client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/maintenance/{node}", new MaintenanceRequest
        {
            Operations = MaintenanceOperations.Evacuate | MaintenanceOperations.Update | MaintenanceOperations.Return, ShutdownVmIds = [chosen.VmId]
        }, ApiFactory.Json)).Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!;
        Assert.That(started.Success, Is.True, started.Error?.Message);
        var job = started.Data!.Id;
        var waiting = await client.WaitJobAsync(job, 150, j => j.IsFinished || j.Steps.Any(s => s is { State: JobState.Waiting, Manual: not null }));
        var asked = waiting.Steps.First(s => s is { State: JobState.Waiting, Manual: not null });
        await Task.Delay(4000);
        (await client.PostAsJsonAsync($"/api/jobs/{job}/steps/{asked.Index}/manual",
            new JobManualRequest { Resolution = JobManualResolution.Done, Choice = GuestStopRules.Retry }, ApiFactory.Json)).EnsureSuccessStatusCode();
        // Waited until the outcome of the "empty node" check (step following the shutdown): the manual question "Update" that follows
        // (no maintenance key on the fake Proxmox) is legitimate and does not count; only the question of this check fails the test.
        // Label written by the API in the person's language (fr or en), whatever the culture of the test process.
        var emptyLabels = new[] { "fr", "en" }.Select(c => string.Format(CultureInfo.InvariantCulture,
            Messages.ResourceManager.GetString(nameof(Messages.Maintenance_Step_Empty), CultureInfo.GetCultureInfo(c))!, node)).ToHashSet();
        bool IsEmptyCheck(JobStepDto s) => emptyLabels.Contains(s.Label);
        var after = await client.WaitJobAsync(job, 150, j => j.IsFinished || j.Phases.Any(p => p.AwaitingDecision)
                                                            || j.Steps.FirstOrDefault(IsEmptyCheck) is { State: not (JobState.Pending or JobState.Running) });
        var step = after.Steps.Single(s => s.Index == asked.Index);
        var empty = after.Steps.FirstOrDefault(IsEmptyCheck);
        var status = await pve.GetStringAsync($"api2/json/nodes/{node}/lxc/{vmId}/status/current");
        Assert.Multiple(() =>
        {
            Assert.That(status, Does.Contain("\"stopped\""), $"{other} hors ligne dès le plan : sauté, le conteneur inchangé s'éteint ({step.State} : {step.Message})");
            Assert.That(step.Message ?? "", Does.Not.Contain("non prouvée"));
            Assert.That(empty is { State: JobState.Ok, Manual: null }, Is.True, $"aucune question « nœud vide » de plus ({empty?.State} : {empty?.Message} {empty?.Manual?.Instruction})");
        });
    }
}
