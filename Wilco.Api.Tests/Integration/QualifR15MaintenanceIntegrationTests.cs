using System.Globalization;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Qualification R15 (V12A breakage), "node not empty" question and maintenance shutdown: 1. a container without a marker recreated under
///     its number during the question, whose vzcreate task has left /cluster/tasks (recent ones only), is never shut down (full history
///     per node); 2. "Force stop" judges the identity taken at display time: another VM created under the number and name on another node is
///     not stopped; 3. a VM that left the node during the question (manual migration, HA) is never stopped on its new node.
/// </summary>
[TestFixture]
public sealed class QualifR15MaintenanceIntegrationTests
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

        public async Task ChooseAsync(string job, int index, string choice) =>
            (await Client.PostAsJsonAsync($"/api/jobs/{job}/steps/{index}/manual",
                new JobManualRequest { Resolution = JobManualResolution.Done, Choice = choice }, ApiFactory.Json)).EnsureSuccessStatusCode();

        public async Task<JobDto> StartAsync(string node, MaintenanceRequest request)
        {
            var started = (await (await Client.PostAsJsonAsync($"/api/datacenters/{Dc.Id}/maintenance/{node}", request, ApiFactory.Json))
                .Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!;
            Assert.That(started.Success, Is.True, started.Error?.Message);
            return started.Data!;
        }

        public Task<JobDto> WaitQuestionAsync(string job, int? except = null) =>
            Client.WaitJobAsync(job, 150, j => j.IsFinished || j.Phases.Any(p => p.AwaitingDecision)
                                               || j.Steps.Any(s => s is { State: JobState.Waiting, Manual: not null } && s.Index != except));
    }

    private static async Task<Env> SetUpAsync()
    {
        var factory = new ApiFactory();
        await factory.InitializeFakePveAsync(o => o with { CephFlags = [], CephRecovery = TimeSpan.Zero });
        var api = factory.WithClock(new ScalableTimeProvider { Speed = 5 });
        var client = api.CreateClient();
        (await client.PutAsJsonAsync($"/api/settings/{MaintenanceSettings.PollSeconds.Key}", new SettingUpdateRequest { Value = "1" }, ApiFactory.Json)).Dispose();
        (await client.PutAsJsonAsync($"/api/settings/{OperationsSettings.IdentityNoMarkerSeconds.Key}", new SettingUpdateRequest { Value = "10" }, ApiFactory.Json)).Dispose();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);
        return new Env(factory, api, client, factory.CreateFakePveClient(), dc);
    }

    private static async Task<bool> RunningAsync(HttpClient pve, string url)
    {
        using var r = await pve.GetAsync(url);
        return r.IsSuccessStatusCode && (await r.Content.ReadAsStringAsync()).Contains("\"running\"", StringComparison.Ordinal);
    }

    [Test]
    public async Task HarmlessStop_WhenTheRecreateTaskFellOutOfTheRecentTaskList_ShouldNotStopTheNewCt()
    {
        await using var env = await SetUpAsync();
        var chosen = (await env.Client.GetDataAsync<DashboardDto>($"/api/dashboard?datacenterId={env.Dc.Id}")).Guests
            .First(g => g is { IsRunning: true, Type: GuestType.Lxc });
        var node = chosen.Node;
        var vmId = chosen.VmId.ToString(CultureInfo.InvariantCulture);
        using (var put = new FormUrlEncodedContent(new Dictionary<string, string> { ["delete"] = "net0" }))
            (await env.Pve.PutAsync($"api2/json/nodes/{node}/lxc/{vmId}/config", put)).EnsureSuccessStatusCode();
        env.Factory.FakePveState.FailPower(chosen.VmId, shutdowns: 2, stops: 1);
        var job = await env.StartAsync(node, new MaintenanceRequest
        {
            Operations = MaintenanceOperations.Evacuate | MaintenanceOperations.Update | MaintenanceOperations.Return, ShutdownVmIds = [chosen.VmId]
        });
        var asked = (await env.WaitQuestionAsync(job.Id)).Steps.First(s => s is { State: JobState.Waiting, Manual: not null });
        var status = $"api2/json/nodes/{node}/lxc/{vmId}/status/current";

        // During the question: deleted, recreated under its number (same name, without a card) and started; then the cluster lives on (210 newer
        // tasks).
        env.Factory.FakePveState.RemoveVmForTest(chosen.VmId);
        using (var form = new FormUrlEncodedContent(new Dictionary<string, string>
               {
                   ["vmid"] = vmId, ["hostname"] = chosen.Name, ["ostemplate"] = "local:vztmpl/debian-12-standard_12.7-1_amd64.tar.zst",
                   ["rootfs"] = "ceph-vm:8", ["memory"] = "512", ["start"] = "1"
               }))
        {
            using var created = await env.Pve.PostAsync($"api2/json/nodes/{node}/lxc", form);
            Assert.That(created.IsSuccessStatusCode, Is.True, await created.Content.ReadAsStringAsync());
        }

        for (var i = 0; i < 100 && !await RunningAsync(env.Pve, status); i++)
            await Task.Delay(100);
        await Task.Delay(1500);
        for (var i = 0; i < 210; i++)
            env.Factory.FakePveState.AddVzdumpTask(node, DateTimeOffset.UtcNow.AddSeconds(i % 2), TimeSpan.FromSeconds(1), "OK", "INFO: fini");
        Assert.That(await env.Pve.GetStringAsync("api2/json/cluster/tasks"), Does.Not.Contain($":vzcreate:{vmId}:"),
            "la recréation est sortie de /cluster/tasks (récentes seulement)");

        await Task.Delay(4000);
        await env.ChooseAsync(job.Id, asked.Index, GuestStopRules.Retry);
        await env.WaitQuestionAsync(job.Id, asked.Index);
        Assert.That(await env.Pve.GetStringAsync(status), Does.Contain("\"running\""), "le conteneur recréé sous le n° (autre machine) n'est pas éteint");
    }

    [Test]
    public Task ForceStop_WhenTheNamedVmMigratedAwayWhileTheQuestionWaited_ShouldNotStopItOnTheOtherNode() => ForceAsync(recreate: false);

    [Test]
    public Task ForceStop_WhenAnotherVmTookTheNumberOnAnotherNodeWhileTheQuestionWaited_ShouldNotStopIt() => ForceAsync(recreate: true);

    private static async Task ForceAsync(bool recreate)
    {
        await using var env = await SetUpAsync();
        const string node = "pve-node-03";
        var dash = await env.Client.GetDataAsync<DashboardDto>($"/api/dashboard?datacenterId={env.Dc.Id}");
        var chosen = dash.Guests.First(g => g is { Node: node, IsRunning: true, Type: GuestType.Qemu });
        var other = dash.Guests.Select(g => g.Node).Distinct().First(n => n != node);
        var vmId = chosen.VmId.ToString(CultureInfo.InvariantCulture);
        env.Factory.FakePveState.FailPower(chosen.VmId, shutdowns: 2, stops: 1);
        var job = await env.StartAsync(node, new MaintenanceRequest
        {
            Operations = MaintenanceOperations.Evacuate | MaintenanceOperations.Reboot, Reboot = MaintenanceRebootMode.Always, ShutdownVmIds = [chosen.VmId]
        });
        var asked = (await env.WaitQuestionAsync(job.Id)).Steps.First(s => s is { State: JobState.Waiting, Manual: not null });
        await env.ChooseAsync(job.Id, asked.Index, GuestStopRules.LeaveRunning);
        var question = (await env.WaitQuestionAsync(job.Id, asked.Index)).Steps
            .First(s => s is { State: JobState.Waiting, Manual: not null } && s.Index != asked.Index);
        Assert.That(question.Manual?.Instruction, Does.Contain(vmId), "la question « nœud non vide » nomme la VM");

        if (!recreate)
        {
            using var form = new FormUrlEncodedContent(new Dictionary<string, string> { ["target"] = other, ["online"] = "1", ["with-local-disks"] = "1" });
            using var moved = await env.Pve.PostAsync($"api2/json/nodes/{node}/qemu/{vmId}/migrate", form);
            Assert.That(moved.IsSuccessStatusCode, Is.True, await moved.Content.ReadAsStringAsync());
        }
        else
        {
            env.Factory.FakePveState.RemoveVmForTest(chosen.VmId);
            using var form = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["vmid"] = vmId, ["name"] = chosen.Name, ["memory"] = "1024", ["cores"] = "1", ["scsi0"] = "ceph-vm:8", ["net0"] = "virtio,bridge=vmbr0"
            });
            using var created = await env.Pve.PostAsync($"api2/json/nodes/{other}/qemu", form);
            Assert.That(created.IsSuccessStatusCode, Is.True, await created.Content.ReadAsStringAsync());
            await Task.Delay(1500);
            using var start = await env.Pve.PostAsync($"api2/json/nodes/{other}/qemu/{vmId}/status/start", null);
            Assert.That(start.IsSuccessStatusCode, Is.True, await start.Content.ReadAsStringAsync());
        }

        var status = $"api2/json/nodes/{other}/qemu/{vmId}/status/current";
        for (var i = 0; i < 600 && !await RunningAsync(env.Pve, status); i++)
            await Task.Delay(100);
        Assert.That(await RunningAsync(env.Pve, status), Is.True, $"la VM {vmId} tourne sur {other} avant le clic");

        await Task.Delay(3000);
        await env.ChooseAsync(job.Id, question.Index, GuestStopRules.ForceStop);
        // The node is read again after the click: empty, the step passes (or another question comes); never a shutdown on the other node.
        var after = await env.Client.WaitJobAsync(job.Id, 150, j => j.IsFinished || j.Phases.Any(p => p.AwaitingDecision)
                                                                    || j.Steps.Single(s => s.Index == question.Index).State is not (JobState.Pending or JobState.Running or JobState.Waiting));
        Assert.That(after.Steps.Single(s => s.Index == question.Index).State, Is.Not.AnyOf(JobState.Pending, JobState.Running, JobState.Waiting), "le clic a été traité jusqu'au bout");
        var tasks = await env.Pve.GetStringAsync("api2/json/cluster/tasks");
        Assert.That(Regex.IsMatch(tasks, $"UPID:{Regex.Escape(other)}:[^\"]*:qmstop:{vmId}:"), Is.False,
            $"aucun arrêt forcé de la VM {vmId} sur {other} (elle n'est plus sur le nœud en maintenance)");
        Assert.That(await env.Pve.GetStringAsync(status), Does.Contain("\"running\""), $"la VM {vmId} tourne toujours sur {other}");
    }
}
