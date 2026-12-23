using System.Globalization;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Qualification R12 (V10A breakage): the maintenance has to shut down a VM that does not stop; while the question "Retry /
///     Leave it running" is waiting, the VM is deleted and another machine is created and started under its number. On "Retry", the identity
///     gate taken at plan time refuses the shutdown: the other machine stays on, is not powered back on or touched on return, the step says so.
/// </summary>
[TestFixture]
public sealed class QualifR12MaintenanceIntegrationTests
{
    private const string Node = "pve-node-03";

    [Test]
    public async Task MaintenanceShutdown_WhenTheVmIsRecreatedUnderItsNumberWhileTheQuestionWaits_ShouldNotStopTheNewMachine()
    {
        await using var factory = new ApiFactory();
        await factory.InitializeFakePveAsync(o => o with { CephFlags = [], CephRecovery = TimeSpan.Zero });
        var clock = new ScalableTimeProvider { Speed = 5 };
        await using var api = factory.WithClock(clock);
        using var client = api.CreateClient();
        (await client.PutAsJsonAsync($"/api/settings/{MaintenanceSettings.PollSeconds.Key}", new SettingUpdateRequest { Value = "1" }, ApiFactory.Json)).Dispose();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);
        var dash = await client.GetDataAsync<DashboardDto>($"/api/dashboard?datacenterId={dc.Id}");
        var chosen = dash.Guests.First(g => g is { Node: Node, IsRunning: true, Type: GuestType.Qemu });
        factory.FakePveState.FailPower(chosen.VmId, shutdowns: 2, stops: 1);

        var request = new MaintenanceRequest { Operations = MaintenanceOperations.Evacuate | MaintenanceOperations.Return, ShutdownVmIds = [chosen.VmId] };
        var started = (await (await client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/maintenance/{Node}", request, ApiFactory.Json))
            .Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!;
        Assert.That(started.Success, Is.True, started.Error?.Message);
        var waiting = await client.WaitJobAsync(started.Data!.Id, 150, j => j.IsFinished || j.Steps.Any(s => s is { State: JobState.Waiting, Manual: not null }));
        var asked = waiting.Steps.First(s => s is { State: JobState.Waiting, Manual: not null });

        // While the question is waiting: the VM is deleted, another machine is created under its number and started.
        factory.FakePveState.RemoveVmForTest(chosen.VmId);
        using var pve = factory.CreateFakePveClient();
        var vmId = chosen.VmId.ToString(CultureInfo.InvariantCulture);
        using (var form = new FormUrlEncodedContent(new Dictionary<string, string>
               {
                   ["vmid"] = vmId, ["name"] = "autre-machine-client", ["memory"] = "1024", ["smbios1"] = "uuid=11111111-2222-3333-4444-555555555555",
                   ["meta"] = "creation-qemu=9.0.0,ctime=" + DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)
               }))
            (await pve.PostAsync($"api2/json/nodes/{Node}/qemu", form)).EnsureSuccessStatusCode();
        await Task.Delay(1500);
        (await pve.PostAsync($"api2/json/nodes/{Node}/qemu/{vmId}/status/start", null)).EnsureSuccessStatusCode();
        var status = $"api2/json/nodes/{Node}/qemu/{vmId}/status/current";
        for (var i = 0; i < 100 && !(await pve.GetStringAsync(status)).Contains("\"running\"", StringComparison.Ordinal); i++)
            await Task.Delay(100);
        Assert.That(await pve.GetStringAsync(status), Does.Contain("\"running\"").And.Contain("autre-machine-client"), "témoin : la nouvelle machine tourne");

        // The person answers "Retry".
        (await client.PostAsJsonAsync($"/api/jobs/{started.Data.Id}/steps/{asked.Index}/manual",
            new JobManualRequest { Resolution = JobManualResolution.Done, Choice = GuestStopRules.Retry }, ApiFactory.Json)).EnsureSuccessStatusCode();
        var after = await client.WaitJobAsync(started.Data.Id, 150, j => j.IsFinished || j.Phases.Any(p => p.AwaitingDecision)
                                                                       || j.Steps.Any(s => s.Index != asked.Index && s is { State: JobState.Waiting, Manual: not null }));
        var step = after.Steps.Single(s => s.Index == asked.Index);
        var now = await pve.GetStringAsync(status);
        Assert.Multiple(() =>
        {
            Assert.That(now, Does.Contain("\"running\""), "la maintenance n'arrête pas une autre machine recréée sous le n°");
            Assert.That(step.Message, Does.Contain(chosen.Name).And.Contain(vmId), "l'étape dit la VM et le n° non touchés");
            Assert.That(after.Steps.Where(s => s.Label.Contains("Power on", StringComparison.Ordinal) || s.Label.Contains("Démarrer", StringComparison.Ordinal))
                .Select(s => s.State), Has.None.EqualTo(JobState.Error), "aucun redémarrage en échec");
        });
    }
}
