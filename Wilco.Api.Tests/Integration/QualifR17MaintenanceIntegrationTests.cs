using System.Globalization;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Qualification R17 (V13A breakage), shutdown without marker of the maintenance (container without a card, unchanged) on "Retry" after the
///     window: a node that goes offline or unreachable after the plan proves nothing: left running, the step says "not proven", never
///     "is no longer the one of the maintenance"; control: all nodes reachable, the container shuts down. A node already offline at plan time
///     (skipped): GuestIdentityRulesTests.HistoryNodes_* (the maintenance of a fake Proxmox node refuses to start with OSDs out of service).
/// </summary>
[TestFixture]
public sealed class QualifR17MaintenanceIntegrationTests
{
    private sealed record Env(ApiFactory Factory, IAsyncDisposable Api, HttpClient Client, HttpClient Pve, DatacenterDto Dc) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            Pve.Dispose();
            await Api.DisposeAsync();
            await Factory.DisposeAsync();
        }

        public Task<DashboardDto> DashAsync() => Client.GetDataAsync<DashboardDto>($"/api/dashboard?datacenterId={Dc.Id}");
    }

    private enum Other
    {
        Reachable,
        OfflineAfterPlan,
        CutAfterPlan
    }

    private static async Task<Env> SetUpAsync()
    {
        var factory = new ApiFactory();
        // 5 nodes: a node down during the maintenance leaves the quorum (3 out of 5).
        await factory.InitializeFakePveAsync(o => o with { CephFlags = [], CephRecovery = TimeSpan.Zero, NodeCount = 5 });
        var api = factory.WithClock(new ScalableTimeProvider { Speed = 5 });
        var client = api.CreateClient();
        (await client.PutAsJsonAsync($"/api/settings/{MaintenanceSettings.PollSeconds.Key}", new SettingUpdateRequest { Value = "1" }, ApiFactory.Json)).Dispose();
        (await client.PutAsJsonAsync($"/api/settings/{OperationsSettings.IdentityNoMarkerSeconds.Key}", new SettingUpdateRequest { Value = "10" }, ApiFactory.Json)).Dispose();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);
        return new Env(factory, api, client, factory.CreateFakePveClient(), dc);
    }

    /// <summary>Container without a card put in maintenance, "Retry" more than 10 s (window) after the plan; shutdown step and final status.</summary>
    private static async Task<(JobStepDto Step, string Status)> RetryLateAsync(Other other)
    {
        await using var env = await SetUpAsync();
        var dash = await env.DashAsync();
        var chosen = dash.Guests.First(g => g is { IsRunning: true, Type: GuestType.Lxc });
        var node = chosen.Node;
        var otherNode = dash.Guests.Select(g => g.Node).Distinct().First(n => n != node);
        var vmId = chosen.VmId.ToString(CultureInfo.InvariantCulture);
        using (var put = new FormUrlEncodedContent(new Dictionary<string, string> { ["delete"] = "net0" }))
            (await env.Pve.PutAsync($"api2/json/nodes/{node}/lxc/{vmId}/config", put)).EnsureSuccessStatusCode();
        env.Factory.FakePveState.FailPower(chosen.VmId, shutdowns: 2, stops: 1);
        var started = (await (await env.Client.PostAsJsonAsync($"/api/datacenters/{env.Dc.Id}/maintenance/{node}", new MaintenanceRequest
        {
            Operations = MaintenanceOperations.Evacuate | MaintenanceOperations.Update | MaintenanceOperations.Return, ShutdownVmIds = [chosen.VmId]
        }, ApiFactory.Json)).Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!;
        Assert.That(started.Success, Is.True, started.Error?.Message);
        var job = started.Data!.Id;
        var waiting = await env.Client.WaitJobAsync(job, 150, j => j.IsFinished || j.Steps.Any(s => s is { State: JobState.Waiting, Manual: not null }));
        var asked = waiting.Steps.First(s => s is { State: JobState.Waiting, Manual: not null });
        await Task.Delay(4000);
        if (other == Other.OfflineAfterPlan)
            env.Factory.FakePveState.PowerOff(otherNode);
        if (other == Other.CutAfterPlan)
            env.Factory.FakePveState.CutNetwork(otherNode);
        (await env.Client.PostAsJsonAsync($"/api/jobs/{job}/steps/{asked.Index}/manual",
            new JobManualRequest { Resolution = JobManualResolution.Done, Choice = GuestStopRules.Retry }, ApiFactory.Json)).EnsureSuccessStatusCode();
        var after = await env.Client.WaitJobAsync(job, 150, j => j.IsFinished || j.Phases.Any(p => p.AwaitingDecision)
                                                                || j.Steps.Any(s => s.Index != asked.Index && s is { State: JobState.Waiting, Manual: not null })
                                                                || j.Steps.Single(s => s.Index == asked.Index).State is JobState.Ok or JobState.Warning or JobState.Error);
        var status = await env.Pve.GetStringAsync($"api2/json/nodes/{node}/lxc/{vmId}/status/current");
        env.Factory.FakePveState.CutNetwork(otherNode, false);
        return (after.Steps.Single(s => s.Index == asked.Index), status);
    }

    [Test]
    public async Task HarmlessStop_WhenEveryOtherNodeIsReachable_ShouldStopTheUnchangedCt()
    {
        var (step, status) = await RetryLateAsync(Other.Reachable);
        Assert.That(status, Does.Contain("\"stopped\""), $"conteneur inchangé, seul sur son n° : la maintenance l'éteint ({step.State} : {step.Message})");
    }

    [TestCase("OfflineAfterPlan")]
    [TestCase("CutAfterPlan")]
    public async Task HarmlessStop_WhenAnotherNodeWentAwayAfterThePlan_ShouldLeaveItRunningAndSayUnproven(string other)
    {
        var (step, status) = await RetryLateAsync(Enum.Parse<Other>(other));
        Assert.Multiple(() =>
        {
            Assert.That(status, Does.Contain("\"running\""), "historique d'un nœud perdu depuis le plan : aucune preuve, rien d'arrêté");
            Assert.That(step.Message, Does.Contain("non prouvée").And.Contain("injoignable").And.Contain("Forcer l'arrêt"));
            Assert.That(step.Message, Does.Not.Contain("n'est plus celle de la maintenance"));
        });
    }
}
