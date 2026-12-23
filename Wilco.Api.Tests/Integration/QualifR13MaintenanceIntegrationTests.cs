using System.Globalization;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Qualification R13 (V11A breakage): a container without a network card has no marker (no ctime, uuid or MAC, as in Proxmox). The
///     maintenance must shut it down even when "Retry" arrives after the "without marker" delay: same name, same type as at plan time, and the
///     task list shows no deletion, creation or restore of its number. Deleted then recreated under the number (vzcreate task):
///     never shut down.
/// </summary>
[TestFixture]
public sealed class QualifR13MaintenanceIntegrationTests
{
    [Test]
    public async Task MaintenanceShutdown_WhenACtWithoutNicIsRetriedAfterTheNoMarkerWindow_ShouldStillStopIt()
    {
        var (step, status, _) = await RunAsync(removeNic: true, recreate: false);
        Assert.Multiple(() =>
        {
            Assert.That(status, Does.Contain("\"stopped\""), "le conteneur choisi est éteint sur « Réessayer »");
            Assert.That(step.Message ?? "", Does.Not.Contain("n'est plus celle").And.Not.Contain("no longer the one"), "pas de faux « autre machine »");
        });
    }

    [Test]
    public async Task MaintenanceShutdown_WhenACtWithNicIsRetriedAfterTheNoMarkerWindow_ShouldStopIt()
    {
        var (_, status, _) = await RunAsync(removeNic: false, recreate: false);
        Assert.That(status, Does.Contain("\"stopped\""), "témoin : la carte réseau (hwaddr) est un repère");
    }

    [Test]
    public async Task MaintenanceShutdown_WhenACtWithoutNicIsDestroyedAndRecreatedWhileTheQuestionWaits_ShouldNotStopIt()
    {
        var (step, status, vmId) = await RunAsync(removeNic: true, recreate: true);
        Assert.Multiple(() =>
        {
            Assert.That(status, Does.Contain("\"running\""), "un conteneur recréé sous le n° (vzcreate) n'est pas éteint, même au même nom");
            Assert.That(step.Message ?? "", Does.Contain(vmId), "l'étape dit la machine non touchée");
        });
    }

    private static async Task<(JobStepDto Step, string Status, string VmId)> RunAsync(bool removeNic, bool recreate)
    {
        await using var factory = new ApiFactory();
        await factory.InitializeFakePveAsync(o => o with { CephFlags = [], CephRecovery = TimeSpan.Zero });
        var clock = new ScalableTimeProvider { Speed = 5 };
        await using var api = factory.WithClock(clock);
        using var client = api.CreateClient();
        (await client.PutAsJsonAsync($"/api/settings/{MaintenanceSettings.PollSeconds.Key}", new SettingUpdateRequest { Value = "1" }, ApiFactory.Json)).Dispose();
        (await client.PutAsJsonAsync($"/api/settings/{OperationsSettings.IdentityNoMarkerSeconds.Key}", new SettingUpdateRequest { Value = "10" }, ApiFactory.Json)).Dispose();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);
        var dash = await client.GetDataAsync<DashboardDto>($"/api/dashboard?datacenterId={dc.Id}");
        var chosen = dash.Guests.First(g => g is { IsRunning: true, Type: GuestType.Lxc });
        var node = chosen.Node;
        var vmId = chosen.VmId.ToString(CultureInfo.InvariantCulture);
        using var pve = factory.CreateFakePveClient();
        var config = $"api2/json/nodes/{node}/lxc/{vmId}/config";
        if (removeNic)
        {
            using var put = new FormUrlEncodedContent(new Dictionary<string, string> { ["delete"] = "net0" });
            (await pve.PutAsync(config, put)).EnsureSuccessStatusCode();
            Assert.That(await pve.GetStringAsync(config), Does.Not.Contain("net0").And.Not.Contain("ctime").And.Contain("hostname"),
                "format réel : conteneur sans carte ni repère");
        }

        factory.FakePveState.FailPower(chosen.VmId, shutdowns: 2, stops: 1);
        // Update included: the container state is read before the return (which powers it back on).
        var request = new MaintenanceRequest
        {
            Operations = MaintenanceOperations.Evacuate | MaintenanceOperations.Update | MaintenanceOperations.Return, ShutdownVmIds = [chosen.VmId]
        };
        var started = (await (await client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/maintenance/{node}", request, ApiFactory.Json))
            .Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!;
        Assert.That(started.Success, Is.True, started.Error?.Message);
        var waiting = await client.WaitJobAsync(started.Data!.Id, 150, j => j.IsFinished || j.Steps.Any(s => s is { State: JobState.Waiting, Manual: not null }));
        var asked = waiting.Steps.First(s => s is { State: JobState.Waiting, Manual: not null });
        var status = $"api2/json/nodes/{node}/lxc/{vmId}/status/current";
        if (recreate)
        {
            // During the question: the container is deleted, another is created under its number (same name, without a network card) and started.
            factory.FakePveState.RemoveVmForTest(chosen.VmId);
            using var form = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["vmid"] = vmId, ["hostname"] = chosen.Name, ["ostemplate"] = "local:vztmpl/debian-12-standard_12.7-1_amd64.tar.zst",
                ["rootfs"] = "ceph-vm:8", ["memory"] = "512", ["start"] = "1"
            });
            using var created = await pve.PostAsync($"api2/json/nodes/{node}/lxc", form);
            Assert.That(created.IsSuccessStatusCode, Is.True, await created.Content.ReadAsStringAsync());
            for (var i = 0; i < 100 && !(await pve.GetStringAsync(status)).Contains("\"running\"", StringComparison.Ordinal); i++)
                await Task.Delay(100);
        }

        // The person reads the question then answers, beyond the "without marker" delay (4 real s = 20 s on the clock, delay of 10 s).
        await Task.Delay(4000);
        (await client.PostAsJsonAsync($"/api/jobs/{started.Data.Id}/steps/{asked.Index}/manual",
            new JobManualRequest { Resolution = JobManualResolution.Done, Choice = GuestStopRules.Retry }, ApiFactory.Json)).EnsureSuccessStatusCode();
        var after = await client.WaitJobAsync(started.Data.Id, 150, j => j.IsFinished || j.Phases.Any(p => p.AwaitingDecision)
                                                                       || j.Steps.Any(s => s.Index != asked.Index && s is { State: JobState.Waiting, Manual: not null }));
        return (after.Steps.Single(s => s.Index == asked.Index), await pve.GetStringAsync(status), vmId);
    }
}
